using ParallaxStudio.Core.Models;

namespace ParallaxStudio.Core.Services;

/// <summary>
/// Protected-Blu-ray capability and disc classification for playback routing and user
/// notices. Implementations use static file and directory evidence only: they never load
/// the provider, run MakeMKV, or read protected stream data.
/// </summary>
public interface IBluRayProtectionService
{
    /// <summary>Re-evaluates the LibMMBD provider on every call (no session cache), so a
    /// provider installed, reconfigured or removed while Parallax runs is recognized on the
    /// next Blu-ray attempt.</summary>
    LibMmbdProviderReport InspectProvider();

    /// <summary>Classifies a mounted Blu-ray from its directory structure.</summary>
    BluRayProtectionReport ClassifyDisc(DiscSource disc);
}
