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
/// event order, so it belongs to the file that started last. Asynchronous logs have no entry id.
/// No number of empty drains proves an earlier producer has finished. Keep these lines as
/// context only, never as evidence of a particular failure. Used under the playback gate.
/// </summary>
internal sealed class PlaybackRequestTracker
{
    private bool _hasRequest;
    private long? _requestId;
    private long? _startedId;
    private bool _startedKnown = true;
    private readonly HashSet<long> _pendingEntries = [];
    private bool _fileRequest;
    public bool IsPlaylist { get; private set; }
    public bool HasRequest => _hasRequest;

    public void BeginFileRequest(long? entryId)
    {
        BeginRequest(entryId);
        _fileRequest = true;
    }

    /// <summary>A file was requested. <paramref name="entryId"/> is the id libmpv returned for
    /// exactly that request, or null if it returned none.</summary>
    public void BeginRequest(long? entryId)
    {
        EndRequest();
        _hasRequest = true;
        _requestId = entryId;
    }

    /// <summary>Playback was stopped: every event still to come belongs to earlier playback.</summary>
    public void EndRequest()
    {
        _pendingEntries.Clear();
        IsPlaylist = _fileRequest = false;
        _hasRequest = false;
        _requestId = null;
    }

    /// <summary>Attributes one complete drain (libmpv's queue was emptied).</summary>
    public List<MpvDiagnosticEvent> Attribute(IReadOnlyList<MpvDiagnosticEvent> drained,
        Func<long, int, IEnumerable<long>>? insertedEntries = null)
    {
        var result = new List<MpvDiagnosticEvent>(drained.Count);
        foreach (var item in drained)
        {
            PlaybackEventOrigin origin;
            switch (item.Kind)
            {
                case "start-file":
                    if (item.EntryId is long entry && _pendingEntries.Remove(entry))
                        _requestId = entry;
                    origin = OriginOf(item.EntryId);
                    _startedId = item.EntryId;
                    _startedKnown = item.EntryId is not null;
                    break;
                case "end-file":
                    origin = OriginOf(item.EntryId);
                    if (origin == PlaybackEventOrigin.Current && _fileRequest &&
                        item.InsertId > 0 && item.InsertCount > 0)
                    {
                        IsPlaylist = true;
                        _pendingEntries.Add(item.InsertId);
                        if (item.InsertCount > 1 && insertedEntries is not null)
                            _pendingEntries.UnionWith(insertedEntries(item.InsertId, item.InsertCount));
                    }
                    if (!_startedKnown || _startedId == item.EntryId)
                    {
                        _startedId = null;
                        _startedKnown = item.EntryId is not null;
                    }
                    break;
                case "history-lost":
                    // A start or end event may be missing, so nothing after this has a known file.
                    origin = PlaybackEventOrigin.Unknown;
                    _startedKnown = false;
                    break;
                case "log":
                    origin = _hasRequest ? PlaybackEventOrigin.Unknown : PlaybackEventOrigin.Earlier;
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
