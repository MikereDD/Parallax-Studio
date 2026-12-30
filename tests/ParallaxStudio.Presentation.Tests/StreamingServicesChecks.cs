using System.IO;
using System.Reflection;
using System.Windows;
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

            var playbackProxy = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
            var playback = (PlaybackDouble)(object)playbackProxy;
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

                // Edit preserves profile ID.
                await vm.UpdateStreamingServiceAsync(prime, "Amazon Prime Video", "https://www.primevideo.com/", allowHttpForLocal: false);
                var updatedPrime = vm.StreamingServices[0];
                Check(updatedPrime.Id == prime.Id && updatedPrime.Name == "Amazon Prime Video", "Editing a service must preserve its profile ID");

                // Simulate isolated per-service profile data on disk.
                var primeProfile = store.GetProfileDirectory(updatedPrime.Id);
                var jellyfinProfile = store.GetProfileDirectory(jellyfin.Id);
                Check(!string.Equals(primeProfile, jellyfinProfile, StringComparison.OrdinalIgnoreCase), "Each service must have an isolated profile directory");
                Directory.CreateDirectory(primeProfile);
                Directory.CreateDirectory(jellyfinProfile);
                File.WriteAllText(Path.Combine(primeProfile, "Cookies"), "prime-cookie");
                File.WriteAllText(Path.Combine(jellyfinProfile, "Cookies"), "jellyfin-cookie");
                Check(store.HasProfileData(updatedPrime.Id) && store.HasProfileData(jellyfin.Id), "Profile data presence detected");

                // Opening a service stops native playback and switches surface.
                playback.Publish(Playing(@"C:\fixture\movie.mkv", "Movie"));
                await vm.OpenPathAsync(@"C:\fixture\movie.mkv");
                Check(vm.HasActiveMedia && !vm.IsStreamingServiceActive, "Precondition: native playback active");

                string? activatedDir = null;
                vm.StreamingServiceActivationRequested += (_, e) => activatedDir = e.ProfileDirectory;
                await vm.OpenStreamingServiceAsync(updatedPrime);
                Check(vm.IsStreamingServiceActive && vm.ActiveStreamingService?.Id == updatedPrime.Id, "Streaming service activated");
                Check(activatedDir == primeProfile, "Activation passes isolated profile directory");
                Check(vm.EmptyStateVisibility == Visibility.Collapsed, "Empty state hidden while streaming service is active");
                Check(playback.Stops >= 1, "Opening a streaming service must stop active native playback");

                // HTML fullscreen bridge toggles MainViewModel.IsFullscreen and closing exits fullscreen.
                vm.FullscreenHideTransport = false;
                vm.SetFullscreen(true);
                Check(vm.IsFullscreen, "SetFullscreen(true) enters fullscreen");
                vm.CloseStreamingService();
                Check(!vm.IsStreamingServiceActive && !vm.IsFullscreen, "Closing streaming service exits fullscreen and restores native view");

                // Opening native media while a streaming service is active closes the service cleanly.
                await vm.OpenStreamingServiceAsync(updatedPrime);
                Check(vm.IsStreamingServiceActive, "Streaming service re-activated");
                await vm.OpenPathAsync(@"C:\fixture\movie.mkv");
                Check(!vm.IsStreamingServiceActive, "Opening native media must close any active streaming service");

                // Remove preserves profile data by default (Adjustment #1).
                await vm.RemoveStreamingServiceAsync(updatedPrime);
                Check(vm.StreamingServices.Count == 1, "Service removed from My Services");
                Check(store.HasProfileData(updatedPrime.Id), "Removing a service must preserve its browser profile by default");

                // Explicit delete removes only that service's browser data.
                await vm.RemoveStreamingServiceAsync(jellyfin, deleteBrowserData: true);
                Check(vm.StreamingServices.Count == 0, "Second service removed");
                Check(!store.HasProfileData(jellyfin.Id), "Explicit deleteBrowserData must remove the service profile");
                Check(store.HasProfileData(updatedPrime.Id), "Deleting one service profile must not affect another");

                // Dialog defaults and validation.
                var removeDialog = new RemoveStreamingServiceDialog(updatedPrime, hasProfileData: true);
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
}
