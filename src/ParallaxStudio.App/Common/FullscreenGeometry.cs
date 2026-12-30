using System.Windows;

namespace ParallaxStudio.App.Common;

/// <summary>
/// Window limits and fullscreen bounds. Windows reports monitors in pixels; WPF positions and sizes
/// windows in units of 1/96 inch. The two are equal only at 100% display scaling.
/// </summary>
internal static class FullscreenGeometry
{
    /// <summary>
    /// The largest window Windows may allow, in pixels, with its position relative to the monitor.
    /// A borderless window would cover the taskbar when maximized, so it ends at the work area.
    /// Fullscreen is meant to cover it.
    /// </summary>
    public static Int32Rect MaximumBounds(Int32Rect monitor, Int32Rect workArea, bool isFullscreen) =>
        isFullscreen
            ? new(0, 0, monitor.Width, monitor.Height)
            : new(workArea.X - monitor.X, workArea.Y - monitor.Y, workArea.Width, workArea.Height);

    public static Rect ToWindowUnits(Int32Rect pixels, DpiScale scale) =>
        new(pixels.X / scale.DpiScaleX, pixels.Y / scale.DpiScaleY, pixels.Width / scale.DpiScaleX, pixels.Height / scale.DpiScaleY);
}
