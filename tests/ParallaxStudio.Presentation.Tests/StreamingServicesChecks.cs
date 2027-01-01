using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ParallaxStudio.App;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;
using ParallaxStudio.Core;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure;
using ParallaxStudio.Infrastructure.Persistence;

public class GatedStreamingPlayback : PlaybackDouble
{
    public TaskCompletionSource OpenGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool StopThrows { get; set; }
    public bool NativeStarted { get; private set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name == "OpenDvdAsync")
            return OpenDvdGatedAsync((CancellationToken)args![1]!);
        if (targetMethod.Name == "StopAsync" && StopThrows)
            return Task.FromException(new InvalidOperationException("engine stop failed"));
        return base.Invoke(targetMethod, args);
    }

    private async Task OpenDvdGatedAsync(CancellationToken token)
    {
        await OpenGate.Task.WaitAsync(token);
        NativeStarted = true;
        Publish(new PlaybackSnapshot(PlaybackState.Playing, @"DVD disc • E:\", "Disc", TimeSpan.Zero, TimeSpan.FromHours(1), 68, false));
    }
}

internal static partial class ViewModelChecks
{
    public static void StreamingServiceUrlChecks()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        // HTTPS accepted by default; origin redacts path/query/fragment.
        Check(StreamingServiceUrl.TryCreate("https://www.primevideo.com/region/na?token=SECRET123#frag", false, out var pv, out _), "Prime Video HTTPS must be accepted");
        Check(StreamingServiceUrl.DescribeOrigin(pv) == "https://www.primevideo.com", "Origin must omit path, query, and fragment");

        // HTTP rejected by default, even for localhost.
        Check(!StreamingServiceUrl.TryCreate("http://localhost:8096", false, out _, out _), "HTTP localhost must be rejected without opt-in");
        Check(!StreamingServiceUrl.TryCreate("http://www.primevideo.com", false, out _, out _), "Public HTTP must be rejected");

        // HTTP allowed with opt-in ONLY for local/private hosts.
        foreach (var local in new[]
                 {
                     "http://localhost:8096",
                     "http://127.0.0.1:32400",
                     "http://192.168.1.50:8096",
                     "http://10.0.0.5:8080",
                     "http://172.16.4.2:8096",
                     "http://[::1]:8096",
                     "http://jellyfin:8096",
                     "http://media.local:8096",
                     "http://nas.lan"
                 })
        {
            Check(StreamingServiceUrl.TryCreate(local, true, out _, out var err), $"Local HTTP should be allowed with opt-in ({local}): {err}");
        }

        // Public HTTP still rejected even with local opt-in enabled.
        foreach (var pub in new[] { "http://www.primevideo.com", "http://example.com/watch", "http://8.8.8.8/" })
        {
            Check(!StreamingServiceUrl.TryCreate(pub, true, out _, out _), $"Public HTTP must remain rejected even with local opt-in: {pub}");
        }

        // Credentials, non-HTTP(S) schemes, and control chars rejected.
        foreach (var bad in new[]
                 {
                     "",
                     "   ",
                     "https://user:pass@www.primevideo.com",
                     "file:///C:/Windows/win.ini",
                     "javascript:alert(1)",
                     "ftp://example.com/video",
                     "https://www.primevideo.com/\nheader"
                 })
        {
            Check(!StreamingServiceUrl.TryCreate(bad, true, out _, out _), $"Unsafe URL must be rejected: {bad}");
        }

        // Browser navigation/popup policy.
        Check(StreamingServiceUrl.IsAllowedBrowserUri("https://www.amazon.com/ap/signin?openid=1", false), "HTTPS auth origin must be allowed");
        Check(StreamingServiceUrl.IsAllowedBrowserUri("about:blank", false), "about:blank must be allowed for transient popup handoff");
        Check(!StreamingServiceUrl.IsAllowedBrowserUri("http://localhost:8096/web", false), "Local HTTP navigation blocked when opt-in is false");
        Check(StreamingServiceUrl.IsAllowedBrowserUri("http://localhost:8096/web", true), "Local HTTP navigation allowed when opt-in is true");
        Check(!StreamingServiceUrl.IsAllowedBrowserUri("http://example.com/ad", true), "Public HTTP navigation blocked even when local opt-in is true");
        Check(!StreamingServiceUrl.IsAllowedBrowserUri("file:///C:/secret.txt", true), "file: scheme must be blocked");
        Check(!StreamingServiceUrl.IsAllowedBrowserUri("javascript:void(0)", true), "javascript: scheme must be blocked");
        Check(!StreamingServiceUrl.IsAllowedBrowserUri("ms-edge://settings", true), "custom scheme must be blocked");
        Check(!StreamingServiceUrl.IsAllowedBrowserUri("https://user:pass@www.primevideo.com", false), "credentials in navigation must be blocked");

        // Safe profile IDs.
        Check(StreamingServiceUrl.SanitizeProfileId("prime-video_01") == "prime-video_01", "Valid profile ID should pass");
        foreach (var badId in new[] { "", "..", "../escape", "a/b", @"a\b", "bad id", "a:b" })
        {
            var threw = false;
            try { StreamingServiceUrl.SanitizeProfileId(badId); } catch (ArgumentException) { threw = true; }
            Check(threw, $"Unsafe profile ID must be rejected: '{badId}'");
        }
    }

    public static async Task<int> RunStreamingServiceChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "ParallaxStudio-PX511-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var paths = new AppPaths(tempRoot);
            var logger = new RecordingLogger();
            var store = new JsonStreamingServiceStore(paths, logger);

            // Lazy profile root: not created until a service is actually opened.
            Check(!Directory.Exists(paths.ServiceProfiles), "Service profiles directory must not be created eagerly");

            var playbackProxy = DispatchProxy.Create<IPlaybackService, GatedStreamingPlayback>();
            var playback = (GatedStreamingPlayback)(object)playbackProxy;
            var settings = new SettingsDouble();
            var resume = new ResumeDouble();
            var discs = new DiscDouble();
            var vm = new MainViewModel(playbackProxy, settings, resume, discs, logger, new FilePickerService(), new ProtectionDouble(), store);
            var window = new MainWindow(vm);
            try
            {
                await vm.InitializeViewAsync();
                var host = (StreamingServiceHost)window.FindName("StreamingServiceHost");
                Check(!host.IsBrowserActive && host.Visibility == Visibility.Collapsed, "WebView2 must remain uninitialized until a service is opened");

                // Add Prime Video and a local Jellyfin service.
                var prime = await vm.AddStreamingServiceAsync("Prime Video", "https://www.primevideo.com/?token=TOPSECRET", allowHttpForLocal: false);
                var jellyfin = await vm.AddStreamingServiceAsync("Jellyfin", "http://localhost:8096", allowHttpForLocal: true);
                Check(vm.StreamingServices.Count == 2 && vm.HasStreamingServices, "Services added to library");

                // Verify persistence round-trip and no secret in logs.
                var reloaded = await store.LoadAsync();
                Check(reloaded.Count == 2 && reloaded[0].Id == prime.Id && reloaded[1].AllowHttpForLocal, "Services round-trip cleanly through services.json");
                Check(!logger.Lines.Any(e => e.Contains("TOPSECRET", StringComparison.Ordinal)), "Logs must never contain query tokens");

                // R6: Unreadable/locked services.json must fail closed and never be overwritten.
                {
                    var vmLocked = new MainViewModel(playbackProxy, settings, resume, discs, logger, new FilePickerService(), new ProtectionDouble(), store);
                    using (new FileStream(paths.ServicesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        await vmLocked.LoadStreamingServicesAsync();
                        Check(vmLocked.StreamingServices.Count == 0, "Locked services.json loads empty list safely");
                        var blockedWrite = false;
                        try { await vmLocked.AddStreamingServiceAsync("Other", "https://other.example/"); }
                        catch (IOException) { blockedWrite = true; }
                        Check(blockedWrite, "R6: Add must fail closed while services.json is unreadable");
                    }

                    // Once unlocked, existing 2 entries remain intact.
                    Check((await store.LoadAsync()).Count == 2, "R6: Existing services.json entries must survive locked read failure");
                    await vmLocked.ShutdownAsync();
                }

                // Edit preserves profile ID and R5 re-activates an open service with the updated settings.
                var primeProfile = store.GetProfileDirectory(prime.Id);
                var jellyfinProfile = store.GetProfileDirectory(jellyfin.Id);
                Check(!string.Equals(primeProfile, jellyfinProfile, StringComparison.OrdinalIgnoreCase), "Each service must have an isolated profile directory");
                Directory.CreateDirectory(primeProfile);
                Directory.CreateDirectory(jellyfinProfile);
                File.WriteAllText(Path.Combine(primeProfile, "Cookies"), "prime-cookie");
                File.WriteAllText(Path.Combine(jellyfinProfile, "Cookies"), "jellyfin-cookie");
                Check(store.HasProfileData(prime.Id) && store.HasProfileData(jellyfin.Id), "Profile data presence detected");

                // Opening a service stops native playback and switches surface.
                playback.Publish(Playing(@"C:\fixture\movie.mkv", "Movie"));
                await vm.OpenPathAsync(@"C:\fixture\movie.mkv");
                Check(vm.HasActiveMedia && !vm.IsStreamingServiceActive, "Precondition: native playback active");

                StreamingServiceEntry? lastActivated = null;
                string? activatedDir = null;
                vm.StreamingServiceActivationRequested += (_, e) => { lastActivated = e.Service; activatedDir = e.ProfileDirectory; };
                await vm.OpenStreamingServiceAsync(prime);
                Check(vm.IsStreamingServiceActive && vm.ActiveStreamingService?.Id == prime.Id, "Streaming service activated");
                vm.SetFullscreen(true);
                Check(vm.IsFullscreen && !vm.IsOverlayPresentation && !vm.IsSidePanelVisible, "No Parallax control may cover a provider page, in fullscreen either");
                vm.SetFullscreen(false);
                Check(activatedDir == primeProfile, "Activation passes isolated profile directory");
                Check(vm.EmptyStateVisibility == Visibility.Collapsed, "Empty state hidden while streaming service is active");
                Check(playback.Stops >= 1, "Opening a streaming service must stop active native playback");

                // R5: Editing active service updates active browser immediately.
                await vm.UpdateStreamingServiceAsync(prime, "Amazon Prime Video", "https://www.primevideo.com/", allowHttpForLocal: false);
                var updatedPrime = vm.StreamingServices[0];
                Check(updatedPrime.Id == prime.Id && updatedPrime.Name == "Amazon Prime Video", "Editing a service must preserve its profile ID");
                Check(lastActivated?.Url == "https://www.primevideo.com/" && lastActivated.Name == "Amazon Prime Video", "R5: Editing open service must re-activate with updated URL/policy");

                // R9: Late native Stopped snapshot must not overwrite active service title.
                playback.Publish(new PlaybackSnapshot(PlaybackState.Stopped, null, "Nothing playing", TimeSpan.Zero, TimeSpan.Zero, 68, false));
                Check(vm.NowPlayingTitle == "Amazon Prime Video", $"R9: Late Stopped snapshot overwrote title to '{vm.NowPlayingTitle}'");

                // HTML fullscreen helper toggles IsFullscreen and closing exits fullscreen.
                vm.FullscreenHideTransport = false;
                vm.SetFullscreen(true);
                Check(vm.IsFullscreen, "SetFullscreen(true) enters fullscreen");
                vm.CloseStreamingService();
                Check(!vm.IsStreamingServiceActive && !vm.IsFullscreen, "Closing streaming service exits fullscreen and restores native view");

                // R3: Pending asynchronous optical-disc open must be cancelled when opening a streaming service.
                {
                    var disc = new DiscSource(@"E:\", "TEST_DVD", DiscKind.Dvd, true);
                    vm.PlayDiscCommand.Execute(disc);
                    await Task.Delay(50);
                    await vm.OpenStreamingServiceAsync(updatedPrime);
                    playback.OpenGate.TrySetResult();
                    await Task.Delay(100);
                    Check(!playback.NativeStarted && vm.IsStreamingServiceActive, "R3: Pending async DVD open must be cancelled before streaming service opens");
                    vm.CloseStreamingService();
                }

                // R3: If native StopAsync fails, streaming service must not open on top of live native audio.
                {
                    playback.Publish(Playing(@"C:\fixture\movie.mkv", "Movie"));
                    await vm.OpenPathAsync(@"C:\fixture\movie.mkv");
                    playback.StopThrows = true;
                    await vm.OpenStreamingServiceAsync(updatedPrime);
                    playback.StopThrows = false;
                    Check(!vm.IsStreamingServiceActive && vm.StatusText.Contains("Could not stop", StringComparison.Ordinal), "R3: Failed native stop must abort opening streaming service");
                    vm.StopCommand.Execute(null);
                    await Task.Delay(50);
                }

                // Opening native media while a streaming service is active closes the service cleanly.
                await vm.OpenStreamingServiceAsync(updatedPrime);
                Check(vm.IsStreamingServiceActive, "Streaming service re-activated");
                await vm.OpenPathAsync(@"C:\fixture\movie.mkv");
                Check(!vm.IsStreamingServiceActive, "Opening native media must close any active streaming service");

                // R2: Remove preserves profile data by default and surfaces it in PreservedProfiles.
                await vm.RemoveStreamingServiceAsync(updatedPrime);
                Check(vm.StreamingServices.Count == 1, "Service removed from My Services");
                Check(store.HasProfileData(updatedPrime.Id), "Removing a service must preserve its browser profile by default");
                Check(vm.HasPreservedProfiles && vm.PreservedProfiles.Any(p => p.Id == updatedPrime.Id && p.CanRestore), "R2: Preserved profile must be discoverable and restorable");

                // R2: Re-adding same name/URL creates a distinct profile ID (no accidental cross-service reuse).
                var fresh = await vm.AddStreamingServiceAsync("Amazon Prime Video", "https://www.primevideo.com/");
                Check(fresh.Id != updatedPrime.Id, "R2: Adding a new service must not silently reuse a preserved profile");
                await vm.RemoveStreamingServiceAsync(fresh);

                // R2: Explicit restore recovers the original service and profile ID.
                var preservedPrime = vm.PreservedProfiles.Single(p => p.Id == updatedPrime.Id);
                var restored = await vm.RestorePreservedProfileAsync(preservedPrime);
                Check(restored.Id == updatedPrime.Id && !vm.PreservedProfiles.Any(p => p.Id == updatedPrime.Id), "R2: Explicit restore must recover original service and profile");

                // R2: Failed explicit deletion keeps the entry in My Services and allows retry.
                var lockedCookie = Path.Combine(jellyfinProfile, "Cookies");
                using (new FileStream(lockedCookie, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var deleteFailed = false;
                    try { await vm.RemoveStreamingServiceAsync(jellyfin, deleteBrowserData: true); }
                    catch (IOException) { deleteFailed = true; }
                    Check(deleteFailed && vm.StreamingServices.Contains(jellyfin), "R2: Failed delete must keep service listed so user can retry");
                }

                // Retry after unlock succeeds and leaves restored prime profile untouched.
                await vm.RemoveStreamingServiceAsync(jellyfin, deleteBrowserData: true);
                Check(!vm.StreamingServices.Contains(jellyfin) && !store.HasProfileData(jellyfin.Id), "R2: Retry after unlock deletes profile and removes entry");
                Check(store.HasProfileData(updatedPrime.Id), "Deleting one service profile must not affect another");

                // R2: Unlinked profile folder on disk is listed as non-restorable and permanently deletable.
                var unlinkedDir = store.GetProfileDirectory("orphan99");
                Directory.CreateDirectory(unlinkedDir);
                File.WriteAllText(Path.Combine(unlinkedDir, "Cookies"), "orphan");
                await vm.RefreshPreservedProfilesAsync();
                var orphan = vm.PreservedProfiles.SingleOrDefault(p => p.Id == "orphan99");
                Check(orphan is { CanRestore: false }, "R2: Unlinked profile folder must be listed without restore");
                await vm.DeletePreservedProfileAsync(orphan!);
                Check(!store.HasProfileData("orphan99") && !vm.PreservedProfiles.Any(p => p.Id == "orphan99"), "R2: Unlinked profile folder must be permanently deletable");

                // Dialog defaults and validation.
                var removeDialog = new RemoveStreamingServiceDialog(restored, hasProfileData: true);
                Check(!removeDialog.DeleteBrowserData, "Remove dialog must default to preserving browser data");

                var addDialog = new StreamingServiceDialog();
                addDialog.NameBox.Text = "Prime Video";
                addDialog.UrlBox.Text = "http://www.primevideo.com";
                addDialog.AllowHttpCheckBox.IsChecked = true;
                Check(!addDialog.TryAccept(), "Dialog must reject public HTTP even when local HTTP is checked");
                addDialog.UrlBox.Text = "https://www.primevideo.com";
                addDialog.AllowHttpCheckBox.IsChecked = false;
                Check(addDialog.TryAccept() && addDialog.Result is { Name: "Prime Video", AllowHttpForLocal: false }, "Dialog must accept valid HTTPS service");
            }
            finally
            {
                window.Content = null;
                await vm.ShutdownAsync();
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        return passed;
    }

    /// <summary>
    /// R4: Real WebView2 Runtime security and lifecycle regression checks against a controlled
    /// loopback server and synthetic temp profile (never touches LocalAppData\ParallaxStudio).
    /// Covers permissions (M1), navigation policy & blocked status (M2/R8), unsolicited & bounded
    /// neutrally titled popups (R1/M3), external URI scheme blocking (M4), HTML5 fullscreen bridge
    /// (M8), and browser disposal on close (M9).
    /// </summary>
    public static async Task<int> RunWebView2SecurityChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        if (string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString()))
            throw new InvalidOperationException("WebView2 Runtime is required for real browser security checks.");

        static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 15000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                try { if (predicate()) return true; } catch { }
                await Task.Delay(30);
            }
            return false;
        }

        static WebView2? GetBrowser(StreamingServiceHost host) =>
            (WebView2?)typeof(StreamingServiceHost).GetField("_browser", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(host);

        static async Task<string> EvalAsync(WebView2 browser, string expression, bool userGesture = true)
        {
            var payload = JsonSerializer.Serialize(new { expression, userGesture, awaitPromise = true, returnByValue = true });
            var raw = await browser.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", payload);
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.GetProperty("result").TryGetProperty("value", out var v) ? v.ToString() : raw;
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "ParallaxStudio-PX511-WV2-" + Guid.NewGuid().ToString("N")[..8]);
        using var listener = new HttpListener();
        var port = 18611 + (Environment.ProcessId % 800);
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var baseUrl = $"http://localhost:{port}";

        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); } catch { return; }
                var path = ctx.Request.Url!.AbsolutePath;
                if (path == "/redir-public")
                {
                    ctx.Response.StatusCode = 302;
                    ctx.Response.RedirectLocation = "http://public.example.com/blocked";
                    ctx.Response.Close();
                    continue;
                }

                var html = path == "/unsolicited-popups"
                    ? "<!doctype html><html><head><title>Popups</title></head><body><script>for(let i=0;i<5;i++)window.open('/pop'+i,'u'+i,'width=300,height=300');</script>popups</body></html>"
                    : "<!doctype html><html><head><title>PX511</title></head><body><div id='box'>ok</div></body></html>";
                var bytes = Encoding.UTF8.GetBytes(html);
                ctx.Response.ContentType = "text/html";
                try
                {
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                }
                catch { }
            }
        });

        try
        {
            var paths = new AppPaths(tempRoot);
            var logger = new RecordingLogger();
            var store = new JsonStreamingServiceStore(paths, logger);
            var playbackProxy = DispatchProxy.Create<IPlaybackService, GatedStreamingPlayback>();
            var vm = new MainViewModel(playbackProxy, new SettingsDouble(), new ResumeDouble(), new DiscDouble(), logger, new FilePickerService(), new ProtectionDouble(), store);
            var window = new MainWindow(vm)
            {
                Width = 720,
                Height = 520,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 40,
                Top = 40,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                window.Show();
                await vm.InitializeViewAsync();
                vm.FullscreenHideTransport = false;

                var svc = await vm.AddStreamingServiceAsync("Local Test", $"{baseUrl}/home", allowHttpForLocal: true);
                var host = (StreamingServiceHost)window.FindName("StreamingServiceHost");
                var statusEl = (TextBlock)host.FindName("StatusDetailText");

                await vm.OpenStreamingServiceAsync(svc);
                Check(await WaitUntilAsync(() => host.IsBrowserActive && statusEl.Text == "Ready.", 20000), "Real WebView2 host must initialize and reach Ready.");

                var browser = GetBrowser(host)!;
                var core = browser.CoreWebView2;

                // R1: Unsolicited page-load popups (no user gesture on fresh document) must be blocked.
                core.Navigate($"{baseUrl}/unsolicited-popups");
                Check(await WaitUntilAsync(() => statusEl.Text == "Blocked an unsolicited popup.", 8000), $"R1: Expected unsolicited popup block status, got '{statusEl.Text}'");
                await Task.Delay(300);
                var unsolicitedPopups = Application.Current.Windows.OfType<StreamingAuthPopupWindow>().ToArray();
                Check(unsolicitedPopups.Length == 0, $"R1: Unsolicited page-load popups must not open (count={unsolicitedPopups.Length})");

                // M1: Privacy-sensitive permissions must be denied.
                var notifPerm = await EvalAsync(browser, "Notification.requestPermission()", userGesture: true);
                Check(notifPerm == "denied", $"M1: Notification permission must be denied, got '{notifPerm}'");

                // M4: External URI schemes (including from subframes where NavigationStarting does not run)
                // must be cancelled by StreamingServiceHost.
                bool? externalWasAlreadyCancelled = null;
                void ObserveExternal(object? _, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
                {
                    externalWasAlreadyCancelled = e.Cancel;
                    e.Cancel = true; // Safety net so OS handler never launches even under mutation.
                }
                core.LaunchingExternalUriScheme += ObserveExternal;
                try
                {
                    await EvalAsync(browser, "const f = document.createElement('iframe'); f.src = 'mailto:test@example.com'; document.body.appendChild(f); 'sent'", userGesture: true);
                    Check(await WaitUntilAsync(() => externalWasAlreadyCancelled.HasValue, 5000), "M4: External scheme event must fire");
                    Check(externalWasAlreadyCancelled == true, "M4: StreamingServiceHost must cancel external URI schemes");
                }
                finally
                {
                    core.LaunchingExternalUriScheme -= ObserveExternal;
                }

                // M2 & R8: Public HTTP redirect must be blocked and status message preserved.
                core.Navigate($"{baseUrl}/redir-public");
                Check(await WaitUntilAsync(() => statusEl.Text == "Blocked an unsupported navigation address.", 8000), $"M2/R8: Expected blocked status, got '{statusEl.Text}'");
                await Task.Delay(400);
                Check(statusEl.Text == "Blocked an unsupported navigation address.", $"R8: Blocked status must not be overwritten, got '{statusEl.Text}'");
                Check(!core.Source.Contains("public.example.com", StringComparison.OrdinalIgnoreCase), $"M2: Browser must not navigate to public HTTP ({core.Source})");

                // R1 & M3: User-initiated popups are bounded and neutrally titled.
                await EvalAsync(browser, $"window.open('{baseUrl}/pop1', 'p1', 'width=300,height=300'); 'done'", userGesture: true);
                Check(await WaitUntilAsync(() => Application.Current.Windows.OfType<StreamingAuthPopupWindow>().Count() == 1, 8000), "M3/R1: User-initiated popup 1 must open in managed StreamingAuthPopupWindow");
                var pop1 = Application.Current.Windows.OfType<StreamingAuthPopupWindow>().Single();
                Check(pop1.Title.Contains("Popup", StringComparison.Ordinal) && !pop1.Title.Contains("Sign in", StringComparison.OrdinalIgnoreCase), $"R1: Popup title must be neutral, got '{pop1.Title}'");

                await EvalAsync(browser, $"window.open('{baseUrl}/pop2', 'p2', 'width=300,height=300'); 'done'", userGesture: true);
                Check(await WaitUntilAsync(() => Application.Current.Windows.OfType<StreamingAuthPopupWindow>().Count() == 2, 8000), "R1: Second user-initiated popup within bound must open");

                await EvalAsync(browser, $"window.open('{baseUrl}/pop3', 'p3', 'width=300,height=300'); 'done'", userGesture: true);
                await Task.Delay(500);
                Check(Application.Current.Windows.OfType<StreamingAuthPopupWindow>().Count() == 2 && statusEl.Text == "Blocked additional popup (limit reached).", $"R1: Popup beyond MaxOpenPopups must be blocked (status='{statusEl.Text}')");

                foreach (var p in Application.Current.Windows.OfType<StreamingAuthPopupWindow>().ToArray()) p.Close();
                await Task.Delay(200);

                // M8: Real HTML5 fullscreen bridge toggles MainViewModel.IsFullscreen.
                window.Activate();
                browser.Focus();
                await Task.Delay(250);
                var fsResult = await EvalAsync(browser, "document.documentElement.requestFullscreen().then(() => 'fs', e => e.name)", userGesture: true);
                Check(fsResult == "fs" && await WaitUntilAsync(() => vm.IsFullscreen, 8000), $"M8: HTML5 requestFullscreen must enter Parallax fullscreen (result='{fsResult}', isFullscreen={vm.IsFullscreen})");
                await EvalAsync(browser, "document.exitFullscreen().then(() => 'exit', e => e.name)", userGesture: true);
                Check(await WaitUntilAsync(() => !vm.IsFullscreen, 8000), "M8: HTML5 exitFullscreen must exit Parallax fullscreen");

                // PX-512 Gate 3: the Mini Player shows the same browser, page and session.
                var navigations = 0;
                browser.CoreWebView2.NavigationStarting += (_, _) => navigations++;
                await EvalAsync(browser, "window.kept = 'yes'; document.body.dataset.state = 'edited'; 1");
                Task<string> PageAsync() => EvalAsync(browser, "window.kept + ' ' + document.body.dataset.state");
                var (windowWidth, windowLeft) = (window.Width, window.Left);
                Check(vm.ToggleMiniPlayer() && vm.IsMiniPlayer, "A service can use the Mini Player");
                await Task.Delay(400);
                var bar = (MiniPlayerBar)host.FindName("MiniBar");
                Check(window is { Width: 480, Topmost: true } && bar.IsVisible && !((UIElement)host.FindName("ServiceBar")).IsVisible, $"Small, on top, with its own bar: {window.Width}x{window.Height}");
                Check(!window.Overlays.IsActive && browser.TransformToAncestor(window).Transform(new Point()).Y >= MiniPlayerBar.BarHeight, "Nothing of Parallax lies on the page");
                Check(Math.Abs(browser.ActualWidth / browser.ActualHeight - 16d / 9) < 0.02 && browser.ActualWidth < window.Width, $"The page area is 16:9 and leaves the window's edge free: {browser.ActualWidth}x{browser.ActualHeight}");
                Check(((TextBlock)bar.FindName("TitleText")).Text.Contains("localhost", StringComparison.Ordinal), "The real site stays named");
                Check(GetBrowser(host) == browser && await PageAsync() == "yes edited" && navigations == 0, $"The page must not reload (same browser: {GetBrowser(host) == browser}, page: {await PageAsync()}, navigations: {navigations})");

                browser.Focus();
                await Task.Delay(200);
                fsResult = await EvalAsync(browser, "document.documentElement.requestFullscreen().then(() => 'fs', e => e.name)", userGesture: true);
                await Task.Delay(400);
                Check(fsResult == "fs" && vm is { IsMiniPlayer: true, IsFullscreen: false } && window.Width == 480 && bar.IsVisible, $"The page's own fullscreen fills the small window ({fsResult}, {window.Width})");
                vm.ToggleMiniPlayer();
                await Task.Delay(300);
                Check(!vm.IsMiniPlayer && !vm.IsFullscreen && window.Width == windowWidth && window.Left == windowLeft && await EvalAsync(browser, "String(document.fullscreenElement !== null)") == "true", "Returning leaves the page as it is");
                await EvalAsync(browser, "document.exitFullscreen().then(() => 'exit', e => e.name)", userGesture: true);
                await Task.Delay(300);
                vm.ToggleMiniPlayer();
                await Task.Delay(300);
                ((Button)bar.FindName("MuteButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(browser.CoreWebView2.IsMuted, "Its bar mutes the service");
                typeof(StreamingServiceHost).GetMethod("ShowBrowserFailure", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(host, ["Test", "Test"]);
                Check(!vm.IsMiniPlayer, "A browser problem returns to the full window, where it can be read");
                ((UIElement)host.FindName("BrowserFailurePanel")).Visibility = Visibility.Collapsed;
                Check(browser.CoreWebView2.IsMuted && await PageAsync() == "yes edited" && navigations == 0, "Still the same page and session");
                vm.ToggleMiniPlayer();
                await Task.Delay(200);
                vm.CloseMiniPlayerCommand.Execute(null);
                await Task.Delay(200);
                Check(!vm.IsMiniPlayer && !vm.IsStreamingServiceActive && window.Width == windowWidth, "Close ends the service and returns to the normal window");

                // M9: Closing streaming service disposes the active WebView2 browser.
                Check(!host.IsBrowserActive, "M9: Closing streaming service must dispose WebView2 browser");
            }
            finally
            {
                foreach (var p in Application.Current.Windows.OfType<StreamingAuthPopupWindow>().ToArray())
                {
                    try { p.Close(); } catch { }
                }
                window.Close();
                await vm.ShutdownAsync();
            }
        }
        finally
        {
            try { listener.Stop(); } catch { }
            await Task.Delay(400);
            if (Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        return passed;
    }
}
