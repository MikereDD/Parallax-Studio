using ParallaxStudio.Core.Models;

namespace ParallaxStudio.Infrastructure.Playback;

/// <summary>One playback poll. <paramref name="Now"/> is any monotonic time.</summary>
internal readonly record struct BluRayPlaybackSample(TimeSpan Now, TimeSpan Position, bool IsPlaying, bool IsSeeking, bool IsBuffering);

/// <summary>
/// Decides what may be claimed about one Blu-ray load from evidence of that same load. It never
/// touches the provider, the disc or libmpv: the playback service feeds it engine events, poll
/// samples and the result of a loaded-module check. Not thread-safe; the service calls it under
/// its playback gate.
/// </summary>
internal sealed class BluRayRuntimeObserver
{
    /// <summary>Clean playback required before <see cref="BluRayRuntimeState.PlaybackConfirmed"/>.</summary>
    public static readonly TimeSpan ConfirmationThreshold = TimeSpan.FromSeconds(10);

    // A longer gap between two polls hides what happened in between, so it earns nothing.
    internal static readonly TimeSpan MaximumSampleGap = TimeSpan.FromSeconds(2);

    // Position may run slightly ahead of the poll clock; anything beyond this is a jump.
    internal static readonly TimeSpan JumpTolerance = TimeSpan.FromMilliseconds(500);

    private long _loadId;
    private string? _discKey;
    private bool _started;
    private bool _loaded;
    private bool _errors;
    private bool _loadFailed;
    private bool _providerVerified;
    private bool _confirmed;
    private TimeSpan _progress;
    private BluRayPlaybackSample? _previous;

    public BluRayRuntimeObservation Current { get; private set; } = BluRayRuntimeObservation.None;

    /// <summary>Clean playback credited to the current load so far.</summary>
    public TimeSpan Progress => _progress;

    /// <summary>The disc has loaded and the loaded provider module still has to be checked.</summary>
    public bool NeedsProviderCheck { get; private set; }

    /// <summary>Enough clean playback was seen; the module must be verified once more before it
    /// counts, so that identification and playback belong to the same moment and load.</summary>
    public bool NeedsConfirmationCheck => _providerVerified && !_confirmed && !_errors && _progress >= ConfirmationThreshold;

    public BluRayRuntimeObservation BeginLoad(string discKey)
    {
        Clear();
        _discKey = discKey;
        return Publish();
    }

    /// <summary>Playback stopped or another source took over.</summary>
    public BluRayRuntimeObservation Reset()
    {
        Clear();
        return Publish();
    }

    /// <summary>Applies one engine event. Events queued before this load's own start event
    /// belong to earlier playback and are ignored.</summary>
    public void OnEvent(MpvDiagnosticEvent item)
    {
        if (_discKey is null) return;
        switch (item.Kind)
        {
            case "start-file":
                _started = true;
                ClearEvidence();
                break;
            case "end-file" when _started:
                // Ending a load that never loaded, with an error, is a failed open. Any other
                // end belongs to a finished or superseded load, whose evidence is dropped.
                var failedOpen = item.Level == "error" && !_loaded;
                ClearEvidence();
                _loadFailed = failedOpen;
                _started = false;
                break;
            case "file-loaded" when _started:
                _loaded = true;
                NeedsProviderCheck = true;
                break;
            case "log" when _started && IsPlaybackProblem(item):
                _errors = true;
                break;
        }

        Publish();
    }

    /// <summary>Result of looking for a verified LibMMBD module in this process, for the load it
    /// was requested for. A result for any other load is ignored.</summary>
    public void OnProviderCheck(long loadId, bool verified)
    {
        if (loadId != _loadId || !_loaded) return;
        NeedsProviderCheck = false;
        if (_progress >= ConfirmationThreshold && _providerVerified && verified && !_errors) _confirmed = true;
        if (!verified) _progress = TimeSpan.Zero;
        _providerVerified = verified;
        Publish();
    }

    /// <summary>A seek or chapter change was requested: the next position change is not playback.</summary>
    public void OnDiscontinuity() => _previous = null;

    public void OnSample(BluRayPlaybackSample sample)
    {
        if (!_loaded || _confirmed) return;
        if (!sample.IsPlaying || sample.IsSeeking || sample.IsBuffering)
        {
            _previous = null;
            return;
        }

        if (_previous is { } previous)
        {
            var elapsed = sample.Now - previous.Now;
            var advanced = sample.Position - previous.Position;
            if (elapsed > TimeSpan.Zero && elapsed <= MaximumSampleGap && advanced > TimeSpan.Zero && advanced <= elapsed + JumpTolerance)
                _progress += advanced < elapsed ? advanced : elapsed;
        }

        _previous = sample;
    }

    // Any engine error counts, whatever its source: failed decryption can surface as decoder
    // errors. Blu-ray read problems are only warnings. Lost log messages could hide either.
    private static bool IsPlaybackProblem(MpvDiagnosticEvent item) =>
        item.Level is "error" or "fatal" ||
        (item.Prefix == "bd" && item.Level is "warn" or "warning" &&
         (item.Message.Contains("read error", StringComparison.OrdinalIgnoreCase) ||
          item.Message.Contains("AACS", StringComparison.OrdinalIgnoreCase) ||
          item.Message.Contains("BD+", StringComparison.OrdinalIgnoreCase)));

    private void Clear()
    {
        _loadId++;
        _discKey = null;
        _started = false;
        ClearEvidence();
    }

    private void ClearEvidence()
    {
        _loaded = false;
        _errors = false;
        _loadFailed = false;
        _providerVerified = false;
        _confirmed = false;
        _progress = TimeSpan.Zero;
        _previous = null;
        NeedsProviderCheck = false;
    }

    private BluRayRuntimeObservation Publish()
    {
        var state = _loadFailed ? BluRayRuntimeState.LoadFailed
            : !_loaded ? BluRayRuntimeState.NotObserved
            : _errors ? BluRayRuntimeState.PlaybackErrors
            : _confirmed ? BluRayRuntimeState.PlaybackConfirmed
            : _providerVerified ? BluRayRuntimeState.ProviderLoaded
            : BluRayRuntimeState.NotObserved;
        var next = new BluRayRuntimeObservation(state, _loadId, _discKey);
        if (next != Current) Current = next;
        return Current;
    }
}
