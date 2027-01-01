using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;

namespace ParallaxStudio.App.Presentation;

/// <summary>
/// Shows the control regions over the video: creates their windows, keeps them in place and in front,
/// and feeds <see cref="OverlayVisibility"/>. It never touches playback or the video surface.
/// </summary>
public sealed class OverlayManager : IDisposable
{
    private const double Gap = 24;
    private readonly MainWindow _owner;
    private readonly FrameworkElement _stage;
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    // Four regions, and the two bars of the Mini Player after them.
    private readonly OverlayWindow?[] _windows = new OverlayWindow?[6];
    private OverlayWindow? _notice;
    private OverlayWindow? _reveal;
    private bool _active;
    private bool _mini;
    private double _subtitleLift;
    private bool _syncing;
    private bool _keyboardInUse;

    public OverlayManager(MainWindow owner, FrameworkElement stage, MainViewModel viewModel)
    {
        _owner = owner;
        _stage = stage;
        _viewModel = viewModel;
        PointerSource = ReadPointer;
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
        _timer.Tick += (_, _) => Tick();
        _viewModel.PropertyChanged += OnViewModelChanged;
        _owner.LocationChanged += OnOwnerMoved;
        _stage.SizeChanged += OnStageResized;
        _owner.StateChanged += OnOwnerStateChanged;
        StudioAppearanceService.Changed += OnAppearanceChanged;
        ApplySettings();
    }

    internal OverlayVisibility Rules { get; } = new();

    /// <summary>The pointer in screen pixels with the window under it. Replaced in checks.</summary>
    internal Func<(Point Position, nint Window)?> PointerSource { get; set; }

    internal bool IsActive => _active;
    internal event Action<bool>? PointerVisibilityChanged;

    /// <summary>How much of the picture the lower bar covers, in percent. Zero when it is hidden.</summary>
    internal event Action<double>? SubtitleLiftChanged;
    private bool _pointerVisible = true;

    internal OverlayWindow? WindowFor(OverlayRegion region) => !_mini ? _windows[(int)region]
        : region is OverlayRegion.Top or OverlayRegion.Bottom ? _windows[4 + (int)region] : null;
    internal OverlayWindow? Notice => _notice;
    internal OverlayWindow? RevealCard => _reveal;
    private TimeSpan Now => _clock.Elapsed;

    public void ApplySettings()
    {
        Rules.IdleTime = TimeSpan.FromSeconds(_viewModel.FullscreenControlsAutoHideSeconds);
        Rules.RevealOnMovement = _viewModel.FullscreenShowControlsOnMouseMove;
        Rules.KeepBars = !_viewModel.FullscreenHideTransport && !_mini;
        if (_active) RevealBars();
    }

    /// <param name="mini">The Mini Player has its own two bars. Side regions wait for the way back.</param>
    public void SetActive(bool active, bool mini)
    {
        active &= _owner.IsVisible && _owner.WindowState != WindowState.Minimized;
        if (active == _active && mini == _mini) return;
        if (_active) Deactivate();
        _mini = Rules.IsCompact = mini;
        ApplySettings();
        _active = active;
        if (!active) return;
        RevealBars();
        if (!mini)
        {
            // Regions that were open, for example before minimizing, come back with their pins.
            if (_viewModel.IsInfoOpen) Rules.SetPinned(OverlayRegion.Left, _viewModel.IsInfoPinned, Now);
            if (_viewModel.IsOptionsOpen) Rules.SetPinned(OverlayRegion.Right, _viewModel.IsOptionsPinned, Now);
        }

        _timer.Start();
        Tick();
    }

    private void Deactivate()
    {
        _timer.Stop();
        _active = false;
        Rules.Reset();
        foreach (var window in All()) HideAtOnce(window);
        SetPointerVisible(true);
        UpdateSubtitleLift();
    }

    /// <summary>Shows where the controls are, for example after entering fullscreen.</summary>
    public void RevealBars()
    {
        Rules.Reveal(OverlayRegion.Top, Now);
        Rules.Reveal(OverlayRegion.Bottom, Now);
    }

    /// <summary>Changing only the owner's topmost state leaves its overlays behind the video, so all are raised again.</summary>
    public void BringToFront()
    {
        foreach (var window in All()) Raise(window);
    }

