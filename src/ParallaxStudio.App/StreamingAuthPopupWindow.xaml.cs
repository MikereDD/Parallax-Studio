using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ParallaxStudio.Core;

namespace ParallaxStudio.App;

/// <summary>
/// Managed in-app popup window for legitimate authentication flows (e.g. OAuth, passkey, or
/// federated sign-in). Shares the parent service's isolated CoreWebView2Environment so session
/// cookies and window.opener work normally without allowing unmanaged browser popups.
/// </summary>
public partial class StreamingAuthPopupWindow : Window
{
    private readonly bool _allowHttpForLocal;
    private WebView2? _browser;
    private bool _disposed;

    public StreamingAuthPopupWindow(string serviceName, string initialOrigin, bool allowHttpForLocal)
    {
        InitializeComponent();
        _allowHttpForLocal = allowHttpForLocal;
        Title = $"{serviceName} — Sign in";
        TitleText.Text = $"{serviceName} — Sign in";
        OriginText.Text = initialOrigin;
    }

    public async Task AttachAsync(
        CoreWebView2Environment environment,
        CoreWebView2NewWindowRequestedEventArgs args,
        CoreWebView2Deferral deferral)
    {
        try
        {
            var browser = new WebView2();
            _browser = browser;
            BrowserContainer.Children.Add(browser);

            await browser.EnsureCoreWebView2Async(environment);
            if (_disposed)
            {
                args.Handled = true;
                return;
            }

            var core = browser.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDevToolsEnabled = false;

            core.NavigationStarting += OnNavigationStarting;
            core.SourceChanged += OnSourceChanged;
            core.NewWindowRequested += OnNestedNewWindowRequested;
            core.DownloadStarting += OnDownloadStarting;
            core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
            core.PermissionRequested += OnPermissionRequested;
            core.WindowCloseRequested += OnWindowCloseRequested;

            args.NewWindow = core;
            args.Handled = true;
        }
        catch
        {
            args.Handled = true;
            if (!_disposed) Close();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_disposed || !StreamingServiceUrl.IsAllowedBrowserUri(args.Uri, _allowHttpForLocal))
        {
            args.Cancel = true;
            return;
        }

        OriginText.Text = StreamingServiceUrl.DescribeOrigin(args.Uri);
    }

    private void OnSourceChanged(object? sender, CoreWebView2SourceChangedEventArgs e)
    {
        if (_disposed || _browser?.CoreWebView2 is not { } core) return;
        OriginText.Text = StreamingServiceUrl.DescribeOrigin(core.Source);
    }

    private void OnNestedNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (!_disposed && _browser?.CoreWebView2 is { } core &&
            StreamingServiceUrl.IsAllowedBrowserUri(args.Uri, _allowHttpForLocal))
        {
            core.Navigate(args.Uri);
        }
    }

    private static void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs args)
    {
        args.Cancel = true;
        args.Handled = true;
    }

    private static void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs args)
    {
        args.Cancel = true;
    }

    private static void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        args.State = args.PermissionKind == CoreWebView2PermissionKind.Autoplay
            ? CoreWebView2PermissionState.Allow
            : CoreWebView2PermissionState.Deny;
        args.Handled = true;
    }

    private void OnWindowCloseRequested(object? sender, object e)
    {
        if (!_disposed) Close();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_disposed) return;
        _disposed = true;
        if (_browser is null) return;
        try
        {
            if (_browser.CoreWebView2 is { } core)
            {
                core.NavigationStarting -= OnNavigationStarting;
                core.SourceChanged -= OnSourceChanged;
                core.NewWindowRequested -= OnNestedNewWindowRequested;
                core.DownloadStarting -= OnDownloadStarting;
                core.LaunchingExternalUriScheme -= OnLaunchingExternalUriScheme;
                core.PermissionRequested -= OnPermissionRequested;
                core.WindowCloseRequested -= OnWindowCloseRequested;
            }
        }
        catch { }

        try { _browser.Dispose(); } catch { }
        BrowserContainer.Children.Clear();
        _browser = null;
    }
}
