namespace ParallaxStudio.Core.Models;

/// <summary>What has been observed about the current Blu-ray load in this process.</summary>
public enum BluRayRuntimeState
{
    /// <summary>No runtime evidence. Also the state when the loaded provider could not be
    /// identified, however well the disc plays.</summary>
    NotObserved,

    /// <summary>The disc loaded while a module verified as LibMMBD was loaded in this process.</summary>
    ProviderLoaded,

    /// <summary><see cref="ProviderLoaded"/>, followed by the required amount of clean playback of
    /// the same load. Applies to this disc and session only: it is not evidence of sustained
    /// playback, general UHD support or compatibility with other discs.</summary>
    PlaybackConfirmed,

    /// <summary>The disc did not load.</summary>
    LoadFailed,

    /// <summary>The disc loaded, but the playback engine reported errors for this load.</summary>
    PlaybackErrors
}

/// <param name="State">The observation.</param>
/// <param name="LoadId">Identifies one open request. A new open, stop or source change starts a
/// new id, so an observation can never be carried over to another load.</param>
/// <param name="DiscKey">Optical identity key of the disc that was opened, if it is a Blu-ray load.</param>
public sealed record BluRayRuntimeObservation(BluRayRuntimeState State, long LoadId, string? DiscKey)
{
    public static BluRayRuntimeObservation None { get; } = new(BluRayRuntimeState.NotObserved, 0, null);
}
