using System.Text.Json.Serialization;

namespace ParallaxStudio.Core.Models;

/// <summary>
/// User-configured streaming service entry persisted in services.json.
/// Contains only configuration metadata; never holds authentication tokens or cookies.
/// </summary>
public sealed class StreamingServiceEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool AllowHttpForLocal { get; set; }

    [JsonIgnore]
    public string DisplayOrigin => StreamingServiceUrl.DescribeOrigin(Url);
}
