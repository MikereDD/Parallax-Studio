using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Interop;

namespace ParallaxStudio.App.Presentation;

/// <summary>
/// The only code that sizes, places or raises the main window. It never touches playback, and the
/// native video surface keeps its handle through every change.
/// </summary>
public sealed class PresentationController
{
    private readonly Window _window;
    private readonly PresentationState _state;
    private WindowPlacement _normal;

    public PresentationController(Window window, PresentationState state)
    {
        _window = window;
        _state = state;
    }

    /// <summary>The normal window, also while another shape is shown. This is what gets saved.</summary>
    public WindowPlacement NormalPlacement => _state.Shape == WindowShape.Normal ? Current() : _normal;

    /// <summary>Basic needs room for its panel and transport; Immersive only for the video and its bars.</summary>
    public void SetMinimum(PresentationLayout layout)
    {
        var (width, height) = layout == PresentationLayout.Basic ? (1020, 680) : (820, 520);
        if (_window.MinWidth == width && _window.MinHeight == height) return;
        _window.MinWidth = width;
        _window.MinHeight = height;
        // While another shape is shown, the window it returns to must still fit the layout.
        _normal = _normal with { Bounds = new Rect(_normal.Bounds.Location, new Size(Math.Max(width, _normal.Bounds.Width), Math.Max(height, _normal.Bounds.Height))) };
    }

    public void Restore(WindowPlacement? saved, Size size)
    {
        _window.Width = Math.Max(_window.MinWidth, size.Width);
        _window.Height = Math.Max(_window.MinHeight, size.Height);
        if (saved is not { } placement) return;

        var scale = VisualTreeHelper.GetDpi(_window);
        var areas = Monitors.All().Select(monitor => FullscreenGeometry.ToWindowUnits(monitor.WorkArea, scale)).ToArray();
        var wanted = new Rect(placement.Bounds.Left, placement.Bounds.Top, _window.Width, _window.Height);
        SetBounds(WindowPlacementPolicy.Restore(wanted, areas, new Size(_window.MinWidth, _window.MinHeight)));
        if (placement.IsMaximized) _window.WindowState = WindowState.Maximized;
    }

    public void EnterFullscreen()
    {
        _normal = Current();
        var handle = new WindowInteropHelper(_window).Handle;
        var bounds = Monitors.Nearest(handle) is { } monitor
            ? FullscreenGeometry.ToWindowUnits(monitor.Bounds, VisualTreeHelper.GetDpi(_window))
            : new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        _window.WindowState = WindowState.Normal;
        _window.ResizeMode = ResizeMode.NoResize;
        SetBounds(bounds);
        _window.Topmost = true;
    }

    public void ReturnToNormal()
    {
        _window.Topmost = false;
        _window.ResizeMode = ResizeMode.CanResize;
        _window.WindowState = WindowState.Normal;
        SetBounds(_normal.Bounds);
        if (_normal.IsMaximized) _window.WindowState = WindowState.Maximized;
    }

    private WindowPlacement Current() => _window.WindowState == WindowState.Normal
        ? new(new Rect(_window.Left, _window.Top, _window.Width, _window.Height), false)
        : new(_window.RestoreBounds, _window.WindowState == WindowState.Maximized);

    private void SetBounds(Rect bounds)
    {
        _window.Left = bounds.Left;
        _window.Top = bounds.Top;
        _window.Width = bounds.Width;
        _window.Height = bounds.Height;
    }
}
