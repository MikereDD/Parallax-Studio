using System.IO;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Interop;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.App.ViewModels;

namespace ParallaxStudio.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly PresentationController _presentation;
    private readonly DispatcherTimer _fullscreenUiTimer;
    private FullscreenControlsWindow? _fullscreenControlsWindow;
    private NativePoint _lastCursorPoint;
    private DateTime _lastFullscreenActivityUtc;
    private bool _fullscreenCursorHidden;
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
        _fullscreenUiTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _fullscreenUiTimer.Tick += FullscreenUiTimer_Tick;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(hwnd)?.AddHook(WindowProc);
        };
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _viewModel.InitializeViewAsync();
        RestoreWindowGeometry();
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
        _fullscreenUiTimer.Stop();
        SetFullscreenCursorVisible(true);
        if (_fullscreenControlsWindow is not null)
        {
            _fullscreenControlsWindow.Close();
            _fullscreenControlsWindow = null;
        }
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

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnWindowShapeChanged(object? sender, WindowShapeChangedEventArgs e)
    {
        if (e.Current == WindowShape.Fullscreen) EnterFullscreen();
        else if (e.Previous == WindowShape.Fullscreen) ExitFullscreen();
    }

    private void EnterFullscreen()
    {
        _viewModel.IsTracksPanelOpen = false;

        TitleBarRow.Height = new GridLength(0);
        SidebarColumn.Width = new GridLength(0);
        MainContentGrid.Margin = new Thickness(0);
        VideoBorder.Margin = new Thickness(0);
        _presentation.EnterFullscreen();
        StreamingServiceHost.SetFullscreenMode(true);

        GetCursorPos(out _lastCursorPoint);
        _lastFullscreenActivityUtc = DateTime.UtcNow;
        SetFullscreenCursorVisible(true);
        if (!_viewModel.IsStreamingServiceActive)
        {
            _fullscreenUiTimer.Start();
            RefreshFullscreenUiState(showControls: true);
        }
    }

    private void ExitFullscreen()
    {
        _fullscreenUiTimer.Stop();
        HideFullscreenControls();
        SetFullscreenCursorVisible(true);
        StreamingServiceHost.SetFullscreenMode(false);
        if (_viewModel.IsStreamingServiceActive)
        {
            _ = StreamingServiceHost.ExitHtmlFullscreenAsync();
        }

        // Temporarily remove the native HWND video surface while WPF restores the
        // normal grid. This prevents the fullscreen-sized child window from
        // painting over the sidebar until its host receives the new bounds.
        VideoHost.Visibility = Visibility.Collapsed;

        TitleBarRow.Height = new GridLength(48);
        SidebarColumn.Width = GridLength.Auto;
        MainContentGrid.Margin = new Thickness(20, 18, 20, 12);
        VideoBorder.Margin = new Thickness(0, 0, 14, 0);

        _presentation.ReturnToNormal();

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            MainContentGrid.InvalidateMeasure();
            MainContentGrid.InvalidateArrange();
            VideoBorder.InvalidateMeasure();
            VideoBorder.InvalidateArrange();
            UpdateLayout();

            UpdateVideoSurfaceVisibility();
            VideoHost.InvalidateMeasure();
            VideoHost.InvalidateArrange();
            UpdateLayout();
        }));
    }

    private void OnCinemaSettingsChanged(object? sender, EventArgs e)
    {
        if (!_viewModel.IsFullscreen) return;
        _lastFullscreenActivityUtc = DateTime.UtcNow;
        SetFullscreenCursorVisible(true);
        RefreshFullscreenUiState(showControls: true);
    }

    private void FullscreenUiTimer_Tick(object? sender, EventArgs e)
    {
        if (!_viewModel.IsFullscreen) return;

        if (GetCursorPos(out var cursorPoint) &&
            (cursorPoint.X != _lastCursorPoint.X || cursorPoint.Y != _lastCursorPoint.Y))
        {
            _lastCursorPoint = cursorPoint;
            _lastFullscreenActivityUtc = DateTime.UtcNow;
            SetFullscreenCursorVisible(true);
            if (_viewModel.FullscreenHideTransport && _viewModel.FullscreenShowControlsOnMouseMove)
                ShowFullscreenControls();
        }

        var idleFor = DateTime.UtcNow - _lastFullscreenActivityUtc;
        if (idleFor < TimeSpan.FromSeconds(_viewModel.FullscreenControlsAutoHideSeconds)) return;

        if (_viewModel.FullscreenHideTransport) HideFullscreenControls();
        if (_viewModel.FullscreenCursorAutoHide) SetFullscreenCursorVisible(false);
    }

    private void RefreshFullscreenUiState(bool showControls)
    {
        if (!_viewModel.IsFullscreen) return;

        if (!_viewModel.FullscreenHideTransport || !_viewModel.FullscreenShowControlsOnMouseMove)
        {
            HideFullscreenControls();
            return;
        }

        if (showControls) ShowFullscreenControls();
    }

    private void ShowFullscreenControls()
    {
        if (!_viewModel.IsFullscreen || !_viewModel.FullscreenHideTransport || _viewModel.IsStreamingServiceActive) return;

        _fullscreenControlsWindow ??= new FullscreenControlsWindow(_viewModel)
        {
            Owner = this
        };

        var width = Math.Min(960, Math.Max(620, ActualWidth - 80));
        _fullscreenControlsWindow.Width = width;
        _fullscreenControlsWindow.Left = Left + Math.Max(20, (ActualWidth - width) / 2);
        _fullscreenControlsWindow.Top = Top + Math.Max(20, ActualHeight - _fullscreenControlsWindow.Height - 24);

        if (!_fullscreenControlsWindow.IsVisible) _fullscreenControlsWindow.Show();
    }

    private void HideFullscreenControls()
    {
        if (_fullscreenControlsWindow?.IsVisible == true)
            _fullscreenControlsWindow.Hide();
    }

    private void SetFullscreenCursorVisible(bool visible)
    {
        if (_fullscreenCursorHidden == !visible) return;
        _fullscreenCursorHidden = !visible;
        var cursor = visible ? Cursors.Arrow : Cursors.None;
        Cursor = cursor;
        VideoHost.Cursor = cursor;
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

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.IsStreamingServiceActive)
        {
            if (_viewModel.IsFullscreen && (e.Key == Key.F11 || (e.Key == Key.Escape && _viewModel.EscapeExitsFullscreen)))
            {
                _viewModel.ToggleFullscreenCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        e.Handled = TransportKeyboardShortcuts.TryHandle(_viewModel, e);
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);
}
