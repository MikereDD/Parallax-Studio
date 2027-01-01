using System.Runtime.InteropServices;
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
    // What the window really is. The state changes first, so for a moment it is already ahead.
    private bool _isMini;
    private double _miniAspect;
    private double _miniExtra;
    private double _miniLength;
    private Size _miniFitted;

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
        if (_isMini) return;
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

    /// <param name="previous">Only a normal window is worth remembering as the place to return to.</param>
    public void EnterFullscreen(WindowShape previous)
    {
        if (previous == WindowShape.Normal) _normal = Current();
        else LeaveMini();
        var handle = new WindowInteropHelper(_window).Handle;
        var bounds = Monitors.Nearest(handle) is { } monitor
            ? FullscreenGeometry.ToWindowUnits(monitor.Bounds, VisualTreeHelper.GetDpi(_window))
            : new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        _window.WindowState = WindowState.Normal;
        _window.ResizeMode = ResizeMode.NoResize;
        SetBounds(bounds);
        _window.Topmost = true;
    }

    private Rect MiniBounds => new(_window.Left, _window.Top, _window.Width, _window.Height);

    /// <summary>What is remembered of the Mini Player: its place and the length of its longer side.</summary>
    public (Point Place, double Length) MiniPlacement => (new Point(_window.Left, _window.Top),
        // Only the user changes the length. A window narrowed or widened by its limits still means the old one.
        MiniBounds.Size == _miniFitted ? _miniLength : MiniPlayerGeometry.Length(MiniBounds.Size, _miniExtra));

    /// <param name="aspect">Shape of the picture; zero while unknown.</param>
    /// <param name="extra">Height of a bar that stays above the picture.</param>
    public void EnterMini(WindowShape previous, double aspect, double extra, double length, Point? place, bool alwaysOnTop)
    {
        if (previous == WindowShape.Normal) _normal = Current();
        (_isMini, _miniAspect, _miniExtra) = (true, aspect, extra);
        var (screens, current) = Screens();
        _window.WindowState = WindowState.Normal;
        _window.ResizeMode = ResizeMode.CanResize;
        // Snapping and maximizing would break the shape of the picture.
        SetMaximizeButton(false);
        (_window.MinWidth, _window.MinHeight) = (0, 0);
        (_miniLength, _miniFitted) = (length, MiniPlayerGeometry.Fit(length, aspect, extra, current.Size));
        SetBounds(MiniPlayerGeometry.Place(_miniFitted, place, screens, current));
        _window.Topmost = alwaysOnTop;
    }

    /// <summary>Follows a picture of another shape, or a bar of another height.</summary>
    public void ReshapeMini(double aspect, double extra)
    {
        if (!_isMini || (aspect == _miniAspect && Math.Abs(extra - _miniExtra) < 0.5)) return;
        var length = MiniPlacement.Length;
        (_miniAspect, _miniExtra) = (aspect, extra);
        var (screens, current) = Screens();
        (_miniLength, _miniFitted) = (length, MiniPlayerGeometry.Fit(length, aspect, extra, current.Size));
        SetBounds(MiniPlayerGeometry.Reshape(MiniBounds, _miniFitted, screens));
    }

    private void LeaveMini()
    {
        _isMini = false;
        SetMaximizeButton(true);
    }

    public void SetMiniOnTop(bool alwaysOnTop)
    {
        if (_isMini) _window.Topmost = alwaysOnTop;
    }

    /// <summary>The user drags an edge: Windows proposes a rectangle in screen pixels and takes the corrected one.</summary>
    public Rect LimitMiniResize(int edge, Rect proposed)
    {
        var scale = VisualTreeHelper.GetDpi(_window);
        var (_, current) = Screens();
        return MiniPlayerGeometry.Resize(edge, proposed, _miniAspect, _miniExtra * scale.DpiScaleY, MiniPlayerGeometry.MinimumWidth * scale.DpiScaleX,
            new Size(current.Width * scale.DpiScaleX, current.Height * scale.DpiScaleY));
    }

    public void ReturnToNormal()
    {
        LeaveMini();
        SetMinimum(_state.Layout);
        _window.Topmost = false;
        _window.ResizeMode = ResizeMode.CanResize;
        _window.WindowState = WindowState.Normal;
        SetBounds(_normal.Bounds);
        if (_normal.IsMaximized) _window.WindowState = WindowState.Maximized;
    }

    private (Rect[] All, Rect Current) Screens()
    {
        var scale = VisualTreeHelper.GetDpi(_window);
        var all = Monitors.All().Select(monitor => FullscreenGeometry.ToWindowUnits(monitor.WorkArea, scale)).ToArray();
        return (all, Monitors.Nearest(new WindowInteropHelper(_window).Handle) is { } nearest
            ? FullscreenGeometry.ToWindowUnits(nearest.WorkArea, scale)
            : SystemParameters.WorkArea);
    }

    private void SetMaximizeButton(bool allowed)
    {
        const int style = -16, maximizeBox = 0x00010000;
        var handle = new WindowInteropHelper(_window).Handle;
        if (handle == 0) return;
        var current = GetWindowLong(handle, style);
        SetWindowLong(handle, style, allowed ? current | maximizeBox : current & ~maximizeBox);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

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
