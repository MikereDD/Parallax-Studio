using ParallaxStudio.Core.Models;

namespace ParallaxStudio.Infrastructure.Discs;

/// <summary>
/// Classifies a mounted Blu-ray from its top-level directory structure: an AACS directory
/// means Protected, a complete BDMV structure without one means Unprotected, anything
/// unreadable, incomplete or ambiguous means Unknown. This is a playback-routing signal, not
/// cryptographic proof. Only directory listings and file existence are used; no stream or
/// key file is read.
/// </summary>
public static class BluRayProtectionClassifier
{
    public static BluRayProtectionReport Classify(DiscSource disc, string? discIdentityKey = null)
    {
        ArgumentNullException.ThrowIfNull(disc);
        var root = disc.DriveRoot;
        if (string.IsNullOrWhiteSpace(root))
            return new(BluRayProtection.Unknown, "the disc root is not available", discIdentityKey);

        try
        {
            if (!Directory.Exists(root))
                return new(BluRayProtection.Unknown, "the disc root is not readable", discIdentityKey);

            var entries = Directory.GetFileSystemEntries(root)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (!entries.Contains("BDMV") || !Directory.Exists(Path.Combine(root, "BDMV")))
                return new(BluRayProtection.Unknown, "no BDMV structure was found", discIdentityKey);
            if (entries.Contains("AACS"))
                return new(BluRayProtection.Protected, "an AACS directory is present", discIdentityKey);
            if (entries.Contains("BDSVM"))
                return new(BluRayProtection.Unknown, "a BD+ (BDSVM) directory is present without AACS", discIdentityKey);
            if (!File.Exists(Path.Combine(root, "BDMV", "index.bdmv")))
                return new(BluRayProtection.Unknown, "BDMV\\index.bdmv is missing", discIdentityKey);

            return new(BluRayProtection.Unprotected, "a BDMV structure is present without an AACS directory", discIdentityKey);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(BluRayProtection.Unknown, $"the disc structure could not be read ({ex.GetType().Name})", discIdentityKey);
        }
    }
}