    public void Place()
    {
        if (!_active || PresentationSource.FromVisual(_stage) is not { CompositionTarget: { } target }) return;
        var origin = target.TransformFromDevice.Transform(_stage.PointToScreen(new Point()));
        var (width, height) = (_stage.ActualWidth, _stage.ActualHeight);
        if (width < 1 || height < 1) return;
        var scale = (double)_owner.FindResource("StudioTextScale");
        if (_mini)
        {
            PlaceAt(WindowFor(OverlayRegion.Top), origin, 0, 0, width, null);
            PlaceAt(WindowFor(OverlayRegion.Bottom), origin, 0, height - (WindowFor(OverlayRegion.Bottom)?.ActualHeight ?? 0), width, null);
            PlaceAt(_notice, origin, 0, (height - (_notice?.ActualHeight ?? 0)) / 2, width, null);
            return;
        }

        var barHeight = WindowFor(OverlayRegion.Bottom) is { ActualHeight: > 1 } bar ? bar.ActualHeight : 110;
        var topHeight = WindowFor(OverlayRegion.Top) is { ActualHeight: > 1 } top ? top.ActualHeight : 54;
        var sideTop = topHeight + 16;
        var sideHeight = Math.Max(160, height - sideTop - barHeight - Gap - 16);
        void Put(OverlayWindow? window, double x, double y, double w, double? h) => PlaceAt(window, origin, x, y, w, h);

        Put(WindowFor(OverlayRegion.Top), 0, 0, width, null);
        Put(WindowFor(OverlayRegion.Bottom), Gap, height - barHeight - Gap, width - 2 * Gap, null);
        var left = WindowFor(OverlayRegion.Left);
        if (left is not null) left.MaxHeight = sideHeight;
        Put(left, Gap, sideTop, Math.Min(400 * scale, width - 2 * Gap), null);
        var optionsWidth = Math.Min((_viewModel.IsSettingsPanelOpen ? 480 : 400) * scale, width - 2 * Gap);
        Put(WindowFor(OverlayRegion.Right), width - optionsWidth - Gap, sideTop, optionsWidth, Math.Min(sideHeight, 600 * scale));
        var noticeWidth = Math.Min(620 * scale, width - 2 * Gap);
        Put(_notice, (width - noticeWidth) / 2, height - barHeight - Gap - 12 - (_notice?.ActualHeight ?? 0), noticeWidth, null);
        if (_reveal is not null) _reveal.MaxHeight = sideHeight;
        Put(_reveal, Gap, sideTop, Math.Min(RevealWidth * scale, width - 2 * Gap), null);
    }

    private const double RevealWidth = 520;

    private void PlaceAt(OverlayWindow? window, Point origin, double x, double y, double width, double? height)
    {
        if (window is null) return;
        (window.Left, window.Top, window.Width) = (origin.X + x, origin.Y + y, Math.Max(80, width));
        if (height is { } fixedHeight) window.Height = fixedHeight;
        window.ResizableWindow = _viewModel.IsFullscreen || _owner.WindowState != WindowState.Normal ? 0 : new WindowInteropHelper(_owner).Handle;
    }

    /// <summary>Moves the keyboard into a region, revealing it first.</summary>
    public bool FocusRegion(OverlayRegion region)
    {
        if (!_active) return false;
        if (region == OverlayRegion.Left) _viewModel.IsInfoOpen = true;
        else if (region == OverlayRegion.Right) _viewModel.OpenOptions();
        Rules.Reveal(region, Now);
        _keyboardInUse = true;
        Tick();
        if (WindowFor(region) is not { } window) return false;
        window.Activate();
        window.View.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        return window.IsKeyboardFocusWithin;
    }

    /// <summary>F6: the bars, any open side region, then back to the video.</summary>
    public bool FocusNextRegion(bool backwards)
    {
        if (!_active) return false;
        var order = new List<OverlayRegion?> { null, OverlayRegion.Bottom, OverlayRegion.Top };
        if (!_mini && _viewModel.IsInfoOpen) order.Add(OverlayRegion.Left);
        if (!_mini && _viewModel.IsOptionsOpen) order.Add(OverlayRegion.Right);
        OverlayRegion? current = Enum.GetValues<OverlayRegion>().Where(r => WindowFor(r) is { IsKeyboardFocusWithin: true }).Select(r => (OverlayRegion?)r).FirstOrDefault();
        var next = order[(order.IndexOf(current) + (backwards ? order.Count - 1 : 1)) % order.Count];
        if (next is { } region) return FocusRegion(region);
        ReturnFocus();
        return true;
    }

    /// <summary>The main window must be active before a focused region hides, or the keyboard is lost.</summary>
    public void ReturnFocus()
    {
        _keyboardInUse = false;
        _owner.Activate();
        Keyboard.Focus(_owner);
    }

