using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Discs;

/// <summary>
/// Default <see cref="IBluRayProtectionService"/>. Provider capability is inspected afresh
/// on every call; callers ask only at the start of a Blu-ray attempt, never during playback.
/// </summary>
public sealed class BluRayProtectionService(Func<LibMmbdDiscoveryOptions> discoveryOptions) : IBluRayProtectionService
{
    public BluRayProtectionService() : this(LibMmbdDiscoveryOptions.FromEnvironment) { }

    public LibMmbdProviderReport InspectProvider() => LibMmbdProviderInspector.Inspect(discoveryOptions());

    public BluRayProtectionReport ClassifyDisc(DiscSource disc)
    {
        ArgumentNullException.ThrowIfNull(disc);
        string? key = null;
        try
        {
            var identity = OpticalDiscIdentity.Build(disc);
            if (identity.IsReusable) key = identity.Key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return BluRayProtectionClassifier.Classify(disc, key);
    }
}
