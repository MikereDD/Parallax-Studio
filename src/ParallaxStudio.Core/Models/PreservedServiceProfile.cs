namespace ParallaxStudio.Core.Models;

/// <summary>
/// Metadata for a retained browser profile folder under LocalAppData\ParallaxStudio\services.
/// Never stores authentication cookies, tokens, or browser contents.
/// </summary>
public sealed class PreservedServiceProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool AllowHttpForLocal { get; set; }
    public DateTimeOffset? PreservedUtc { get; set; }

    public bool CanRestore =>
        !string.IsNullOrWhiteSpace(Name) &&
        StreamingServiceUrl.TryCreate(Url, AllowHttpForLocal, out _, out _);

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name) ? Name : $"Unlinked profile ({Id})";

    public string DisplayOrigin =>
        CanRestore
            ? StreamingServiceUrl.DescribeOrigin(Url)
            : "Original service metadata unavailable — delete permanently if no longer needed";
}
