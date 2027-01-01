using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.App.Views;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure;
using ParallaxStudio.Infrastructure.Persistence;

// The way out of a missing playback engine, and the TMDB data in the view model and Settings (PX-514).
internal static partial class ViewModelChecks
{
    public static async Task<int> RunEngineNoticeChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }

        const string good = @"D:\Engines\libmpv-2.dll", bad = @"D:\Engines\other.dll", refusal = "other.dll is a different version.", missing = "No playback engine is selected. Choose libmpv-2.dll in Settings.";
        var root = Path.Combine(Path.GetTempPath(), "ParallaxStudio-PX514-Tests-" + Guid.NewGuid().ToString("N")[..8]);
        var film = Path.Combine(root, "film.mkv");
        var paths = new AppPaths(root);
        paths.EnsureCreated();
        File.WriteAllText(film, "film");
        var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var backend = (PlaybackDouble)(object)playback;
        backend.IsInitialized = false;
        backend.Engines = path => path is null ? new(false, "none", Error: missing, IsEngineSelected: false) : path == good ? new(true, "ready", good) : new(false, "bad", Error: refusal);
        var vm = new MainViewModel(playback, new JsonSettingsService(paths, new LoggerDouble()), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        var notice = new NoticeView { DataContext = vm };
        var start = new StartView { DataContext = vm };
        bool StartOffers()
        {
            start.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            start.Measure(new Size(800, 700));
            start.Arrange(new Rect(0, 0, 800, 700));
            start.UpdateLayout();
            return Shown(start).OfType<Button>().Any(button => button.Content as string == "Choose playback engine");
        }
        Button[] ProblemButtons()
        {
            notice.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            notice.Measure(new Size(620, double.PositiveInfinity));
            notice.Arrange(new Rect(notice.DesiredSize));
            notice.UpdateLayout();
            // The first card is the problem. A Blu-ray can show its own notice below.
            var card = (Border)((StackPanel)notice.Content).Children[0];
            return card.IsVisible || card.Visibility == Visibility.Visible ? [.. Shown(card).OfType<Button>()] : [];
        }
        string Offered() => string.Join(", ", ProblemButtons().Select(button => button.Content));
        async Task ChooseAsync(string? path)
        {
            vm.EnginePrompt = _ => path;
            var button = ProblemButtons().Single(candidate => (string)candidate.Content == "Choose file");
            Require(button.Command == vm.ChooseEngineCommand && AutomationProperties.GetName(button) == "Choose the playback engine file" && button.Focusable && button.IsTabStop, "The button uses the one engine selection, has a name and can be reached by keyboard");
            button.Command.Execute(null);
            await Task.Delay(50);
        }

        try
        {
            await vm.InitializeViewAsync();
            await vm.AttachVideoAsync(1);
            Check(vm.IsEngineMissing && !vm.HasProblem && Offered() == "" && StartOffers(), "Starting without an engine is a hint on the start screen, not a problem");

            var disc = new DiscSource(@"E:\", "Disc", DiscKind.Dvd, true);
            var bluRay = new DiscSource(@"F:\", "Disc", DiscKind.BluRay, true);
            var title = new BluRayTitle(0, false, TimeSpan.FromMinutes(90));
            async Task PlayTitleAsync(DiscSource source)
            {
                typeof(MainViewModel).GetField("_activeDisc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, source);
                vm.PlayBluRayTitleCommand.Execute(title);
                await Task.Delay(50);
            }
            async Task PlayAsync(DiscSource source) { vm.PlayDiscCommand.Execute(source); await Task.Delay(50); }
            (string Name, Func<Task> Open, string Other)[] opens =
            [
                ("file", () => vm.OpenPathAsync(film), "It broke."),
                ("stream", () => vm.OpenNetworkAsync(new Uri("https://example.com/a.mp4")), "It broke."),
                ("DVD", () => PlayAsync(disc), "DVD could not be opened. Open the Parallax Studio log for details."),
                ("Blu-ray", () => PlayAsync(bluRay), "Blu-ray could not be opened. Open the Parallax Studio log for details."),
                ("DVD title", () => PlayTitleAsync(disc), "DVD title 1 could not be opened."),
                ("Blu-ray title", () => PlayTitleAsync(bluRay), "Blu-ray title 1 could not be opened.")
            ];
            foreach (var (name, open, other) in opens)
            {
                backend.OpenFailure = new PlaybackEngineUnavailableException(missing);
                await open();
                Check(vm.ProblemText == missing && vm.StatusText == missing && vm.IsEngineProblem && Offered() == "Choose file, Dismiss" && !StartOffers(), $"{name}: the missing engine must be named and offered: {vm.ProblemText} [{Offered()}]");
                // The engine is still missing, but this failure has another reason.
                backend.OpenFailure = new InvalidOperationException("It broke.");
                await open();
                Check(vm.ProblemText == other && !vm.IsEngineProblem && Offered() == "Dismiss" && StartOffers(), $"{name}: another failure must not offer an engine: {vm.ProblemText} [{Offered()}]");
            }

            backend.OpenFailure = new PlaybackEngineUnavailableException(missing);
            await vm.OpenPathAsync(film);
            vm.DismissProblemCommand.Execute(null);
            Check(!vm.HasProblem && !vm.IsEngineProblem && Offered() == "" && StartOffers(), "Dismiss hides both, and the start screen offers the choice again");
            await vm.OpenPathAsync(film);
            Check(Offered() == "Choose file, Dismiss", "Another attempt offers it again");
            backend.OpenFailure = new InvalidOperationException("The sound cannot be muted.");
            vm.ToggleMuteCommand.Execute(null);
            await Task.Delay(50);
            Check(vm.ProblemText == "The sound cannot be muted." && Offered() == "Dismiss", $"A different problem that replaces the message has no engine button: {Offered()}");
            backend.OpenFailure = new PlaybackEngineUnavailableException(missing);
            await vm.OpenPathAsync(film);

            await ChooseAsync(null);
            Check(vm.ProblemText == missing && Offered() == "Choose file, Dismiss" && vm.GetWindowSettings().PlaybackEnginePath is null, "Cancelling changes nothing");
            await ChooseAsync(bad);
            Check(vm.ProblemText == refusal && Offered() == "Choose file, Dismiss" && vm.GetWindowSettings().PlaybackEnginePath is null, "A refused file is explained, is not kept, and another can be chosen");
            var (opened, network, discs) = (backend.FileOpens, backend.NetworkOpens.Count, backend.BluRayOpens + backend.BluRayTitleOpens + backend.DvdOpens + backend.DvdTitleOpens);
            backend.OpenFailure = null;
            await ChooseAsync(good);
            Check(vm.GetWindowSettings().PlaybackEnginePath == good && !vm.HasProblem && !vm.IsEngineProblem && !vm.IsEngineMissing && Offered() == "" && !StartOffers(), $"A usable file clears the message: {vm.ProblemText}");
            await Task.Delay(150);
            Check((backend.FileOpens, backend.NetworkOpens.Count, backend.BluRayOpens + backend.BluRayTitleOpens + backend.DvdOpens + backend.DvdTitleOpens) == (opened, network, discs), "Nothing is opened again by itself");

            // The engine file changed after it was loaded: only the DVD process notices.
            backend.OpenFailure = new PlaybackEngineUnavailableException("The playback engine was not found.");
            await PlayAsync(disc);
            await ChooseAsync(good);
            Check(!vm.HasProblem && vm.StatusText.StartsWith("Saved.", StringComparison.Ordinal), $"With an engine in use the choice counts from the next start: {vm.StatusText}");
        }
        finally
        {
            await vm.ShutdownAsync();
            Directory.Delete(root, recursive: true);
        }

        return passed;
    }

    private sealed class LineLogger : IAppLogger
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();
        private Task Add(string line) { Lines.Enqueue(line); return Task.CompletedTask; }
        public Task InfoAsync(string message, CancellationToken token = default) => Add(message);
        public Task WarningAsync(string message, CancellationToken token = default) => Add(message);
        public Task ErrorAsync(string message, Exception? exception = null, CancellationToken token = default) => Add(message + exception);
    }

    private sealed class TmdbAnswers(byte[] poster) : HttpMessageHandler
    {
        public int Calls;
        public (HttpStatusCode Status, string Body)? Refusal { get; set; }
        public TaskCompletionSource? Hold { get; set; }
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            if (Hold is { } hold) { Reached.TrySetResult(); await hold.Task; }
            if (Refusal is { } refusal) return new(refusal.Status) { Content = new StringContent(refusal.Body) };
            var url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("/search/movie", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"results":[{"id":9,"title":"Movie","release_date":"2016-11-10","overview":"TMDB plot.","poster_path":"/a.jpg"}]}""") };
            if (url.EndsWith("/configuration", StringComparison.Ordinal))
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"images":{"secure_base_url":"https://image.tmdb.org/t/p/","poster_sizes":["w500"]}}""") };
            return url.Contains("image.tmdb.org", StringComparison.Ordinal) ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(poster) } : new(HttpStatusCode.NotFound);
        }
    }

    public static async Task<int> RunTmdbDataChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        async Task<bool> UntilAsync(Func<bool> done)
        {
            for (var i = 0; i < 100; i++) { if (done()) return true; await Task.Delay(30); }
            return false;
        }

        foreach (var scenario in new[] { "delete", "delete with own artwork", "delete while loading", "suspended", "invalid key" })
        {
            using var fixture = new ArtworkFixture();
            using var art = new ArtworkFixture();
            art.WriteImage("tmdb.png", 60, 90);
            var root = Path.Combine(fixture.DirectoryPath, "profile");
            var paths = new AppPaths(root);
            paths.EnsureCreated();
            var cache = Path.Combine(paths.Cache, "artwork", "tmdb");
            Directory.CreateDirectory(cache);
            var own = scenario == "delete with own artwork";
            if (own) fixture.WriteImage("movie.png", 100, 150);
            Directory.CreateDirectory(Path.Combine(root, "services", "one"));
            foreach (var file in new[] { "resume.json", "services.json", "preserved-services.json", @"services\one\Cookies", @"cache\other.bin", @"cache\artwork\tmdb\folder.jpg", @"logs\old.log" })
                File.WriteAllText(Path.Combine(root, file), "keep " + file);
            string[] Kept() => [.. Directory.GetFiles(fixture.DirectoryPath, "*", SearchOption.AllDirectories)
                .Where(file => !file.EndsWith("settings.json", StringComparison.Ordinal) && !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), "^[0-9a-f]{64}\\."))
                .Order().Select(file => file + "=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))))];
            string[] FromTmdb() => [.. Directory.GetFiles(cache).Where(file => Path.GetFileName(file).Length > 60)];
            var kept = Kept();

            using var answers = new TmdbAnswers(File.ReadAllBytes(art.PathFor("tmdb.png")));
            using var http = new HttpClient(answers);
            var service = new TmdbArtworkService(http, "test-token", cache);
            var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
            var backend = (PlaybackDouble)(object)playback;
            var log = new LineLogger();
            var settings = new JsonSettingsService(paths, log);
            var vm = new MainViewModel(playback, settings, new ResumeDouble(), new DiscDouble(), log, new FilePickerService(), new ProtectionDouble(), null, service);
            try
            {
                await vm.InitializeViewAsync();
                (vm.SeekStepSeconds, vm.CacheOnlineArtwork) = (15, true);
                if (scenario == "delete while loading") answers.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.Publish(new PlaybackSnapshot(PlaybackState.Playing, fixture.Media, "Movie", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(100), 50, false));

                if (scenario == "delete while loading") await answers.Reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
                else Check(await UntilAsync(() => vm.IsMediaConfirmed && vm.HasOverview) && FromTmdb().Length == 2 && ((BitmapSource)vm.Artwork!).PixelWidth == (own ? 100 : 60), $"{scenario}: precondition, TMDB data is shown and cached");

                if (scenario is "suspended" or "invalid key")
                {
                    answers.Refusal = (HttpStatusCode.Unauthorized, scenario == "suspended" ? """{"status_code":10}""" : """{"status_code":7}""");
                    File.WriteAllText(fixture.PathFor("second.mkv"), "film");
                    kept = Kept();
                    backend.Publish(new PlaybackSnapshot(PlaybackState.Playing, fixture.PathFor("second.mkv"), "Second film", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(90), 50, false));
                    Check(await UntilAsync(() => vm.OnlineArtworkStatus.Contains("code", StringComparison.Ordinal)), $"{scenario}: Settings must say it: {vm.OnlineArtworkStatus}");
                    if (scenario == "invalid key")
                    {
                        Check(vm.OnlineArtworkEnabled && FromTmdb().Length == 2 && !vm.HasProblem, "An invalid key may be a typing error: nothing is deleted or changed");
                        Check(Kept().SequenceEqual(kept), "nothing else changes");
                        continue;
                    }
                    Check(await UntilAsync(() => !vm.OnlineArtworkEnabled), "A suspended account turns lookups off");
                }
                else
                {
                    var asked = 0;
                    vm.TmdbDeletionPrompt = () => { asked++; return false; };
                    vm.DeleteTmdbDataCommand.Execute(null);
                    await Task.Delay(50);
                    Check(asked == 1 && vm.OnlineArtworkEnabled && (scenario == "delete while loading" || (FromTmdb().Length == 2 && vm.HasOverview)), $"{scenario}: refusing the question changes nothing");
                    vm.TmdbDeletionPrompt = () => true;
                    vm.DeleteTmdbDataCommand.Execute(null);
                    Check(await UntilAsync(() => vm.StatusText.StartsWith("TMDB data deleted", StringComparison.Ordinal)), $"{scenario}: {vm.StatusText}");
                    answers.Hold?.TrySetResult();
                }

                await Task.Delay(200);
                Check(FromTmdb().Length == 0 && !Directory.EnumerateFiles(cache).Any(file => file.EndsWith(".pending", StringComparison.Ordinal)), $"{scenario}: no TMDB file is left: {string.Join(", ", FromTmdb())}");
                Check(!vm.IsMediaConfirmed && !vm.HasOverview && !vm.MediaFacts.Contains("2016", StringComparison.Ordinal), $"{scenario}: title, year and plot from TMDB leave the screen: {vm.MediaTitle}, {vm.MediaFacts}");
                Check(own ? vm.Artwork is BitmapSource { PixelWidth: 100 } : vm.Artwork is null, $"{scenario}: only the user's own artwork stays");
                Check(Kept().SequenceEqual(kept), $"{scenario}: every other file must be unchanged");
                var calls = answers.Calls;
                backend.Publish(new PlaybackSnapshot(PlaybackState.Playing, fixture.PathFor("third.mkv"), "Third film", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(90), 50, false));
                await Task.Delay(150);
                Check(answers.Calls == calls && FromTmdb().Length == 0, $"{scenario}: no lookup follows until the user turns them on");
                Check(!log.Lines.Any(line => line.Contains("TMDB plot", StringComparison.Ordinal)), $"{scenario}: the log holds no TMDB data");
                await vm.ShutdownAsync();
                var saved = await new JsonSettingsService(paths, log).LoadAsync();
                Check(saved is { OnlineArtworkEnabled: false, CacheOnlineArtwork: true, SeekStepSeconds: 15 }, $"{scenario}: only the lookup setting changes, and it is saved");
            }
            finally { answers.Hold?.TrySetResult(); await vm.ShutdownAsync(); }
        }

        // The sweep at the start, before any film is opened.
        using (var fixture = new ArtworkFixture())
        {
            var file = fixture.PathFor(new string('a', 64) + ".image");
            fixture.WriteImage("poster.png", 60, 90);
            File.Copy(fixture.PathFor("poster.png"), file);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - TimeSpan.FromDays(181));
            using var http = new HttpClient(new TmdbAnswers([]));
            var vm = new MainViewModel(DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new FixedSettings(new AppSettings { OnlineArtworkEnabled = false, CacheOnlineArtwork = false }), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble(), null, new TmdbArtworkService(http, null, fixture.DirectoryPath));
            await vm.InitializeViewAsync();
            Check(await UntilAsync(() => !File.Exists(file)) && File.Exists(fixture.PathFor("poster.png")), "Expired data is deleted at the start, also with both settings off");
            await vm.ShutdownAsync();
        }

        // View models that are given no service, as in every other check, must not reach the user's cache.
        var plain = new MainViewModel(DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new SettingsDouble(), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        var field = (TmdbArtworkService)typeof(MainViewModel).GetField("_tmdbArtworkService", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plain)!;
        Check(typeof(TmdbArtworkService).GetField("_cacheRoot", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(field) is null, "Without a service there is no cache folder");
        await plain.ShutdownAsync();
        return passed;
    }

    /// <summary>Settings shows the logo and TMDB's own sentence in every theme and text size.</summary>
    public static async Task<int> RunTmdbCreditsChecksAsync()
    {
        const string sentence = "This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.";
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }
        var vm = new MainViewModel(DispatchProxy.Create<IPlaybackService, PlaybackDouble>(), new SettingsDouble(), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        try
        {
            foreach (var theme in StudioAppearanceService.Themes)
            foreach (var size in StudioAppearanceService.TextSizes)
            {
                (vm.SelectedTheme, vm.SelectedTextSize) = (theme, size);
                var view = new SettingsView { DataContext = vm };
                view.Measure(new Size(400, 4000));
                view.Arrange(new Rect(0, 0, 400, 4000));
                view.UpdateLayout();
                await view.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                var logo = Shown(view).OfType<Image>().Single(image => AutomationProperties.GetName(image) == "TMDB logo");
                Check(Math.Abs(logo.ActualWidth / logo.ActualHeight - 273.42 / 35.52) < 0.01, $"{theme}, {size}: the proportions of the logo: {logo.ActualWidth}x{logo.ActualHeight}");
                Check(logo.ActualHeight < 34 && logo.ActualWidth < 128, "the logo stays less prominent than the application's own mark");
                var text = Shown(view).OfType<TextBlock>().Single(block => block.Text == sentence);
                Check(System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(text) is null && text.FontSize >= 12, $"{theme}, {size}: the notice is complete");
                var background = Backdrop(logo);
                foreach (var stop in new[] { "#90cea1", "#3cbec9", "#00b3e5" })
                    Check(Contrast((Color)ColorConverter.ConvertFromString(stop), background) >= 4.5, $"{theme}: {stop} on {background} is hard to see: {Contrast((Color)ColorConverter.ConvertFromString(stop), background):0.0}");
            }
        }
        finally
        {
            StudioAppearanceService.ApplyTheme(null);
            StudioAppearanceService.ApplyTypography(null, null);
            await vm.ShutdownAsync();
        }
        return passed;
    }

    private static Color Backdrop(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Border { Background: SolidColorBrush { Color.A: 255 } solid }) return solid.Color;
        return ((SolidColorBrush)Application.Current.FindResource("SurfaceBrush")).Color;
    }
}
