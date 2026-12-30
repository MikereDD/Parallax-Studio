using System.Windows;

namespace ParallaxStudio.App.Presentation;

public readonly record struct WindowPlacement(Rect Bounds, bool IsMaximized);

internal static class WindowPlacementPolicy
{
    // Enough of the title bar to see the window and drag it.
    private const double TitleHeight = 48, MinimumGrip = 160;

    /// <summary>
    /// Returns saved bounds unchanged while their title bar is reachable on a real monitor. Otherwise the
    /// window moves to the nearest work area. The desktop's bounding box is not used: it includes gaps
    /// between monitors where nothing is visible.
    /// </summary>
    public static Rect Restore(Rect saved, IReadOnlyList<Rect> workAreas, Size minimum)
    {
        if (workAreas.Count == 0 || workAreas.Any(area => IsReachable(saved, area))) return saved;

        var nearest = workAreas.MinBy(area => Distance(saved, area));
        var width = Math.Max(minimum.Width, Math.Min(saved.Width, nearest.Width));
        var height = Math.Max(minimum.Height, Math.Min(saved.Height, nearest.Height));
        return new Rect(
            nearest.Left + Math.Max(0, (nearest.Width - width) / 2),
            nearest.Top + Math.Max(0, (nearest.Height - height) / 2),
            width,
            height);
    }

    private static bool IsReachable(Rect window, Rect area)
    {
        var title = Rect.Intersect(new Rect(window.Left, window.Top, window.Width, TitleHeight), area);
        return !title.IsEmpty && title.Width >= Math.Min(MinimumGrip, window.Width) && title.Height >= TitleHeight / 2;
    }

    private static double Distance(Rect window, Rect area)
    {
        var x = window.Left + window.Width / 2;
        var y = window.Top + window.Height / 2;
        return (new Point(Math.Clamp(x, area.Left, area.Right), Math.Clamp(y, area.Top, area.Bottom)) - new Point(x, y)).LengthSquared;
    }
}
