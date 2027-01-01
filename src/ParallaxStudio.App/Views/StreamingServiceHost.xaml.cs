using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ParallaxStudio.App.Presentation;
using ParallaxStudio.Core;
using ParallaxStudio.Core.Models;

namespace ParallaxStudio.App.Views;

/// <summary>
/// Reusable, lazily initialized embedded WebView2 host for user-configured streaming services.
/// Each service runs in its own isolated CoreWebView2Environment user-data folder.
/// Never logs full URLs, query strings, cookies, or authentication data.
/// </summary>
public partial class StreamingServiceHost : UserControl
{
    private const string RuntimeDownloadUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";
    internal const int MaxOpenPopups = 2;

    private StreamingServiceEntry? _activeService;
    private string? _activeProfileDirectory;
    private WebView2? _browser;
    private CoreWebView2Environment? _environment;
    private readonly List<StreamingAuthPopupWindow> _popups = [];
    private int _sessionGeneration;
    private bool _lastNavigationBlocked;
    private bool _popupBlockedOnCurrentPage;
    private bool _disposed;

    public StreamingServiceHost()
    {
        InitializeComponent();
    }

    public event EventHandler<bool>? HtmlFullscreenChanged;
    public event EventHandler? FullscreenToggleRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<string>? StatusReported;

    public bool IsBrowserActive => _browser?.CoreWebView2 is not null;

    /// <summary>The browser could not start or stopped. Its message needs the full window.</summary>
    public event EventHandler? FailureShown;

    /// <summary>Fullscreen shows only the page. The Mini Player has a smaller bar, beside the page and never on it.</summary>
    public void SetShape(WindowShape shape)
    {
        ServiceBar.Visibility = shape == WindowShape.Normal ? Visibility.Visible : Visibility.Collapsed;
        MiniBarFrame.Visibility = shape == WindowShape.Mini ? Visibility.Visible : Visibility.Collapsed;
        RefreshAudioState();
    }

    private void MiniBar_MuteRequested(object? sender, EventArgs e) => Mute_Click(this, new RoutedEventArgs());

