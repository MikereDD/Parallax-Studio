using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ParallaxStudio.Core;

/// <summary>
/// Validation, presentation and redaction of network media addresses. Paths and queries can carry
/// access tokens, so nothing here ever presents more than the scheme and the server.
/// </summary>
public static partial class NetworkMediaUrl
{
    public const string SourcePrefix = "Network stream";
    public const int MaximumLength = 8192;

    /// <summary>Accepts an absolute HTTP or HTTPS address without embedded credentials.</summary>
    public static bool TryCreate(string? text, out Uri? address, out string? problem)
    {
        address = null;
        text = text?.Trim();
        problem = string.IsNullOrEmpty(text) ? "Enter the address of a stream."
            : text.Length > MaximumLength ? "This address is too long."
            : text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? "The address must not contain spaces or line breaks."
            : !HttpScheme().IsMatch(text) ? "Enter a full address that starts with http:// or https://."
            : null;
        if (problem is not null) return false;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed) || string.IsNullOrEmpty(parsed.Host) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            problem = "This is not a valid stream address.";
            return false;
        }

        // An empty user name ("https://@host") is refused too: it has no legitimate use here.
        if (parsed.UserInfo.Length > 0 || Authority(text!).Contains('@'))
        {
            problem = "Addresses with a user name or password are not supported.";
            return false;
        }

        address = parsed;
        return true;
    }

    /// <summary>The address handed to the engine. A fragment is never sent to a server.</summary>
    public static string ToEngineAddress(Uri address) =>
        address.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);

    public static string Host(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : SourcePrefix;

    /// <summary>Safe to show, store and log: "Network stream • https://host:port".</summary>
    public static string SourceLabel(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.Length > 0
            ? $"{SourcePrefix} • {uri.Scheme}://{uri.Host}{(uri.IsDefaultPort ? string.Empty : $":{uri.Port}")}"
            : SourcePrefix;

    public static bool IsNetworkSource(string? source) =>
        source?.StartsWith(SourcePrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Reduces every network address in a text to its scheme and server.</summary>
    public static string Redact(string text) =>
        text.Contains("://", StringComparison.Ordinal) ? AnyAddress().Replace(text, RedactMatch) : text;

    private static string RedactMatch(Match match)
    {
        var server = match.Groups["server"].Value;
        server = server[(server.LastIndexOf('@') + 1)..];
        return match.Groups["rest"].Length > 0
            ? $"{match.Groups["scheme"].Value}://{server}/[redacted]"
            : $"{match.Groups["scheme"].Value}://{server}";
    }

    private static string Authority(string text)
    {
        var start = text.IndexOf("://", StringComparison.Ordinal) + 3;
        var end = text.IndexOfAny(['/', '\\', '?', '#'], start);
        return end < 0 ? text[start..] : text[start..end];
    }

    [GeneratedRegex(@"^https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpScheme();

    // Only schemes that reach a server. Optical and local engine sources (bd://, file://) stay readable.
    [GeneratedRegex(@"(?<scheme>\b(?:https?|ftps?|sftp|rtsps?|rtmp[a-z]*|mms[a-z]*|srt|rist|smb|wss?|tls|tcp|udp|rtp))://(?<server>[^\s/\\?#'""<>]*)(?<rest>[/\\?#][^\s'""<>]*)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyAddress();
}

/// <summary>
/// Redacts engine messages. Beyond whole addresses, the engine can print relative names from a
/// remote playlist ("seg1.ts?token=..."), so query strings and the remembered parts of the
/// addresses used in this session are removed as well. Thread-safe.
/// </summary>
public sealed partial class NetworkMessageRedactor
{
    private const int MinimumValueLength = 6;
    private const int MinimumPathLength = 12; // shorter path parts are ordinary words such as "video"
    private readonly ConcurrentDictionary<string, byte> _secrets = new(StringComparer.Ordinal);

    public void Remember(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return;
        if (_secrets.Count > 4096) _secrets.Clear(); // the address and query patterns still apply
        foreach (var part in uri.AbsolutePath.Split('/')) Add(part, MinimumPathLength);
        foreach (var part in uri.Query.TrimStart('?').Split('&').Append(uri.Fragment.TrimStart('#')))
        {
            Add(part, MinimumValueLength);
            Add(part[(part.IndexOf('=') + 1)..], MinimumValueLength);
        }

        // Marks that network messages can arrive, even when no part is long enough to remember.
        _secrets.TryAdd(string.Empty, 0);
    }

    public string Redact(string text)
    {
        text = NetworkMediaUrl.Redact(text);
        if (_secrets.IsEmpty) return text;
        text = BareQuery().Replace(text, "?[redacted]");
        foreach (var secret in _secrets.Keys.Where(secret => secret.Length > 0).OrderByDescending(secret => secret.Length))
            text = text.Replace(secret, "[redacted]", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private void Add(string value, int minimumLength)
    {
        if (value.Length < minimumLength) return;
        _secrets.TryAdd(value, 0);
        _secrets.TryAdd(Uri.UnescapeDataString(value), 0);
    }

    [GeneratedRegex(@"(?<=[\w/.\-%])\?[^\s'""<>]+", RegexOptions.CultureInvariant)]
    private static partial Regex BareQuery();
}
