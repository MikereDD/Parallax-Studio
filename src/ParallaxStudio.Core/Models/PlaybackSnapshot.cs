using ParallaxStudio.Core.Enums;

namespace ParallaxStudio.Core.Models;

public sealed record PlaybackSnapshot(
    PlaybackState State,
    string? Source,
    string Title,
    TimeSpan Position,
    TimeSpan Duration,
    double Volume,
    bool IsMuted)
{
    /// <summary>Session-only runtime evidence for the current Blu-ray load. Never persisted.</summary>
    public BluRayRuntimeObservation BluRayRuntime { get; init; } = BluRayRuntimeObservation.None;

    /// <summary>Set only while the current source is a network stream, or after one ended.</summary>
    public NetworkStreamState? Network { get; init; }

    /// <summary>Width divided by height of the picture as it is shown, after pixel shape and rotation. Zero while unknown.</summary>
    public double DisplayAspect { get; init; }

    // Published together: a continuation must not sample an error from a subsequent open.
    public long RequestId { get; init; }
    public string? FailureDetail { get; init; }

    public static PlaybackSnapshot Disconnected(double volume = 68) => new(
        PlaybackState.Disconnected,
        null,
        "Nothing playing",
        TimeSpan.Zero,
        TimeSpan.Zero,
        volume,
        false);
}