    public async Task OpenServiceAsync(StreamingServiceEntry service, string profileDirectory)
    {
        if (_disposed) return;

        var generation = ++_sessionGeneration;
        DisposeActiveBrowser();

        _activeService = service;
        _activeProfileDirectory = profileDirectory;

        ServiceNameText.Text = service.Name;
        OriginText.Text = service.DisplayOrigin;
        StatusDetailText.Text = "Opening service...";
        AudioStateText.Text = "AUDIO: IDLE";
        BackButton.IsEnabled = false;
        ForwardButton.IsEnabled = false;
        MuteButton.IsEnabled = false;
        MissingWebView2Panel.Visibility = Visibility.Collapsed;
        BrowserFailurePanel.Visibility = Visibility.Collapsed;

        try
        {
            var runtimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (string.IsNullOrWhiteSpace(runtimeVersion))
            {
                ShowMissingRuntime();
                return;
            }

            Directory.CreateDirectory(profileDirectory);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profileDirectory);
            if (_disposed || generation != _sessionGeneration) return;

            var browser = new WebView2();
            _environment = environment;
            _browser = browser;
            BrowserHostGrid.Children.Add(browser);

            await browser.EnsureCoreWebView2Async(environment);
            if (_disposed || generation != _sessionGeneration)
            {
                DisposeActiveBrowser();
                return;
            }

            var core = browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDevToolsEnabled = false;

            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += OnNavigationCompleted;
            core.SourceChanged += OnSourceChanged;
            core.HistoryChanged += OnHistoryChanged;
            core.NewWindowRequested += OnNewWindowRequested;
            core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
            core.PermissionRequested += OnPermissionRequested;
            core.DownloadStarting += OnDownloadStarting;
            core.ProcessFailed += OnProcessFailed;
            core.IsDocumentPlayingAudioChanged += OnAudioStateChanged;
            core.IsMutedChanged += OnAudioStateChanged;
            core.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;

            RefreshAudioState();
            RefreshNavigationButtons();

            core.Navigate(service.Url);
            StatusDetailText.Text = "Sign in on the service website if prompted.";
            StatusReported?.Invoke(this, $"Opened streaming service: {service.Name} ({service.DisplayOrigin}).");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (generation == _sessionGeneration) ShowMissingRuntime();
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _sessionGeneration) return;
            DisposeActiveBrowser();
            ShowBrowserFailure("Could not start the embedded browser", ex.Message);
        }
    }

    public async Task ExitHtmlFullscreenAsync()
    {
        if (_disposed || _browser?.CoreWebView2 is not { } core) return;
        try
        {
            if (core.ContainsFullScreenElement)
            {
                await core.ExecuteScriptAsync("if (document.fullscreenElement) { document.exitFullscreen(); }");
            }
        }
        catch { }
    }

    public void CloseService()
    {
        _sessionGeneration++;
        DisposeActiveBrowser();
        _activeService = null;
        _activeProfileDirectory = null;
        MissingWebView2Panel.Visibility = Visibility.Collapsed;
        BrowserFailurePanel.Visibility = Visibility.Collapsed;
    }

    public void DisposeHost()
    {
        if (_disposed) return;
        _disposed = true;
        CloseService();
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        var allowHttp = _activeService?.AllowHttpForLocal == true;
        if (_disposed || !StreamingServiceUrl.IsAllowedBrowserUri(args.Uri, allowHttp))
        {
            args.Cancel = true;
            _lastNavigationBlocked = true;
            StatusDetailText.Text = "Blocked an unsupported navigation address.";
            return;
        }

        _lastNavigationBlocked = false;
        _popupBlockedOnCurrentPage = false;
        OriginText.Text = StreamingServiceUrl.DescribeOrigin(args.Uri);
        StatusDetailText.Text = "Loading...";
        RefreshMiniBar();
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_disposed) return;
        RefreshNavigationButtons();
        if (!args.IsSuccess && _lastNavigationBlocked)
        {
            StatusDetailText.Text = "Blocked an unsupported navigation address.";
            return;
        }

        _lastNavigationBlocked = false;
        if (args.IsSuccess && _popupBlockedOnCurrentPage)
        {
            StatusDetailText.Text = "Blocked an unsolicited popup.";
            return;
        }

        StatusDetailText.Text = args.IsSuccess
            ? "Ready."
            : "Page did not finish loading. Use Reload to try again.";
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (_disposed || _browser?.CoreWebView2 is not { } core) return;
        OriginText.Text = StreamingServiceUrl.DescribeOrigin(core.Source);
        RefreshMiniBar();
        RefreshNavigationButtons();
    }

    private void OnHistoryChanged(object? sender, object e) => RefreshNavigationButtons();

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        var allowHttp = _activeService?.AllowHttpForLocal == true;
        if (_disposed || _environment is null || _activeService is null ||
            !StreamingServiceUrl.IsAllowedBrowserUri(args.Uri, allowHttp))
        {
            args.Handled = true;
            return;
        }

        if (!args.IsUserInitiated)
        {
            args.Handled = true;
            _popupBlockedOnCurrentPage = true;
            StatusDetailText.Text = "Blocked an unsolicited popup.";
            return;
        }

        if (_popups.Count >= MaxOpenPopups)
        {
            args.Handled = true;
            StatusDetailText.Text = "Blocked additional popup (limit reached).";
            return;
        }

        // Accommodate user-initiated authentication popups inside the same isolated service profile.
        var deferral = args.GetDeferral();
        var origin = StreamingServiceUrl.DescribeOrigin(args.Uri);
        var popup = new StreamingAuthPopupWindow(_activeService.Name, origin, allowHttp);
        var owner = Window.GetWindow(this);
        if (owner is { IsVisible: true })
        {
            popup.Owner = owner;
            popup.Topmost = owner.Topmost;
        }

        _popups.Add(popup);
        popup.Closed += (_, _) => _popups.Remove(popup);
        popup.Show();

        await popup.AttachAsync(_environment, args, deferral);
    }

    private static void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args)
    {
        args.Cancel = true;
    }

    private static void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        // Allow media autoplay; deny camera, microphone, location, notifications, clipboard, etc.
        args.State = args.PermissionKind == CoreWebView2PermissionKind.Autoplay
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;
        args.Handled = true;
    }

    private static void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args)
    {
        if (_disposed) return;

        switch (args.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                DisposeActiveBrowser();
                ShowBrowserFailure("The embedded browser stopped", "Reload the service to reconnect with its existing profile, or close it.");
                break;

            case CoreWebView2ProcessFailedKind.RenderProcessExited:
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                StatusDetailText.Text = "Playback page stopped responding. Choose Reload to recover.";
                break;
        }
    }

    private void OnAudioStateChanged(object? sender, object e) => RefreshAudioState();

    private void OnContainsFullScreenElementChanged(object? sender, object e)
    {
        if (_disposed || _browser?.CoreWebView2 is not { } core) return;
        HtmlFullscreenChanged?.Invoke(this, core.ContainsFullScreenElement);
    }

    // The real site stays named, as in the full bar.
    private void RefreshMiniBar() => MiniBar.ShowService(
        string.Join(" · ", new[] { ServiceNameText.Text, OriginText.Text }.Where(text => !string.IsNullOrEmpty(text))),
        _browser?.CoreWebView2?.IsMuted == true, MuteButton.IsEnabled);

    private void RefreshAudioState()
    {
        if (_disposed || _browser?.CoreWebView2 is not { } core)
        {
            AudioStateText.Text = "AUDIO: IDLE";
            MuteButton.IsEnabled = false;
            RefreshMiniBar();
            return;
        }

        MuteButton.IsEnabled = true;
        var playing = core.IsDocumentPlayingAudio;
        var muted = core.IsMuted;
        MuteButton.Content = muted ? "\uE74F" : "\uE767";
        AudioStateText.Text = !playing
            ? (muted ? "AUDIO: MUTED" : "AUDIO: IDLE")
            : (muted ? "AUDIO: MUTED" : "AUDIO: ACTIVE");
        RefreshMiniBar();
    }

    private void RefreshNavigationButtons()
    {
        if (_disposed || _browser?.CoreWebView2 is not { } core)
        {
            BackButton.IsEnabled = false;
            ForwardButton.IsEnabled = false;
            return;
        }

        BackButton.IsEnabled = core.CanGoBack;
        ForwardButton.IsEnabled = core.CanGoForward;
    }

    private void ShowMissingRuntime()
    {
        BrowserFailurePanel.Visibility = Visibility.Collapsed;
        MissingWebView2Panel.Visibility = Visibility.Visible;
        StatusDetailText.Text = "WebView2 Runtime is not installed.";
        AudioStateText.Text = "AUDIO: UNAVAILABLE";
        FailureShown?.Invoke(this, EventArgs.Empty);
    }

    private void ShowBrowserFailure(string title, string detail)
    {
        MissingWebView2Panel.Visibility = Visibility.Collapsed;
        FailureTitleText.Text = title;
        FailureDetailText.Text = detail;
        BrowserFailurePanel.Visibility = Visibility.Visible;
        StatusDetailText.Text = title;
        AudioStateText.Text = "AUDIO: UNAVAILABLE";
        FailureShown?.Invoke(this, EventArgs.Empty);
    }

    private void DisposeActiveBrowser()
    {
        foreach (var popup in _popups.ToArray())
        {
            try { popup.Close(); } catch { }
        }
        _popups.Clear();

        if (_browser is not null)
        {
            try
            {
                if (_browser.CoreWebView2 is { } core)
                {
                    core.NavigationStarting -= OnNavigationStarting;
                    core.NavigationCompleted -= OnNavigationCompleted;
                    core.SourceChanged -= OnSourceChanged;
                    core.HistoryChanged -= OnHistoryChanged;
                    core.NewWindowRequested -= OnNewWindowRequested;
                    core.LaunchingExternalUriScheme -= OnLaunchingExternalUriScheme;
                    core.PermissionRequested -= OnPermissionRequested;
                    core.DownloadStarting -= OnDownloadStarting;
                    core.ProcessFailed -= OnProcessFailed;
                    core.IsDocumentPlayingAudioChanged -= OnAudioStateChanged;
                    core.IsMutedChanged -= OnAudioStateChanged;
                    core.ContainsFullScreenElementChanged -= OnContainsFullScreenElementChanged;
                }
            }
            catch { }

            try { _browser.Dispose(); } catch { }
            _browser = null;
        }

        BrowserHostGrid.Children.Clear();
        _environment = null;
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_browser?.CoreWebView2 is { CanGoBack: true } core) core.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (_browser?.CoreWebView2 is { CanGoForward: true } core) core.GoForward();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_browser?.CoreWebView2 is { } core)
        {
            core.Reload();
            return;
        }

        if (_activeService is not null && _activeProfileDirectory is not null)
        {
            await OpenServiceAsync(_activeService, _activeProfileDirectory);
        }
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        if (_activeService is not null && _browser?.CoreWebView2 is { } core)
        {
            core.Navigate(_activeService.Url);
        }
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (_browser?.CoreWebView2 is not { } core) return;
        core.IsMuted = !core.IsMuted;
        RefreshAudioState();
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) =>
        FullscreenToggleRequested?.Invoke(this, EventArgs.Empty);

    private void Close_Click(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_activeService is not null && _activeProfileDirectory is not null)
        {
            await OpenServiceAsync(_activeService, _activeProfileDirectory);
        }
    }

    private void OpenRuntimeDownload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(RuntimeDownloadUrl) { UseShellExecute = true });
        }
        catch
        {
            StudioMessageDialog.Inform(
                Window.GetWindow(this),
                "WebView2 Runtime",
                $"Open Microsoft's official WebView2 download page:{Environment.NewLine}{RuntimeDownloadUrl}");
        }
    }
}
