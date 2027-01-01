namespace ParallaxStudio.Infrastructure.Playback;

/// <summary>One poll of the engine's timing properties for a loaded network stream, in seconds.</summary>
internal readonly record struct NetworkSample(double Duration, double BufferedTo, bool BufferedToEnd, bool IsHls);

/// <summary>
/// Decides whether a network stream has a fixed length. libmpv reports a duration for live streams
/// too: the newest timestamp received so far. A duration that merely stayed the same for a while
/// proves nothing, because long live segments make it grow in rare steps. It is accepted only when
/// it cannot come from received data: it lies far beyond that data, or it stayed put while the data
/// advanced towards it. Growth disproves it at once and for the rest of the stream.
/// </summary>
internal sealed class NetworkTimeline
{
    private const double FarBeyondData = 30;
    private const double BeyondData = 1;
    private const double DataAdvance = 2;
    private const double Jitter = 0.5;

    private double? _duration;
    private double _firstBufferedTo;
    private bool _grew;

    public bool IsFixed { get; private set; }

    public void Observe(NetworkSample sample)
    {
        if (_grew || sample.Duration <= 0) return;
        var isFirst = _duration is null;
        if (_duration is not double reference)
        {
            _duration = sample.Duration;
            _firstBufferedTo = sample.BufferedTo;
        }
        else if (sample.Duration > reference + GrowthTolerance(reference))
        {
            _grew = true;
            IsFixed = false;
            return;
        }

        if (IsFixed) return;
        var wasAnnounced = _duration - _firstBufferedTo > BeyondData;
        IsFixed = sample.Duration - sample.BufferedTo > FarBeyondData
            || (wasAnnounced && sample.BufferedTo - _firstBufferedTo >= DataAdvance)
            // The whole resource was received. A live HLS server that disappears looks the same
            // later on, but not in the first moment: the engine still waits for new segments then.
            || (sample.BufferedToEnd && (!sample.IsHls || isFirst || wasAnnounced));
    }

    // Segment timestamps can exceed the length announced by an on-demand manifest slightly.
    private double GrowthTolerance(double reference) =>
        IsFixed ? Math.Clamp(reference * 0.01, 1.5, 5) : Jitter;

    public bool ReachedEnd(double position, double duration) =>
        position >= duration - Math.Clamp(duration * 0.01, 2, 5);
}
