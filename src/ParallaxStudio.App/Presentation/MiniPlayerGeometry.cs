using System.Windows;

namespace ParallaxStudio.App.Presentation;

/// <summary>Size and place of the Mini Player. The picture keeps its shape; <c>extra</c> is the height of a bar above it.</summary>
internal static class MiniPlayerGeometry
{
    public const double DefaultWidth = 480, MinimumWidth = 320, DefaultAspect = 16d / 9;
    private const double Gap = 24, GripWidth = 120, GripHeight = 60, LargestShare = 0.9;

    /// <summary>The wanted length is that of the longer side, so upright video does not become a tower.</summary>
    public static Size Fit(double length, double aspect, double extra, Size screen)
    {
        aspect = Shape(aspect);
        if (!double.IsFinite(length)) length = DefaultWidth;
        var width = Math.Min(Math.Max(MinimumWidth, length * Math.Min(1, aspect)), screen.Width * LargestShare);
        width = Math.Min(width, Math.Max(1, screen.Height * LargestShare - extra) * aspect);
        return new Size(Math.Round(width), Math.Round(width / aspect + extra));
    }

    /// <summary>The length that <see cref="Fit"/> turns into this window again.</summary>
    public static double Length(Size window, double extra) => Math.Max(window.Width, window.Height - extra);

    /// <summary>A remembered place while enough of it can be seen and reached; otherwise the lower right of the nearest screen.</summary>
    public static Rect Place(Size size, Point? saved, IReadOnlyList<Rect> screens, Rect current)
    {
        if (saved is not { } point || !double.IsFinite(point.X) || !double.IsFinite(point.Y)) return Corner(size, current);
        var wanted = new Rect(point, size);
        if (screens.Any(screen => IsReachable(wanted, screen))) return wanted;
        return Corner(size, screens.Count == 0 ? current : screens.MinBy(screen => Distance(wanted, screen)));
    }

    /// <summary>A new shape at the same place. A window that was fully on its screen stays fully on it.</summary>
    public static Rect Reshape(Rect window, Size size, IReadOnlyList<Rect> screens)
    {
        var next = new Rect(window.Location, size);
        foreach (var screen in screens)
        {
            if (!screen.Contains(window)) continue;
            next.X = Math.Max(screen.Left, Math.Min(next.X, screen.Right - size.Width));
            next.Y = Math.Max(screen.Top, Math.Min(next.Y, screen.Bottom - size.Height));
        }

        return next;
    }

    /// <summary>
    /// Keeps the shape while the user drags an edge or corner. The opposite side stays where it is.
    /// </summary>
    /// <param name="edge">As Windows numbers it: 1 left, 2 right, 3 top, 4 to 5 top corners, 6 bottom, 7 to 8 bottom corners.</param>
    public static Rect Resize(int edge, Rect proposed, double aspect, double extra, double minimumWidth, Size largest)
    {
        aspect = Shape(aspect);
        var width = edge is 3 or 6 ? (proposed.Height - extra) * aspect : proposed.Width;
        width = Math.Min(Math.Max(minimumWidth, width), Math.Min(largest.Width, (largest.Height - extra) * aspect));
        var height = width / aspect + extra;
        var left = edge is 1 or 4 or 7 ? proposed.Right - width : proposed.Left;
        var top = edge is 3 or 4 or 5 ? proposed.Bottom - height : proposed.Top;
        return new Rect(Math.Round(left), Math.Round(top), Math.Round(width), Math.Round(height));
    }

    private static double Shape(double aspect) => double.IsFinite(aspect) && aspect > 0 ? aspect : DefaultAspect;

    private static Rect Corner(Size size, Rect screen) => new(
        Math.Max(screen.Left, screen.Right - size.Width - Gap), Math.Max(screen.Top, screen.Bottom - size.Height - Gap), size.Width, size.Height);

    private static bool IsReachable(Rect window, Rect screen)
    {
        var seen = Rect.Intersect(window, screen);
        return !seen.IsEmpty && seen.Width >= Math.Min(GripWidth, window.Width) && seen.Height >= Math.Min(GripHeight, window.Height);
    }

    private static double Distance(Rect window, Rect screen)
    {
        var (x, y) = (window.Left + window.Width / 2, window.Top + window.Height / 2);
        return (new Point(Math.Clamp(x, screen.Left, screen.Right), Math.Clamp(y, screen.Top, screen.Bottom)) - new Point(x, y)).LengthSquared;
    }
}
