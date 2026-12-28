namespace ParallaxStudio.Infrastructure.Playback;

/// <summary>Which playback request a libmpv event belongs to.</summary>
internal enum PlaybackEventOrigin
{
    /// <summary>Cannot be decided. Never evidence for or against a particular load.</summary>
    Unknown,

    /// <summary>Proven to belong to the newest request.</summary>
    Current,

    /// <summary>Proven to belong to an earlier, stopped or superseded request.</summary>
    Earlier
}

/// <summary>
/// Attributes drained libmpv events to playback requests by libmpv's own playlist entry id, so
/// that events queued by an earlier file are never taken for the newest one. Start and end events
/// carry the id. A file-loaded event carries none, but libmpv plays one file at a time and keeps
/// event order, so it belongs to the file that started last. Log messages carry none either, and
/// libmpv delivers them only after all queued events: in a drain that also crossed a file
/// boundary they may describe either file. libmpv also logs some errors just after the end event
/// of their file, so they can arrive one drain later. Not thread-safe; used under the playback gate.
/// </summary>
internal sealed class PlaybackRequestTracker
{
    private bool _hasRequest;
    private long? _requestId;
    private long? _startedId;
    private long? _logFileId; // last file that started or ended: its log lines can follow its end
    private long? _endedId; // file whose end closed the previous drain: a late line may still follow
    private bool _startedKnown = true;

    /// <summary>A file was requested. <paramref name="entryId"/> is the id libmpv returned for
    /// exactly that request, or null if it returned none.</summary>
    public void BeginRequest(long? entryId)
    {
        _hasRequest = true;
        _requestId = entryId;
    }

    /// <summary>Playback was stopped: every event still to come belongs to earlier playback.</summary>
    public void EndRequest()
    {
        _hasRequest = false;
        _requestId = null;
    }

    /// <summary>Attributes one complete drain (libmpv's queue was emptied).</summary>
    public List<MpvDiagnosticEvent> Attribute(IReadOnlyList<MpvDiagnosticEvent> drained)
    {
        var otherFileInDrain = !_startedKnown || (_startedId is not null && _startedId != _requestId) ||
            (_endedId is not null && _endedId != _requestId);
        _endedId = null;
        var result = new List<MpvDiagnosticEvent>(drained.Count);
        foreach (var item in drained)
        {
            PlaybackEventOrigin origin;
            switch (item.Kind)
            {
                case "start-file":
                    origin = OriginOf(item.EntryId);
                    _startedId = _logFileId = item.EntryId;
                    _endedId = null;
                    _startedKnown = item.EntryId is not null;
                    otherFileInDrain |= origin != PlaybackEventOrigin.Current;
                    break;
                case "end-file":
                    origin = OriginOf(item.EntryId);
                    _startedId = null;
                    _logFileId = _endedId = item.EntryId;
                    _startedKnown = item.EntryId is not null;
                    otherFileInDrain |= origin != PlaybackEventOrigin.Current;
                    break;
                case "history-lost":
                    // A start or end event may be missing, so nothing after this has a known file.
                    origin = PlaybackEventOrigin.Unknown;
                    _startedKnown = false;
                    otherFileInDrain = true;
                    break;
                case "log":
                    origin = OriginOfFile(_logFileId);
                    if (origin == PlaybackEventOrigin.Current && otherFileInDrain) origin = PlaybackEventOrigin.Unknown;
                    break;
                default:
                    origin = OriginOfFile(_startedId);
                    break;
            }

            result.Add(item with { Origin = origin });
        }

        return result;
    }

    private PlaybackEventOrigin OriginOf(long? entryId) =>
        !_hasRequest ? PlaybackEventOrigin.Earlier
        : _requestId is null || entryId is null ? PlaybackEventOrigin.Unknown
        : entryId == _requestId ? PlaybackEventOrigin.Current
        : PlaybackEventOrigin.Earlier;

    private PlaybackEventOrigin OriginOfFile(long? fileId) =>
        !_hasRequest ? PlaybackEventOrigin.Earlier
        : !_startedKnown || _requestId is null ? PlaybackEventOrigin.Unknown
        : fileId == _requestId ? PlaybackEventOrigin.Current
        : PlaybackEventOrigin.Earlier;
}
