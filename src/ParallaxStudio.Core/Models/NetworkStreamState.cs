namespace ParallaxStudio.Core.Models;

public enum NetworkStreamEnding
{
    None,

    /// <summary>A stream of fixed length played to its end.</summary>
    Finished,

    /// <summary>A stream of fixed length ended well before its end.</summary>
    EndedEarly,

    /// <summary>A live or unknown-length stream ended. libmpv reports a normal end and a lost
    /// connection identically, so no cause is claimed.</summary>
    Ended
}

/// <summary>What the engine reports about the current network stream. Null on a snapshot means a
/// local or optical source. Session-only; never persisted.</summary>
/// <param name="Entry">libmpv's playlist entry id, so that two streams from one server differ.</param>
public sealed record NetworkStreamState(long Entry)
{
    /// <summary>Playback is waiting for data. This is not a pause and can last indefinitely.</summary>
    public bool IsBuffering { get; init; }

    public bool IsSeeking { get; init; }

    /// <summary>The length is proven to be fixed. False means live or not known; the snapshot's
    /// duration is then zero.</summary>
    public bool HasFixedDuration { get; init; }

    public bool CanSeek { get; init; }

    /// <summary>Reported playback rate (1.0 = normal speed). Defaults to 1 when unknown.</summary>
    public double PlaybackSpeed { get; init; } = 1;

    public NetworkStreamEnding Ending { get; init; }
}