    internal bool CloseMenu() => WindowFor(OverlayRegion.Top)?.View is TopBar bar && bar.CloseMenu();

    internal bool HasFocus => All().Any(window => window.IsKeyboardFocusWithin);

    internal void Tick()
    {
        // A dialog disables these windows. Nothing may move in front of it or fade under it.
        if (!_active || ComponentDispatcher.IsThreadModal) return;

        Rules.Update(Now, LocatePointer(out var isOnReveal), HeldRegions());
        if (!_mini)
        {
            Sync(OverlayRegion.Left, _viewModel.IsInfoOpen, open => _viewModel.IsInfoOpen = open);
            Sync(OverlayRegion.Right, _viewModel.IsOptionsOpen, open => { if (open) _viewModel.OpenOptions(); else _viewModel.CloseOptionsCommand.Execute(null); });
        }

        _viewModel.Reveal.Update(Now, _viewModel.GetRevealFacts(isOnReveal, hasRoom: !_viewModel.IsOptionsOpen || HasRoomForTwo(RevealWidth)));
        PresentReveal();
        foreach (var region in Enum.GetValues<OverlayRegion>())
            if (!_mini || region is OverlayRegion.Top or OverlayRegion.Bottom) Present(region, Rules.IsVisible(region));
        PresentNotice();
        UpdateSubtitleLift();
        SetPointerVisible(!(_viewModel.FullscreenCursorAutoHide && Rules.IsQuiet(Now)));
    }

    // A side region opened at the edge, or faded when idle, changes what the view model calls open.
    private void Sync(OverlayRegion region, bool open, Action<bool> set)
    {
        var visible = Rules.IsVisible(region);
        if (visible == open) return;
        _syncing = true;
        try { set(visible); }
        finally { _syncing = false; }
        if (visible) MakeRoomFor(region);
    }

    private void MakeRoomFor(OverlayRegion region)
    {
        if (HasRoomForTwo(400)) return;
        if (region == OverlayRegion.Left) _viewModel.CloseOptionsCommand.Execute(null);
        else _viewModel.IsInfoOpen = false;
    }

    private bool HasRoomForTwo(double left) =>
        _stage.ActualWidth >= (left + (_viewModel.IsSettingsPanelOpen ? 480 : 400)) * (double)_owner.FindResource("StudioTextScale") + 3 * Gap;

    private HashSet<OverlayRegion> HeldRegions()
    {
        var held = new HashSet<OverlayRegion>();
        foreach (var region in Enum.GetValues<OverlayRegion>())
        {
            if (WindowFor(region) is not { } window) continue;
            var captured = Mouse.Captured as DependencyObject;
            if ((_keyboardInUse && window.IsKeyboardFocusWithin) || (captured is not null && Window.GetWindow(captured) == window)) held.Add(region);
        }

        if (WindowFor(OverlayRegion.Top)?.View is TopBar { IsMenuOpen: true }) held.Add(OverlayRegion.Top);
        if (_viewModel.IsScrubbing) held.Add(OverlayRegion.Bottom);
        // Settings are read and changed at leisure, and a disc scan reports into its page.
        if (_mini) return held;
        if (_viewModel.IsSettingsPanelOpen || (_viewModel.IsBluRayPanelOpen && _viewModel.IsBluRayTitleDiscoveryBusy)) held.Add(OverlayRegion.Right);
        return held;
    }

    private OverlayPointer? LocatePointer(out bool isOnReveal)
    {
        isOnReveal = false;
        if (PointerSource() is not { } pointer || PresentationSource.FromVisual(_stage) is null) return null;
        OverlayRegion? over = null;
        foreach (var region in Enum.GetValues<OverlayRegion>())
            if (WindowFor(region) is { IsShown: true } window && window.Handle == pointer.Window) over = region;
        var isNotice = _notice is { IsShown: true } && _notice.Handle == pointer.Window;
        isOnReveal = _reveal is { IsShown: true } && _reveal.Handle == pointer.Window;
        if (over is null && !isNotice && !isOnReveal && pointer.Window != new WindowInteropHelper(_owner).Handle) return null;
        var position = _stage.PointFromScreen(pointer.Position);
        return new(position.X, position.Y, _stage.ActualWidth, _stage.ActualHeight, over);
    }

    private void Present(OverlayRegion region, bool visible)
    {
        if (!visible)
        {
            if (WindowFor(region) is { IsShown: true } shown) Hide(shown);
            return;
        }

        var window = _windows[(int)region + (_mini ? 4 : 0)] ??= Create(region);
        if (region == OverlayRegion.Right) ShowOptions(window);
        if (window.IsShown) return;
        Show(window);
    }

