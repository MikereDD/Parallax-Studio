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
    private bool _incomplete;
    // Missing events could hide file-loaded. An unowned log line cannot.
    private bool _eventsLost;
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
    public bool NeedsConfirmationCheck => _providerVerified && !_confirmed && !_errors && !_incomplete && _progress >= ConfirmationThreshold;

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

    /// <summary>
    /// Applies one engine event that <see cref="PlaybackRequestTracker"/> has attributed. Only
    /// events proven to belong to this load are evidence for or against it. A lost history, or a
    /// problem that cannot be attributed, makes the evidence for this load incomplete.
    /// </summary>
    public void OnEvent(MpvDiagnosticEvent item)
    {
        if (_discKey is null) return;
        if (IsHistoryLoss(item) ? item.Origin != PlaybackEventOrigin.Earlier
            : item.Origin == PlaybackEventOrigin.Unknown && _started && IsPlaybackProblem(item))
        {
            if (item.Kind == "history-lost") _eventsLost = true;
            _incomplete = true;
            if (!_confirmed) _providerVerified = NeedsProviderCheck = false;
            _progress = TimeSpan.Zero;
            _previous = null;
            Publish();
            return;
        }

        if (item.Origin != PlaybackEventOrigin.Current) return;
        switch (item.Kind)
        {
            case "start-file":
                // This load's history is complete from its own start event on, whatever was lost
                // or ambiguous before it.
                _started = true;
                _eventsLost = false;
                _incomplete = false;
                ClearEvidence();
                break;
            case "end-file" when _started:
                // Ending with an error before loading is a failed open, provided no event that
                // could have reported the load was lost. Any other end finishes the load.
                var failedOpen = item.Level == "error" && !_loaded && !_eventsLost;
                ClearEvidence();
                _loadFailed = failedOpen;
                _started = false;
                break;
            case "file-loaded" when _started:
                _loaded = true;
                NeedsProviderCheck = !_incomplete;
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
        if (loadId != _loadId || !_loaded || _incomplete) return;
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
        if (!_loaded || _confirmed || _incomplete) return;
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

    // Dropped events, or dropped log messages (libmpv reports those as an "overflow" log line).
    // Either could have hidden an error, but neither is one.
    internal static bool IsHistoryLoss(MpvDiagnosticEvent item) =>
        item.Kind == "history-lost" || item is { Kind: "log", Prefix: "overflow" };

    // Any engine error counts, whatever its source: failed decryption can surface as decoder
    // errors. Blu-ray read problems are only warnings.
    private static bool IsPlaybackProblem(MpvDiagnosticEvent item) =>
        item.Kind == "log" && (item.Level is "error" or "fatal" ||
        (item.Prefix == "bd" && item.Level is "warn" or "warning" &&
         (item.Message.Contains("read error", StringComparison.OrdinalIgnoreCase) ||
          item.Message.Contains("AACS", StringComparison.OrdinalIgnoreCase) ||
          item.Message.Contains("BD+", StringComparison.OrdinalIgnoreCase))));

    private void Clear()
    {
        _loadId++;
        _discKey = null;
        _started = false;
        _eventsLost = false;
        _incomplete = false;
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
        var next = new BluRayRuntimeObservation(state, _loadId, _discKey) { EvidenceIncomplete = _incomplete };
        if (next != Current) Current = next;
        return Current;
    }
}
