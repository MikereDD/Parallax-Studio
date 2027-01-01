using System.Text.RegularExpressions;
using ParallaxStudio.Core;

namespace ParallaxStudio.Infrastructure.Playback;

internal enum MediaEntryKind
{
    /// <summary>Optical source: left exactly as libmpv was asked to open it.</summary>
    Optical,

    /// <summary>Local file. Anything it references must be local too.</summary>
    Local,

    /// <summary>HTTP or HTTPS address, opened under the complete network policy.</summary>
    Network,

    /// <summary>Never opened.</summary>
    Refused
}

internal sealed record MediaEntry(MediaEntryKind Kind, string Address, string? Refusal = null)
{
    public bool IsRemote => Kind is MediaEntryKind.Network or MediaEntryKind.Refused;
}

/// <summary>
/// The security policy for everything the main engine opens: direct requests, playlist entries and
/// files that refer to other media. The options are the complete qualified P1 profile
/// (PX-510-NET-QUALIFICATION). Each one alone can be bypassed, so they are only applied together.
/// </summary>
internal static partial class NetworkPolicy
{
    // Without DASH (interrupting it hangs the pinned engine) and without remote playlists.
    internal const string Formats = "hls,mpegts,mov,mp4,matroska,webm,mp3,aac,flac,ogg,wav";

    internal const string UnsupportedAddress = "Only http:// and https:// addresses can be streamed.";
    internal const string CredentialsRefused = "Addresses with a user name or password are not supported.";
    internal const string UnsupportedFormat =
        "This is not a supported stream. Parallax plays media files and HLS; MPEG-DASH and remote playlists are not supported.";
    internal const string OpenFailed =
        "The stream could not be opened. The server may be unavailable, may have refused or redirected the address, or may not have a trusted certificate. Redirects are not followed.";
    internal const string PlaybackFailed = "The stream could not be played.";

    internal static string LoadTimedOut(TimeSpan limit) =>
        $"The server did not start the stream within {limit.TotalSeconds:0} seconds. Check the address or try again later.";

    private static readonly HashSet<string> OpticalSchemes = new(StringComparer.OrdinalIgnoreCase)
        { "bd", "br", "bluray", "bdnav", "brnav", "bluraynav", "dvd", "dvdnav", "dvdread", "cdda" };

    // Engine wrappers around local data. They can nest an address, which would escape the policy.
    private static readonly HashSet<string> LocalSchemes = new(StringComparer.OrdinalIgnoreCase)
        { "file", "archive", "mf", "edl", "memory", "hex", "null", "av", "lavfi", "slice" };

    public static MediaEntry Classify(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return new(MediaEntryKind.Refused, string.Empty, UnsupportedAddress);

        var match = Scheme().Match(name);
        if (!match.Success) return new(MediaEntryKind.Local, name);

        var scheme = match.Groups[1].Value;
        if (OpticalSchemes.Contains(scheme)) return new(MediaEntryKind.Optical, name);
        if (LocalSchemes.Contains(scheme))
            return name.IndexOf("://", match.Length, StringComparison.Ordinal) < 0
                ? new(MediaEntryKind.Local, name)
                : new(MediaEntryKind.Refused, name, UnsupportedAddress);
        if (!scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && !scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return new(MediaEntryKind.Refused, name, UnsupportedAddress);
        return NetworkMediaUrl.TryCreate(name, out var valid, out var problem)
            ? new(MediaEntryKind.Network, NetworkMediaUrl.ToEngineAddress(valid!))
            : new(MediaEntryKind.Refused, name, name.Contains('@') ? CredentialsRefused : problem);
    }

    /// <summary>Options that must be set for the entry before libmpv opens it.</summary>
    public static IReadOnlyList<(string Name, string Value)> OptionsFor(MediaEntry entry) => entry.Kind switch
    {
        MediaEntryKind.Network =>
        [
            // Never let libmpv reopen a refused manifest as a plain playlist.
            ("demuxer", "lavf"),
            ("demuxer-lavf-o", $"protocol_whitelist=[{Protocols(entry.Address)}],format_whitelist=[{Formats}]"),
            ("curl-max-redirects", "0")
        ],
        // A local HLS manifest must not fetch segments outside the policy. libmpv then opens it as a
        // playlist, and each network entry comes back here.
        MediaEntryKind.Local => [("demuxer-lavf-o", "protocol_whitelist=[file,crypto,data]")],
        _ => []
    };

    // A secure source must not be able to pull in unencrypted content. Fail closed: only an
    // unambiguously validated plain HTTP address may allow HTTP in the whitelist.
    private static string Protocols(string address) =>
        NetworkMediaUrl.TryCreate(address, out var uri, out _) && uri!.Scheme == Uri.UriSchemeHttp
            ? "http,https,tls,tcp,crypto,data"
            : "https,tls,tcp,crypto,data";

    public static string DescribeFailure(int error) => error switch
    {
        -17 => UnsupportedFormat, // MPV_ERROR_UNKNOWN_FORMAT
        -13 => OpenFailed,        // MPV_ERROR_LOADING_FAILED
        _ => PlaybackFailed
    };

    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9+.\-]*)://", RegexOptions.CultureInvariant)]
    private static partial Regex Scheme();
}
