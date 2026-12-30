using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Interop;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;

namespace ParallaxStudio.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly PresentationController _presentation;
    private readonly OverlayManager _overlays;
    private readonly TransportBar _transport = new();
    private readonly PlaybackOptionsView _panel = new() { ShowsInfo = true };
    private SettingsView? _settings;
    private bool _arranging;
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".webm", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg"
    };


    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _presentation = new PresentationController(this, viewModel.Presentation);
        _viewModel.Presentation.ShapeChanged += OnWindowShapeChanged;
        _viewModel.CinemaSettingsChanged += OnCinemaSettingsChanged;
        _viewModel.MediaPresentationChanged += OnMediaPresentationChanged;
        _viewModel.StreamingServiceActivationRequested += OnStreamingServiceActivationRequested;
        _viewModel.StreamingServiceClosed += OnStreamingServiceClosed;
        StreamingServiceHost.HtmlFullscreenChanged += OnStreamingHtmlFullscreenChanged;
        StreamingServiceHost.FullscreenToggleRequested += (_, _) => _viewModel.ToggleFullscreenCommand.Execute(null);
        StreamingServiceHost.CloseRequested += (_, _) => _viewModel.CloseStreamingService();
        StreamingServiceHost.StatusReported += (_, message) => _viewModel.ReportStreamingServiceStatus(message);
        DockedTopBar.Host = this;
        _overlays = new OverlayManager(this, Stage, viewModel);
        _overlays.PointerVisibilityChanged += visible => Cursor = VideoHost.Cursor = visible ? Cursors.Arrow : Cursors.None;
        _viewModel.PropertyChanged += OnViewModelChanged;
        IsVisibleChanged += (_, _) => RefreshPresentation();
        Activated += (_, _) => KeepKeyboard();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WindowProc);
        };
        RefreshPresentation();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeViewAsync();
        RestoreWindowGeometry();
        RefreshPresentation();
    }

    private async void VideoHost_HandleCreated(object? sender, VideoHandleCreatedEventArgs e)
    {
        await _viewModel.AttachVideoAsync(e.Handle);
        UpdateVideoSurfaceVisibility();
    }

    private void OnMediaPresentationChanged(object? sender, EventArgs e) =>
        UpdateVideoSurfaceVisibility();

    private void UpdateVideoSurfaceVisibility()
    {
        var streamingActive = _viewModel.IsStreamingServiceActive;
        VideoHost.Visibility = _viewModel.HasActiveMedia && !streamingActive
            ? Visibility.Visible
            : Visibility.Collapsed;
        StreamingServiceHost.Visibility = streamingActive
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void OnStreamingServiceActivationRequested(object? sender, StreamingServiceActivationEventArgs e)
    {
        UpdateVideoSurfaceVisibility();
        StreamingServiceHost.SetFullscreenMode(_viewModel.IsFullscreen);
        await StreamingServiceHost.OpenServiceAsync(e.Service, e.ProfileDirectory);
    }

    private void OnStreamingServiceClosed(object? sender, EventArgs e)
    {
        StreamingServiceHost.CloseService();
        UpdateVideoSurfaceVisibility();
    }

    private void OnStreamingHtmlFullscreenChanged(object? sender, bool isHtmlFullscreen)
    {
        if (!_viewModel.IsStreamingServiceActive) return;
        _viewModel.SetFullscreen(isHtmlFullscreen);
    }

    private void VideoHost_DoubleClicked(object? sender, EventArgs e)
    {
        if (_viewModel.DoubleClickFullscreen)
            _viewModel.ToggleFullscreenCommand.Execute(null);
    }

    private void RestoreWindowGeometry()
    {
        if (!_viewModel.RememberWindowGeometry) return;
        var settings = _viewModel.GetWindowSettings();
        var size = new Size(settings.WindowWidth, settings.WindowHeight);
        WindowPlacement? saved = settings.WindowLeft is double left && settings.WindowTop is double top
            ? new(new Rect(new Point(left, top), size), settings.IsMaximized)
            : null;
        _presentation.Restore(saved, size);
        if (saved is null && settings.IsMaximized) WindowState = WindowState.Maximized;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _overlays.Dispose();
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel.Presentation.ShapeChanged -= OnWindowShapeChanged;
        _viewModel.CinemaSettingsChanged -= OnCinemaSettingsChanged;
        _viewModel.MediaPresentationChanged -= OnMediaPresentationChanged;
        _viewModel.StreamingServiceActivationRequested -= OnStreamingServiceActivationRequested;
        _viewModel.StreamingServiceClosed -= OnStreamingServiceClosed;
        StreamingServiceHost.DisposeHost();

        if (_viewModel.RememberWindowGeometry)
        {
            var normal = _presentation.NormalPlacement;
            _viewModel.CaptureWindowState(normal.Bounds.Width, normal.Bounds.Height, normal.Bounds.Left, normal.Bounds.Top, normal.IsMaximized);
        }
    }

    internal bool IsInFullscreen => _viewModel.IsFullscreen;
    internal OverlayManager Overlays => _overlays;
    internal TransportBar DockedTransport => _transport;

    internal void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnWindowShapeChanged(object? sender, WindowShapeChangedEventArgs e)
    {
        if (e.Current == WindowShape.Fullscreen) EnterFullscreen();
        else if (e.Previous == WindowShape.Fullscreen) ExitFullscreen();
    }

    private void EnterFullscreen()
    {
        _presentation.EnterFullscreen();
        AfterShapeChange(fullscreen: true);
    }

    private void ExitFullscreen()
    {
        if (_viewModel.IsStreamingServiceActive) _ = StreamingServiceHost.ExitHtmlFullscreenAsync();
        _presentation.ReturnToNormal();
        AfterShapeChange(fullscreen: false);
    }

    private void AfterShapeChange(bool fullscreen)
    {
        StreamingServiceHost.SetFullscreenMode(fullscreen);
        RefreshPresentation();
        // One pass now, so the video takes its new place without a frame in the old one.
        UpdateLayout();
        _overlays.BringToFront();
        _overlays.RevealBars();
        _overlays.Place();
    }

    private void OnCinemaSettingsChanged(object? sender, EventArgs e) => _overlays.ApplySettings();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsOverlayPresentation) or nameof(MainViewModel.IsSidePanelVisible) or nameof(MainViewModel.IsSettingsPanelOpen) or nameof(MainViewModel.HasNotice))
            RefreshPresentation();
    }

    /// <summary>
    /// Arranges the one set of controls around the video, or hands them to the overlays. The video
    /// surface only changes size: it is never removed, recreated or covered.
    /// </summary>
    internal void RefreshPresentation()
    {
        if (_arranging) return;
        _arranging = true;
        try
        {
            var fullscreen = _viewModel.IsFullscreen;
            var docked = !_viewModel.IsOverlayPresentation && !fullscreen;
            var basic = _viewModel.PresentationLayout == PresentationLayout.Basic && !_viewModel.IsStreamingServiceActive;
            static Visibility When(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

            _presentation.SetMinimum(_viewModel.PresentationLayout);
            TopBarFrame.Visibility = When(docked);
            DockedNotice.Visibility = When(docked && _viewModel.HasNotice);
            TransportDeck.Visibility = When(docked && basic);
            TransportHost.Content = docked && basic ? _transport : null;

            var panel = docked && _viewModel.IsSidePanelVisible;
            var settings = panel && _viewModel.IsSettingsPanelOpen;
            SidePanel.Visibility = When(panel);
            SidePanel.SetResourceReference(WidthProperty, settings ? "StudioSettingsWidth" : "StudioSidebarWidth");
            SidePanel.Margin = new Thickness(0, 14, 14, basic ? 0 : 14);
            SettingsHeader.Visibility = When(settings);
            SidePanelHost.Content = !panel ? null : settings ? _settings ??= new SettingsView() : _panel;
            Stage.Margin = docked && basic ? new Thickness(14, 14, 14, 0) : docked && panel ? new Thickness(0, 0, 14, 0) : default;

            VideoHost.ResizableWindow = docked || fullscreen || WindowState != WindowState.Normal ? 0 : new WindowInteropHelper(this).Handle;
            UpdateVideoSurfaceVisibility();
        }
        finally { _arranging = false; }

        _overlays.SetActive(_viewModel.IsOverlayPresentation);
        KeepKeyboard();
    }

    // The control that opened a film is often one that has just left this window. WPF then keeps the
    // focus on something nobody can see, and no shortcut works until the user clicks.
    private void KeepKeyboard()
    {
        if (!IsActive || StreamingServiceHost.IsVisible) return;
        if (Keyboard.FocusedElement is UIElement { IsVisible: true } focused && focused != this && !_overlays.IsActive) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsActive && !ComponentDispatcher.IsThreadModal && !StreamingServiceHost.IsVisible &&
                (_overlays.IsActive || Keyboard.FocusedElement is not UIElement { IsVisible: true })) Keyboard.Focus(this);
        });
    }

    internal void AcceptDrops(Window window)
    {
        window.DragOver += Window_DragOver;
        window.Drop += Window_Drop;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = TryGetDroppedMedia(e.Data, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (TryGetDroppedMedia(e.Data, out var path))
        {
            await _viewModel.OpenPathAsync(path!);
        }
        e.Handled = true;
    }

    private static bool TryGetDroppedMedia(IDataObject data, out string? path)
    {
        path = null;
        if (!data.GetDataPresent(DataFormats.FileDrop) || data.GetData(DataFormats.FileDrop) is not string[] files)
            return false;
        path = files.FirstOrDefault(file => File.Exists(file) && SupportedExtensions.Contains(Path.GetExtension(file)));
        return path is not null;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e) => e.Handled = HandleKey(e, fromOverlay: false);

    // Tab would otherwise find nothing: the controls are in other windows.
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && _overlays.IsActive)
            e.Handled = _overlays.FocusRegion(OverlayRegion.Bottom);
    }

    internal bool HandleKey(KeyEventArgs e, bool fromOverlay)
    {
        if (e.Key == Key.Escape && (DockedTopBar.CloseMenu() || _overlays.CloseMenu())) return true;
        if (_viewModel.IsStreamingServiceActive)
        {
            if (!_viewModel.IsFullscreen || (e.Key != Key.F11 && (e.Key != Key.Escape || !_viewModel.EscapeExitsFullscreen)))
                return e.Key == Key.Escape && _viewModel.TryStepBack();
            _viewModel.ToggleFullscreenCommand.Execute(null);
            return true;
        }

        if (e.Key == Key.F6 && _overlays.IsActive) return _overlays.FocusNextRegion(Keyboard.Modifiers == ModifierKeys.Shift);
        if (TransportKeyboardShortcuts.TryHandle(_viewModel, e)) return true;
        if (e.Key != Key.Escape || !fromOverlay || !_overlays.HasFocus) return false;
        _overlays.ReturnFocus();
        return true;
    }

    private const int WmGetMinMaxInfo = 0x0024;

    private nint WindowProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            ApplyMonitorLimits(hwnd, lParam, _viewModel.IsFullscreen);
            handled = true;
        }
        return nint.Zero;
    }

    private static void ApplyMonitorLimits(nint hwnd, nint lParam, bool isFullscreen)
    {
        if (Monitors.Nearest(hwnd) is not { } monitor) return;

        var minMax = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var bounds = FullscreenGeometry.MaximumBounds(monitor.Bounds, monitor.WorkArea, isFullscreen);
        minMax.MaxPosition.X = bounds.X;
        minMax.MaxPosition.Y = bounds.Y;
        minMax.MaxSize.X = bounds.Width;
        minMax.MaxSize.Y = bounds.Height;
        minMax.MaxTrackSize = minMax.MaxSize;
        Marshal.StructureToPtr(minMax, lParam, true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }
}
