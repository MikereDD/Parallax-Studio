using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ParallaxStudio.Core;

/// <summary>
/// Validation, local-HTTP classification, origin redaction, and safe profile-id rules for
/// embedded WebView2 streaming services. Never exposes paths, queries, fragments, or credentials
/// in diagnostic text.
/// </summary>
public static class StreamingServiceUrl
{
    public const int MaxLength = 2048;

    public static bool TryCreate(string? input, bool allowHttpForLocal, out Uri? address, out string problem)
    {
        address = null;
        problem = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            problem = "Enter a website address.";
            return false;
        }

        var trimmed = input.Trim();
        if (trimmed.Length > MaxLength)
        {
            problem = "The address is too long.";
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                problem = "The address contains unsupported control characters.";
                return false;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) || !parsed.IsAbsoluteUri)
        {
            problem = "Enter a complete HTTPS address (for example, https://www.primevideo.com).";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            problem = "Embedded user names and passwords are not allowed in service addresses.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host))
        {
            problem = "The address must include a server host name.";
            return false;
        }

        if (parsed.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            address = parsed;
            return true;
        }

        if (parsed.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (!allowHttpForLocal)
            {
                problem = "HTTPS is required. Enable 'Allow HTTP for local / self-hosted service' for a local server.";
                return false;
            }

            if (!IsLocalOrPrivateHost(parsed.Host))
            {
                problem = "HTTP is only allowed for localhost or local network addresses. Use HTTPS for public services.";
                return false;
            }

            address = parsed;
            return true;
        }

        problem = "Only HTTPS addresses (or HTTP for local / self-hosted services) are supported.";
        return false;
    }

    /// <summary>
    /// Validates an in-browser navigation or popup target. Allows HTTPS, allows HTTP only for
    /// local/private hosts when explicitly opted in for that service, and allows transient about:blank.
    /// Rejects file:, javascript:, custom schemes, and embedded credentials.
    /// </summary>
    public static bool IsAllowedBrowserUri(string? uriText, bool allowHttpForLocal)
    {
        if (string.IsNullOrWhiteSpace(uriText)) return false;
        var trimmed = uriText.Trim();
        if (trimmed.Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return true;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || !uri.IsAbsoluteUri) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host)) return false;

        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return true;
        if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return allowHttpForLocal && IsLocalOrPrivateHost(uri.Host);

        return false;
    }

    /// <summary>
    /// Returns only scheme and authority (host and non-default port). Never includes path,
    /// query parameters, fragments, or credentials.
    /// </summary>
    public static string DescribeOrigin(string? uriText)
    {
        if (string.IsNullOrWhiteSpace(uriText)) return string.Empty;
        if (uriText.Trim().Equals("about:blank", StringComparison.OrdinalIgnoreCase)) return "about:blank";
        return Uri.TryCreate(uriText.Trim(), UriKind.Absolute, out var uri) ? DescribeOrigin(uri) : string.Empty;
    }

    public static string DescribeOrigin(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || string.IsNullOrWhiteSpace(uri.Host)) return string.Empty;
        var scheme = uri.Scheme.ToLowerInvariant();
        var host = uri.IdnHost.ToLowerInvariant();
        if (uri.HostNameType == UriHostNameType.IPv6 && !host.StartsWith('[')) host = $"[{host}]";
        return uri.IsDefaultPort ? $"{scheme}://{host}" : $"{scheme}://{host}:{uri.Port}";
    }

    public static bool IsLocalOrPrivateHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var clean = host.Trim().Trim('[', ']').TrimEnd('.');
        if (clean.Length == 0) return false;

        if (clean.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;

        if (IPAddress.TryParse(clean, out var ip))
        {
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                return b[0] == 10
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168)
                    || (b[0] == 169 && b[1] == 254)
                    || b[0] == 127;
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var b = ip.GetAddressBytes();
                // Unique local fc00::/7 or link-local fe80::/10
                return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);
            }

            return false;
        }

        // Single-label LAN hostnames (e.g. "jellyfin", "plex") or reserved local suffixes.
        if (!clean.Contains('.')) return true;

        return clean.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || clean.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || clean.EndsWith(".home", StringComparison.OrdinalIgnoreCase)
            || clean.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase)
            || clean.EndsWith(".internal", StringComparison.OrdinalIgnoreCase);
    }

    public static string CreateNewProfileId() => Guid.NewGuid().ToString("N")[..16];

    /// <summary>
    /// Validates that a profile identifier is a safe, single-segment directory name.
    /// </summary>
    public static string SanitizeProfileId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Service profile id is required.", nameof(id));

        var trimmed = id.Trim().ToLowerInvariant();
        if (trimmed.Length > 64)
            throw new ArgumentException("Service profile id is too long.", nameof(id));

        var sb = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_')
                sb.Append(ch);
            else
                throw new ArgumentException("Service profile id contains invalid characters.", nameof(id));
        }

        if (sb.Length == 0 || trimmed is "." or "..")
            throw new ArgumentException("Service profile id is invalid.", nameof(id));

        return sb.ToString();
    }
}
