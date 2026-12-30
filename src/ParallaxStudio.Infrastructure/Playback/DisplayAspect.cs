using System.Globalization;

namespace ParallaxStudio.Infrastructure.Playback;

internal static class DisplayAspect
{
    /// <summary>Shape of the decoded picture. The engine reports it before rotation, so quarter turns swap the sides.</summary>
    public static double Read(LibMpvLibrary library, nint context) => Calculate(
        library.GetProperty(context, "video-params/dw"),
        library.GetProperty(context, "video-params/dh"),
        library.GetProperty(context, "video-params/rotate"));

    internal static double Calculate(string? width, string? height, string? rotation)
    {
        if (!TryParse(width, out var w) || !TryParse(height, out var h) || w <= 0 || h <= 0) return 0;
        var aspect = TryParse(rotation, out var degrees) && Math.Abs(degrees % 180) == 90 ? h / w : w / h;
        // Outside this range the numbers are damaged, not a picture.
        return aspect is >= 0.1 and <= 10 ? Math.Round(aspect, 4) : 0;
    }

    private static bool TryParse(string? value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
}