    private void ShowOptions(OverlayWindow window)
    {
        var host = (ContentControl)window.View;
        var settings = _viewModel.IsSettingsPanelOpen;
        var showsSettings = host.Content is SettingsView;
        if (host.Content is not null && settings == showsSettings) return;
        host.Content = settings ? new SettingsView() : new PlaybackOptionsView { ShowsInfo = false };
        window.SetHeader(settings ? "Settings" : "Playback options");
        Place();
    }

    private void PresentReveal()
    {
        if (!_viewModel.Reveal.IsVisible)
        {
            if (_reveal is { IsShown: true }) Hide(_reveal);
            return;
        }

        _reveal ??= Prepare(new OverlayWindow("Now playing", new MediaRevealView(), new Vector(-12, 0))
        {
            SizeToContent = SizeToContent.Height,
            FadeIn = TimeSpan.FromMilliseconds(320),
            FadeOut = TimeSpan.FromMilliseconds(480)
        });
        if (!_reveal.IsShown) Show(_reveal);
    }

    private void UpdateSubtitleLift()
    {
        var bar = _active ? WindowFor(OverlayRegion.Bottom) : null;
        var covered = bar is { IsShown: true } && _stage.ActualHeight > 1
            ? Math.Min(60, (bar.ActualHeight + (_mini ? 4 : Gap + 8)) / _stage.ActualHeight * 100)
            : 0;
        if (Math.Abs(covered - _subtitleLift) < 0.5 && covered > 0 == _subtitleLift > 0) return;
        _subtitleLift = covered;
        SubtitleLiftChanged?.Invoke(covered);
    }

    private void PresentNotice()
    {
        if (!_viewModel.HasNotice)
        {
            if (_notice is { IsShown: true }) Hide(_notice);
            return;
        }

        _notice ??= Prepare(new OverlayWindow("Notices", new NoticeView(), new Vector(0, 12)) { SizeToContent = SizeToContent.Height });
        if (!_notice.IsShown) Show(_notice);
    }

    private OverlayWindow Create(OverlayRegion region)
    {
        OverlayWindow window;
        if (_mini)
        {
            window = region == OverlayRegion.Top
                ? new OverlayWindow("Mini Player", new MiniPlayerBar { Host = _owner }, new Vector(0, -8)) { SizeToContent = SizeToContent.Height }
                : new OverlayWindow("Playback controls", new TransportBar { IsCompact = true }, new Vector(0, 8)) { SizeToContent = SizeToContent.Height };
            window.Surface.CornerRadius = default;
            window.Surface.BorderThickness = default;
            window.Surface.Padding = region == OverlayRegion.Top ? default : new Thickness(4);
            return Prepare(window);
        }

        switch (region)
        {
            case OverlayRegion.Top:
                window = new OverlayWindow("Sources and window controls", new TopBar { Host = _owner, IsFloating = true }, new Vector(0, -12)) { SizeToContent = SizeToContent.Height };
                window.Surface.CornerRadius = default;
                window.Surface.BorderThickness = new Thickness(0, 0, 0, 1);
                window.Surface.Padding = default;
                break;
            case OverlayRegion.Bottom:
                window = new OverlayWindow("Playback controls", new TransportBar(), new Vector(0, 12)) { SizeToContent = SizeToContent.Height };
                window.Surface.SetResourceReference(System.Windows.Controls.Border.PaddingProperty, "StudioTransportPadding");
                break;
            case OverlayRegion.Left:
                window = new OverlayWindow("Media information", new MediaInfoView(), new Vector(-12, 0)) { SizeToContent = SizeToContent.Height };
                window.UseHeader("Media information", nameof(MainViewModel.IsInfoPinned), _viewModel.CloseInfoCommand);
                break;
            default:
                window = new OverlayWindow("Playback options", new ContentControl { Focusable = false }, new Vector(12, 0));
                window.UseHeader("Playback options", nameof(MainViewModel.IsOptionsPinned), _viewModel.CloseOptionsCommand);
                break;
        }

        return Prepare(window);
    }

    private OverlayWindow Prepare(OverlayWindow window)
    {
        window.DataContext = _viewModel;
        window.Owner = _owner;
        window.SizeChanged += (_, _) => Place();
        window.PreviewKeyDown += (_, _) => _keyboardInUse = true;
        window.PreviewMouseDown += (_, _) => _keyboardInUse = false;
        window.PreviewMouseUp += OnRegionMouseUp;
        window.KeyDown += (_, e) => e.Handled = _owner.HandleKey(e, fromOverlay: true);
        _owner.AcceptDrops(window);
        return window;
    }

