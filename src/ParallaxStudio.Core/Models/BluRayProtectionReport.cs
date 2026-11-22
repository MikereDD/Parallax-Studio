namespace ParallaxStudio.Core.Models;

/// <summary>
/// Playback-routing signal derived from a Blu-ray's directory structure. It is not
/// cryptographic proof of protection or of its absence.
/// </summary>
public enum BluRayProtection
{
    /// <summary>The structure is unreadable, incomplete or ambiguous.</summary>
    Unknown,

    /// <summary>A readable BDMV structure without an AACS directory.</summary>
    Unprotected,

    /// <summary>An AACS directory is present at the disc root.</summary>
    Protected
}

/// <param name="Protection">The routing classification.</param>
/// <param name="Reason">Short human-readable evidence for the classification.</param>
/// <param name="DiscIdentityKey">Reusable physical-disc identity key, when the disc provides one.</param>
public sealed record BluRayProtectionReport(
    BluRayProtection Protection,
    string Reason,
    string? DiscIdentityKey);