    // After a click the keyboard belongs to the video again, so Space and the arrows keep their meaning.
    private void OnRegionMouseUp(object sender, MouseButtonEventArgs e) =>
        _owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_keyboardInUse || !_active || ComponentDispatcher.IsThreadModal || Mouse.Captured is not null) return;
            if (VisualSearch.IsWithin<ComboBox>(Keyboard.FocusedElement) || VisualSearch.IsWithin<ComboBoxItem>(Keyboard.FocusedElement) ||
                VisualSearch.IsWithin<TextBoxBase>(Keyboard.FocusedElement) || !((OverlayWindow)sender).IsKeyboardFocusWithin) return;
            ReturnFocus();
        });

    private void Show(OverlayWindow window)
    {
        window.Topmost = _owner.Topmost;
        Place();
        window.Fade(true);
        Place();
        Raise(window);
    }

    private void Hide(OverlayWindow window)
    {
        if (window.IsKeyboardFocusWithin) ReturnFocus();
        window.Fade(false);
    }

    private void HideAtOnce(OverlayWindow window)
    {
        if (window.IsKeyboardFocusWithin) ReturnFocus();
        window.Fade(false);
        window.Hide();
    }

    private void Raise(OverlayWindow window)
    {
        window.Topmost = _owner.Topmost;
        if (window.IsVisible) SetWindowPos(window.Handle, 0, 0, 0, 0, 0, NoSize | NoMove | NoActivate);
    }

    private IEnumerable<OverlayWindow> All() => _windows.Append(_notice).Append(_reveal).OfType<OverlayWindow>();

    private void SetPointerVisible(bool visible)
    {
        if (_pointerVisible == visible) return;
        _pointerVisible = visible;
        PointerVisibilityChanged?.Invoke(visible);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_active) return;
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsInfoOpen) when !_syncing && !_mini:
                Follow(OverlayRegion.Left, _viewModel.IsInfoOpen);
                break;
            case nameof(MainViewModel.IsOptionsOpen) or nameof(MainViewModel.SidePage) when !_syncing && !_mini:
                Follow(OverlayRegion.Right, _viewModel.IsOptionsOpen);
                break;
            case nameof(MainViewModel.IsInfoPinned) when !_mini:
                Rules.SetPinned(OverlayRegion.Left, _viewModel.IsInfoPinned, Now);
                break;
            case nameof(MainViewModel.IsOptionsPinned) when !_mini:
                Rules.SetPinned(OverlayRegion.Right, _viewModel.IsOptionsPinned, Now);
                break;
            case nameof(MainViewModel.PlayPauseText) when _viewModel.PlayPauseText == "Play":
                Rules.Reveal(OverlayRegion.Bottom, Now);
                break;
            case nameof(MainViewModel.HasNotice):
                Tick();
                break;
        }
    }

    private void Follow(OverlayRegion region, bool open)
    {
        if (open)
        {
            Rules.Reveal(region, Now);
            MakeRoomFor(region);
        }
        else
        {
            if (Rules.IsVisible(region)) Rules.Close(region);
            // Hidden first: the pointer or the keyboard is often on the region that closes, and either would keep it open.
            if (WindowFor(region) is { IsShown: true } window) Hide(window);
        }

        Tick();
    }

    private void OnOwnerMoved(object? sender, EventArgs e) => Place();
    private void OnStageResized(object sender, SizeChangedEventArgs e) => Place();
    private void OnOwnerStateChanged(object? sender, EventArgs e) => _owner.RefreshPresentation();

    private void OnAppearanceChanged()
    {
        foreach (var window in All()) window.FollowTheme();
        Place();
    }

    private static (Point, nint)? ReadPointer() =>
        GetCursorPos(out var point) ? (new Point(point.X, point.Y), GetAncestor(WindowFromPoint(point), 2)) : null;

    public void Dispose()
    {
        _timer.Stop();
        _active = false;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _owner.LocationChanged -= OnOwnerMoved;
        _stage.SizeChanged -= OnStageResized;
        _owner.StateChanged -= OnOwnerStateChanged;
        StudioAppearanceService.Changed -= OnAppearanceChanged;
        foreach (var window in All()) window.Close();
        SetPointerVisible(true);
    }

    private const uint NoSize = 0x0001, NoMove = 0x0002, NoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
