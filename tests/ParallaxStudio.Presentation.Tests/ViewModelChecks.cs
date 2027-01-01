using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ParallaxStudio.App;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Events;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

internal static partial class ViewModelChecks
{
    public static async Task<int> RunAsync(string[] args)
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }
        var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var backend = (PlaybackDouble)(object)playback;
        var settings = new SettingsDouble();
        var vm = new MainViewModel(playback, settings, new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        try
        {
            await vm.InitializeViewAsync();
            Check(vm.InterfaceDensity == "Comfortable", "Old settings must default to comfortable density");
            Check(!vm.HasOverview, "Plot section must start hidden without an overview");
            vm.NowPlayingOverview = "A linguist works with the military to communicate with alien lifeforms.";
            Check(vm.HasOverview, "Plot section must appear when an overview is supplied");
            Check(!vm.IsOverviewExpanded && vm.OverviewToggleLabel == "Full plot", "Plot must start collapsed with a Full plot affordance");
            vm.ToggleOverviewCommand.Execute(null);
            Check(vm.IsOverviewExpanded && vm.OverviewToggleLabel == "Show less", "Plot toggle must expand");
            vm.ToggleOverviewCommand.Execute(null);
            Check(!vm.IsOverviewExpanded && vm.OverviewToggleLabel == "Full plot", "Plot toggle must collapse again");
            vm.NowPlayingOverview = string.Empty;
            Check(!vm.HasOverview, "Clearing the overview must hide the plot section");
            Check(StudioAppearanceService.Motion.ReduceMotion == !SystemParameters.ClientAreaAnimation, "Initial motion must respect Windows animation preference");
            var comfortableSidebarWidth = (double)Application.Current.Resources["StudioSidebarWidth"];
            var comfortableButtonSize = (double)Application.Current.Resources["StudioIconButtonSize"];
            vm.InterfaceDensity = "Compact";
            vm.ReduceMotion = true;
            Check(settings.Saved?.InterfaceDensity == "Compact" && settings.Saved.ReduceMotion, "Appearance settings must persist");
            Check(StudioAppearanceService.Motion.ReduceMotion, "Reduced motion must reach the shared control preference");
            var motionButton = new Button { Style = (Style)Application.Current.Resources["CommandButton"] };
            motionButton.ApplyTemplate();
            var reducedTemplate = Application.Current.Resources["ReducedMotionCommandButtonTemplate"];
            Check(ReferenceEquals(motionButton.Template, reducedTemplate), "Reduced motion must select the immediate-feedback control template");
            vm.ReduceMotion = false;
            await Task.Delay(10);
            motionButton.ApplyTemplate();
            Check(StudioAppearanceService.Motion.ReduceMotion == !SystemParameters.ClientAreaAnimation, "Disabling app reduced motion must still respect Windows");
            if (SystemParameters.ClientAreaAnimation)
                Check(!ReferenceEquals(motionButton.Template, reducedTemplate), "Standard motion must restore the animated control template");
            vm.ReduceMotion = true;
            Check((double)Application.Current.Resources["StudioSidebarWidth"] < comfortableSidebarWidth &&
                (double)Application.Current.Resources["StudioIconButtonSize"] < comfortableButtonSize, "Compact density must reduce sidebar and transport dimensions");
            vm.InterfaceDensity = "Comfortable";
            Check((double)Application.Current.Resources["StudioSidebarWidth"] == comfortableSidebarWidth &&
                (double)Application.Current.Resources["StudioIconButtonSize"] == comfortableButtonSize, "Comfortable density must restore layout dimensions");
            vm.InterfaceDensity = "Compact";

            const string first = @"C:\presentation-fixture\first.mkv";
            const string second = @"C:\presentation-fixture\second.mkv";
            await LocalArtworkDuringMetadataAsync(Check);
            await LocalArtworkWithCachedOverviewAsync(Check);
            await LegacyPosterBackfillAsync(Check);
            backend.Tracks = Tracks("1920×1080 • 24 fps", "aac");
            backend.Publish(Playing(first, "First film"));
            await Task.Delay(250);
            Check(vm.MediaBadges.Contains("1920×1080"), "First ready snapshot must refresh metadata with the title browser closed");

            using (var fixture = new ArtworkFixture())
            {
                fixture.WriteImage("movie.png", 100, 150);
                backend.Publish(Playing(fixture.Media, "Film with local art"));
                for (var attempt = 0; attempt < 40 && vm.Artwork is null; attempt++) await Task.Delay(25);
                Check(vm.Artwork?.IsFrozen == true, "Artwork must reach the view model as a frozen image");
                backend.Publish(Playing(first, "First film"));
                Check(vm.Artwork is null, "Switching source must clear its predecessor's artwork immediately");
                backend.Publish(Playing(fixture.Media, "Fast switch"));
                backend.Publish(Playing(first, "First film"));
                await Task.Delay(250);
                Check(vm.Artwork is null, "Late artwork from a superseded source must be discarded");
            }

            // Hold an old source's navigation read while a new source loads.
            var oldRead = new TaskCompletionSource<IReadOnlyList<MediaTrack>>();
            backend.NextTrackRead = oldRead.Task;
            var staleRefresh = vm.SelectAudioTrackAsync(backend.Tracks[1]);
            backend.Publish(Playing(second, "Second film") with { State = PlaybackState.Loading, Duration = TimeSpan.Zero });
            Check(vm.MediaBadges.SequenceEqual(new[] { "Local file" }) && vm.AudioTracks.Count == 0, "Loading a new source must clear old badges and track choices");
            Check(vm.ProgressText == "Reading runtime…", "Unknown runtime needs a placeholder");
            backend.Tracks = Tracks("3840×2160 • 23.976 fps • HDR (PQ)", "truehd");
            backend.Publish(Playing(second, "Second film"));
            oldRead.SetResult(Tracks("1920×1080 • 24 fps", "aac"));
            await staleRefresh;
            await Task.Delay(250);
            Check(vm.MediaBadges.Contains("3840×2160") && !vm.MediaBadges.Contains("1920×1080"), "Stale reads must not overwrite a new source");
            Check(vm.MediaBadges.Contains("HDR · PQ") && vm.MediaBadges.Contains("TrueHD"), "Badges must follow the selected streams");

            backend.Publish(Playing(second, "Second film") with { State = PlaybackState.Paused, Position = TimeSpan.FromMinutes(30) });
            Check(vm.NowPlayingStateText == "PAUSED" && Math.Abs(vm.NowPlayingProgress - 50) < .01, "Paused progress must remain accurate");
            Check(vm.MediaBadges.Contains("HDR · PQ"), "Pause and seek must preserve metadata");

            // A failed open before Loading must preserve the paused presentation.
            backend.OpenFailure = new IOException("Synthetic open failure");
            await vm.OpenPathAsync(@"C:\presentation-fixture\missing.mkv");
            Check(vm.MediaBadges.Contains("3840×2160") && vm.NowPlayingTitle == "Second film", "Rejected opens must preserve the current media presentation");
            backend.OpenFailure = null;

            // Decoder properties can arrive after the track list and container FPS.
            const string optical = "Blu-ray disc • E:\\ • title 2";
            backend.Tracks = Tracks("23.976 fps", "dca");
            backend.Publish(Playing(optical, "Disc — Title 2") with { State = PlaybackState.Loading });
            backend.Publish(Playing(optical, "Disc — Title 2"));
            await Task.Delay(300);
            backend.Tracks = Tracks("3840×2160 • 23.976 fps • HDR (HLG)", "dca");
            await Task.Delay(850);
            Check(vm.MediaBadges.Contains("HDR · HLG") && vm.MediaBadges.Contains("DTS"), "Later decoder metadata must replace FPS-only details without guessing DTS-HD");
            Check(backend.DiscoveryCalls == 0, "Metadata presentation must never trigger optical title discovery");
            backend.Publish(Playing("DVD disc • E:\\ • DVD title 4", "Disc — Program") with { State = PlaybackState.Loading });
            backend.Publish(Playing("DVD disc • E:\\ • DVD title 4", "Disc — Program"));
            await Task.Delay(250);
            Check(vm.SourceText == "DVD · E:\\ · DVD title 4", "DVD presentation must use the backend's reconciled title number");

            // The transport action label must follow the real playback state: Pause only
            // while playing or loading (the backend is unpaused and will play), Play for
            // everything else. A stopped or faulted player must never offer "Pause".
            backend.Publish(Playing(first, "First film"));
            Check(vm.PlayPauseText == "Pause", "Playing must offer the Pause action");
            backend.Publish(Playing(first, "First film") with { State = PlaybackState.Paused });
            Check(vm.PlayPauseText == "Play", "Paused must offer the Play action");
            backend.Publish(Playing(first, "First film") with { State = PlaybackState.Loading });
            Check(vm.PlayPauseText == "Pause", "Loading must offer the upcoming Pause action");
            backend.Publish(Playing(first, "First film") with { State = PlaybackState.Stopped });
            Check(vm.PlayPauseText == "Play", "Stopped must not offer Pause");
            backend.Publish(Playing(first, "First film") with { State = PlaybackState.Faulted });
            Check(vm.PlayPauseText == "Play", "Faulted must not offer Pause");

            // A Blu-ray title genuinely named "The Road" must display its real name;
            // disc-specific suppressions are not allowed. Generic fallbacks stay unchanged.
            var roadTitle = new BluRayTitle(0, false, TimeSpan.FromMinutes(111), Name: "The Road", IsLikelyMainFeature: true);
            Check(roadTitle.PrimaryText == "The Road", "A Blu-ray title genuinely named The Road must display its real name");
            var unnamedMainFeature = new BluRayTitle(0, false, TimeSpan.FromMinutes(111), IsLikelyMainFeature: true);
            Check(unnamedMainFeature.PrimaryText == "Blu-ray Main Feature", "Unnamed Blu-ray main-feature fallback must remain unchanged");
            var dvdFeature = new BluRayTitle(2, false, TimeSpan.FromMinutes(95), SourceKind: DiscKind.Dvd, IsLikelyMainFeature: true);
            Check(dvdFeature.PrimaryText == $"Feature / Long Program — {dvdFeature.DurationText}",
                "DVD title presentation must remain unchanged");

            // Switching to a local file must not leave the previous disc's titles,
            // selection, or browser panel behind.
            var staleTitle = new BluRayTitle(1, false, TimeSpan.FromMinutes(44));
            vm.BluRayTitles.Add(staleTitle);
            vm.SelectedBluRayTitle = staleTitle;
            vm.IsBluRayPanelOpen = true;
            backend.Publish(Playing(first, "First film"));
            await vm.OpenPathAsync(first);
            Check(vm.BluRayTitles.Count == 0 && vm.SelectedBluRayTitle is null && !vm.IsBluRayPanelOpen,
                "Opening a local file must clear stale optical titles, selection, and the title browser");

            // A stop/fault transition must clear the title browser's PLAYING badge and
            // banner without discarding discovered titles (Phase 5 regression). The double
            // mirrors the service contract: live playback reports one active title, a
            // stopped snapshot reports none.
            var bluRayDisc = new DiscSource(@"E:\", "THE_ROAD", DiscKind.BluRay, true);
            IReadOnlyList<BluRayTitle> roadActive =
            [
                new BluRayTitle(0, true, TimeSpan.FromMinutes(111), ChapterCount: 16, Playlist: "00004.mpls", Name: "The Road", IsLikelyMainFeature: true),
                new BluRayTitle(1, false, TimeSpan.FromMinutes(20), Playlist: "00010.mpls", Name: "The Road")
            ];
            backend.LibMmbdAvailable = true;
            backend.TitlesToReturn = roadActive;
            vm.BrowseDiscTitlesCommand.Execute(bluRayDisc);
            for (var attempt = 0; attempt < 100 && (vm.BluRayTitles.Count == 0 || vm.IsBluRayTitleDiscoveryBusy); attempt++) await Task.Delay(25);
            Check(vm.IsBluRayPanelOpen && vm.BluRayTitles.Count == 2, "Blu-ray browse must populate the title browser");
            Check(vm.BluRayTitles.Count(title => title.IsActive) == 1 && vm.BluRayTitleSummary.Contains("is playing"),
                "A live Blu-ray title must show the PLAYING badge and banner");
            backend.TitlesToReturn = roadActive.Select(title => title with { IsActive = false }).ToArray();
            backend.Publish(Playing(@"Blu-ray disc • E:\ • title 1", "The Road — Title 1") with { State = PlaybackState.Stopped });
            for (var attempt = 0; attempt < 100 && vm.BluRayTitles.Any(title => title.IsActive); attempt++) await Task.Delay(25);
            Check(vm.BluRayTitles.Count == 2, "Blu-ray stop must keep the discovered titles");
            Check(!vm.BluRayTitles.Any(title => title.IsActive), "Blu-ray stop must clear the stale PLAYING badge");
            Check(!vm.BluRayTitleSummary.Contains("is playing"), "Blu-ray stop must clear the playing claim from the banner");
            Check(vm.BluRayTitleSummary.Contains("2 titles discovered"), "The banner must keep the discovery metadata after stop");
            Check(vm.SelectedBluRayTitle is not null, "Selection may remain after stop");

            // Reopening playback must identify the correct active title again.
            backend.TitlesToReturn = roadActive;
            backend.Publish(Playing(@"Blu-ray disc • E:\ • title 1", "The Road — Title 1"));
            vm.BrowseDiscTitlesCommand.Execute(bluRayDisc);
            for (var attempt = 0; attempt < 100 && !vm.BluRayTitles.Any(title => title.IsActive); attempt++) await Task.Delay(25);
            Check(vm.BluRayTitles.Count(title => title.IsActive) == 1 && vm.BluRayTitleSummary.Contains("is playing"),
                "Reopened playback must identify the active Blu-ray title again");

            // The DVD browser shares the panel; a reconciled, verified mapping carries the
            // PLAYING badge and matched banner, and stop must clear both.
            var dvdDisc = new DiscSource(@"D:\", "DR_WHO_D13", DiscKind.Dvd, true);
            backend.TitlesToReturn =
            [
                new BluRayTitle(0, false, TimeSpan.FromMinutes(24), SourceKind: DiscKind.Dvd, IsLikelyEpisode: true),
                new BluRayTitle(2, true, TimeSpan.FromMinutes(95), SourceKind: DiscKind.Dvd, IsLikelyMainFeature: true,
                    DvdPlaybackTitleNumber: 7, IsDvdMappingVerified: true)
            ];
            vm.BrowseDiscTitlesCommand.Execute(dvdDisc);
            for (var attempt = 0; attempt < 120 && !vm.BluRayTitleSummary.Contains("matched title"); attempt++) await Task.Delay(25);
            Check(vm.BluRayTitles.Count(title => title.IsActive) == 1 && vm.BluRayTitleSummary.Contains("matched title"),
                "A reconciled DVD title must show the PLAYING badge and matched banner");
            backend.TitlesToReturn = backend.TitlesToReturn.Select(title => title with { IsActive = false }).ToArray();
            backend.Publish(Playing(@"DVD disc • D:\ • DVD title 8", "DR_WHO_D13 — Program") with { State = PlaybackState.Stopped });
            for (var attempt = 0; attempt < 100 && vm.BluRayTitles.Any(title => title.IsActive); attempt++) await Task.Delay(25);
            Check(vm.BluRayTitles.Count == 2 && !vm.BluRayTitles.Any(title => title.IsActive),
                "DVD stop must keep the discovered titles but clear the stale PLAYING badge");
            Check(!vm.BluRayTitleSummary.Contains("matched title"), "DVD stop must clear the matched claim from the banner");

            // The shared transport shortcuts drive the same commands from the main window
            // and the floating fullscreen controls window.
            var volumeBefore = vm.Volume;
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Up) && vm.Volume == Math.Min(100, volumeBefore + 5),
                "Up must raise the volume by 5");
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Down) && vm.Volume == volumeBefore,
                "Down must lower the volume by 5");
            vm.Volume = 100;
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Up) && vm.Volume == 100, "Volume must clamp at 100");
            vm.Volume = 0;
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Down) && vm.Volume == 0, "Volume must clamp at 0");
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Space), "Space must be handled");
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Left), "Left must be handled");
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Right), "Right must be handled");
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.M), "M must be handled");
            Check(!vm.IsFullscreen && TransportKeyboardShortcuts.TryHandle(vm, Key.F) && vm.IsFullscreen,
                "F must enter fullscreen");
            Check(TransportKeyboardShortcuts.TryHandle(vm, Key.Escape) && !vm.IsFullscreen,
                "Escape must leave fullscreen when enabled");
            Check(!TransportKeyboardShortcuts.TryHandle(vm, Key.Escape), "Escape outside fullscreen is not a transport key");
            Check(!TransportKeyboardShortcuts.TryHandle(vm, Key.A), "Unrelated keys must not be handled");

            var previewIndex = Array.IndexOf(args, "--preview");
            await RenderChecksAsync(vm, backend, previewIndex >= 0 && previewIndex + 1 < args.Length
                ? Path.GetFullPath(args[previewIndex + 1]) : null, Check);
            passed++;

            backend.Publish(backend.Snapshot with { State = PlaybackState.Stopped });
            Check(vm.Artwork is null && vm.MediaBadges.Count == 0 && vm.MediaDetails.Count == 0, "Stop must clear media artwork and details");
            Check(vm.NowPlayingProgress == 0 && vm.NowPlayingStateText == "READY", "Stop must return to the ready presentation");
        }
        finally { await vm.ShutdownAsync(); }
        return passed;
    }

    private static async Task LocalArtworkDuringMetadataAsync(Action<bool, string> check)
    {
        using var fixture = new ArtworkFixture();
        fixture.WriteImage("movie.png", 100, 150);
        var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var backend = (PlaybackDouble)(object)playback;
        var search = new TaskCompletionSource<System.Net.Http.HttpResponseMessage>();
        using var handler = new MetadataHandler(search.Task);
        using var http = new System.Net.Http.HttpClient(handler);
        var vm = new MainViewModel(playback, new SettingsDouble(), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        typeof(MainViewModel).GetField("_tmdbArtworkService", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, new TmdbArtworkService(http, "test-token", fixture.DirectoryPath));
        try
        {
            await vm.InitializeViewAsync();
            vm.OnlineArtworkEnabled = true;
            backend.Publish(Playing(fixture.Media, "Fixture film"));
            for (var attempt = 0; attempt < 100 && !handler.Started; attempt++) await Task.Delay(25);
            check(handler.Started, "Synthetic metadata lookup must start");
            check(vm.Artwork is BitmapSource { PixelWidth: 100 }, "Local artwork must appear before pending online metadata completes");
            search.SetException(new TaskCanceledException("Synthetic HTTP timeout"));
            await Task.Delay(100);
            check(vm.Artwork is BitmapSource { PixelWidth: 100 } && !vm.HasOverview, "Online failure must preserve preferred local artwork without a plot");
            vm.NowPlayingOverview = "Previous title plot";
            vm.ToggleOverviewCommand.Execute(null);
            backend.Publish(Playing(fixture.Media, "Refined title"));
            check(!vm.HasOverview && !vm.IsOverviewExpanded, "Refining a title must clear its previous plot and expansion immediately");
        }
        finally
        {
            search.TrySetCanceled();
            await vm.ShutdownAsync();
        }
    }

    private static async Task LocalArtworkWithCachedOverviewAsync(Action<bool, string> check)
    {
        using var fixture = new ArtworkFixture();
        fixture.WriteImage("movie.png", 100, 150);
        fixture.WriteImage("remote.png", 20, 30);
        using var handler = new AcceptedMetadataHandler(File.ReadAllBytes(fixture.PathFor("remote.png")));
        using var http = new System.Net.Http.HttpClient(handler);
        var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var backend = (PlaybackDouble)(object)playback;
        var vm = new MainViewModel(playback, new SettingsDouble(), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        var field = typeof(MainViewModel).GetField("_tmdbArtworkService", BindingFlags.NonPublic | BindingFlags.Instance)!;
        field.SetValue(vm, new TmdbArtworkService(http, "test-token", fixture.DirectoryPath));
        try
        {
            await vm.InitializeViewAsync();
            vm.OnlineArtworkEnabled = true;
            vm.CacheOnlineArtwork = true;
            backend.Publish(Playing(fixture.Media, "Fixture film"));
            for (var attempt = 0; attempt < 100 && !vm.HasOverview; attempt++) await Task.Delay(25);
            check(vm.NowPlayingOverview == "Accepted fixture plot." && vm.Artwork is BitmapSource { PixelWidth: 100 },
                "Accepted TMDB overview must accompany preferred local art, not replace it with the remote poster");
            check(handler.Calls == 3, "Overview must use the artwork search, configuration, and download without a separate metadata lookup");
            vm.ToggleOverviewCommand.Execute(null);
            backend.Publish(backend.Snapshot with { State = PlaybackState.Paused, Position = TimeSpan.FromMinutes(12) });
            check(vm.NowPlayingOverview == "Accepted fixture plot." && vm.IsOverviewExpanded && handler.Calls == 3,
                "Pause and seek must preserve the current overview and expansion without another lookup");
            field.SetValue(vm, new TmdbArtworkService(http, null, fixture.DirectoryPath));
            handler.Offline = true;
            backend.Publish(Playing(fixture.PathFor("second.mkv"), "Uncached film"));
            check(!vm.HasOverview, "Source change must clear the accepted plot immediately");
            backend.Publish(Playing(fixture.Media, "Fixture film"));
            for (var attempt = 0; attempt < 100 && !vm.HasOverview; attempt++) await Task.Delay(25);
            check(vm.NowPlayingOverview == "Accepted fixture plot." && vm.Artwork is BitmapSource { PixelWidth: 100 },
                "Offline cache must restore accepted plot alongside local artwork");
            check(handler.Calls == 3, "Offline reload must not issue HTTP");
            vm.ToggleOverviewCommand.Execute(null);
            backend.Publish(backend.Snapshot with { State = PlaybackState.Stopped });
            check(!vm.HasOverview && !vm.IsOverviewExpanded, "Stop must clear plot and expansion state");
        }
        finally { await vm.ShutdownAsync(); }
    }

    private static async Task LegacyPosterBackfillAsync(Action<bool, string> check)
    {
        using var fixture = new ArtworkFixture();
        fixture.WriteImage("legacy.png", 100, 150);
        var bytes = File.ReadAllBytes(fixture.PathFor("legacy.png"));
        var search = new TaskCompletionSource<System.Net.Http.HttpResponseMessage>();
        using var handler = new MetadataHandler(search.Task);
        using var http = new System.Net.Http.HttpClient(handler);
        var service = new TmdbArtworkService(http, "test-token", fixture.DirectoryPath);
        var posterPath = service.GetCachePath(TmdbArtworkQuery.Create(fixture.Media, "Fixture film")!);
        await File.WriteAllBytesAsync(posterPath, bytes);
        var metadataPath = Path.ChangeExtension(posterPath, ".json");
        check(!File.Exists(metadataPath), "Legacy regression must start with a poster and no metadata sidecar");
        var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var backend = (PlaybackDouble)(object)playback;
        var vm = new MainViewModel(playback, new SettingsDouble(), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
        var field = typeof(MainViewModel).GetField("_tmdbArtworkService", BindingFlags.NonPublic | BindingFlags.Instance)!;
        field.SetValue(vm, service);
        try
        {
            await vm.InitializeViewAsync();
            vm.OnlineArtworkEnabled = true;
            vm.CacheOnlineArtwork = true;
            backend.Publish(Playing(fixture.Media, "Fixture film"));
            for (var attempt = 0; attempt < 100 && vm.Artwork is null; attempt++) await Task.Delay(25);
            var cachedPoster = vm.Artwork;
            check(cachedPoster is BitmapSource { PixelWidth: 100 } && !vm.HasOverview && !search.Task.IsCompleted,
                "Legacy cached poster must be visible before metadata HTTP is released");
            for (var attempt = 0; attempt < 100 && !handler.Started; attempt++) await Task.Delay(25);
            check(handler.Started, "Legacy poster-only hit must still perform normal online TMDB resolution");
            search.SetResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) {
                Content = new System.Net.Http.StringContent("""{"results":[{"id":123,"title":"Fixture film","original_title":"Fixture film","release_date":"2016-01-01","poster_path":"/fixture.png","overview":"Accepted fixture plot."}]}""") });
            for (var attempt = 0; attempt < 100 && !vm.HasOverview; attempt++) await Task.Delay(25);
            check(vm.NowPlayingOverview == "Accepted fixture plot." && ReferenceEquals(vm.Artwork, cachedPoster),
                "Accepted backfill plot must reach ViewModel without replacing or losing its cached poster");
            check((await File.ReadAllBytesAsync(posterPath)).SequenceEqual(bytes), "Backfill must preserve existing poster bytes");
            using (var metadata = JsonDocument.Parse(await File.ReadAllTextAsync(metadataPath)))
            {
                check(metadata.RootElement.GetProperty("PosterSha256").GetString() == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                    "Backfilled sidecar must bind to the original cached poster bytes");
            }
            field.SetValue(vm, new TmdbArtworkService(http, null, fixture.DirectoryPath));
            backend.Publish(Playing(fixture.PathFor("second.mkv"), "Uncached film"));
            check(!vm.HasOverview, "Switching away from backfilled title must clear the plot immediately");
            backend.Publish(Playing(fixture.Media, "Fixture film"));
            for (var attempt = 0; attempt < 100 && !vm.HasOverview; attempt++) await Task.Delay(25);
            check(vm.NowPlayingOverview == "Accepted fixture plot." && vm.Artwork is BitmapSource { PixelWidth: 100 },
                "A subsequent token-free cache load must restore the legacy poster and backfilled overview");
            check(handler.Calls == 1, "Backfill must use only the normal authenticated candidate search; offline reload must issue no HTTP");
        }
        finally
        {
            search.TrySetCanceled();
            await vm.ShutdownAsync();
        }
    }

    private sealed class AcceptedMetadataHandler(byte[] poster) : System.Net.Http.HttpMessageHandler
    {
        public int Calls { get; private set; }
        public bool Offline { get; set; }
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (Offline) throw new InvalidOperationException("Offline integration must not issue HTTP");
            var path = request.RequestUri!.AbsolutePath;
            System.Net.Http.HttpContent content = path.Contains("/search/movie", StringComparison.Ordinal)
                ? new System.Net.Http.StringContent("""{"results":[{"id":123,"title":"Fixture film","original_title":"Fixture film","release_date":"2016-01-01","poster_path":"/fixture.png","overview":"Accepted fixture plot."}]}""")
                : path.EndsWith("/configuration", StringComparison.Ordinal)
                    ? new System.Net.Http.StringContent("""{"images":{"secure_base_url":"https://image.tmdb.org/t/p/","poster_sizes":["w500"]}}""")
                    : new System.Net.Http.ByteArrayContent(poster);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class MetadataHandler(Task<System.Net.Http.HttpResponseMessage> response) : System.Net.Http.HttpMessageHandler
    {
        public bool Started { get; private set; }
        public int Calls { get; private set; }
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Started = true;
            return response.WaitAsync(token);
        }
    }

    private static async Task RenderChecksAsync(MainViewModel vm, PlaybackDouble backend, string? directory, Action<bool, string> check)
    {
        if (directory is not null) Directory.CreateDirectory(directory);
        vm.CinemaAutoExpand = false;
        vm.PresentationLayout = ParallaxStudio.App.Presentation.PresentationLayout.Basic;
        backend.Tracks = Tracks("3840×2160 • 23.976 fps • HDR (PQ)", "truehd");
        backend.Publish(Playing(@"C:\presentation-fixture\The Long Way Home.mkv", "The Long Way Home") with { Position = TimeSpan.FromMinutes(23) });
        await vm.OpenPathAsync(@"C:\presentation-fixture\The Long Way Home.mkv");
        await Task.Delay(250);
        var errors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        var window = new MainWindow(vm);
        try
        {
            var content = (FrameworkElement)window.Content;
            vm.SelectedTheme = "Dark Monochrome";
            vm.InterfaceDensity = "Comfortable";
            async Task LayoutAsync()
            {
                await content.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                content.Measure(new Size(1380, 860));
                content.Arrange(new Rect(0, 0, 1380, 860));
                content.UpdateLayout();
            }
            void SavePlot(string name)
            {
                if (directory is null) return;
                var bitmap = new RenderTargetBitmap(1380, 860, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(directory, name + ".png"));
                encoder.Save(file);
            }
            await LayoutAsync();
            var plot = Descendants(content).OfType<TextBlock>().Single(block =>
                System.Windows.Automation.AutomationProperties.GetName(block) == "Plot overview");
            var section = (StackPanel)plot.Parent;
            check(section.Visibility == Visibility.Collapsed, "Rendered plot section must collapse without metadata");
            SavePlot("Plot-none");
            vm.NowPlayingOverview = "A linguist is recruited to communicate with mysterious visitors. As the team studies their language, she must decide what to trust.";
            await LayoutAsync();
            check(section.Visibility == Visibility.Visible && plot.Text == vm.NowPlayingOverview, "Rendered plot must display the supplied overview");
            check(plot.TextWrapping == TextWrapping.Wrap && plot.FontWeight == FontWeights.SemiBold && plot.FontSize == 12, "Small plot text must wrap and be semibold");
            check(Equals(plot.Foreground, Application.Current.Resources["TextSecondaryBrush"]), "Plot foreground must use the current theme");
            SavePlot("Plot-normal");
            vm.NowPlayingOverview = string.Join(" ", Enumerable.Repeat("This long synthetic overview exercises wrapping, expansion, and the sidebar's scrolling layout without using personal media.", 12));
            await LayoutAsync();
            var collapsedHeight = plot.ActualHeight;
            check(collapsedHeight is > 50 and <= 76, "Long plot must initially be constrained to roughly four lines");
            SavePlot("Plot-long-collapsed");
            vm.ToggleOverviewCommand.Execute(null);
            await LayoutAsync();
            check(double.IsPositiveInfinity(plot.MaxHeight) && plot.ActualHeight > collapsedHeight, "Expanding must reveal additional plot lines");
            SavePlot("Plot-long-expanded");
            vm.ToggleOverviewCommand.Execute(null);
            await LayoutAsync();
            check(plot.ActualHeight <= 76, "Collapsing must restore the restrained plot height");
            foreach (var empty in new string?[] { null, string.Empty, "   " })
            {
                vm.NowPlayingOverview = empty!;
                await LayoutAsync();
                check(section.Visibility == Visibility.Collapsed, "Null, empty, or whitespace plots must collapse the actual section");
            }
            vm.NowPlayingOverview = "A linguist is recruited to communicate with mysterious visitors. As the team studies their language, she must decide what to trust.";
            foreach (var density in new[] { "Comfortable", "Compact" })
            foreach (var theme in StudioAppearanceService.Themes)
            {
                vm.InterfaceDensity = density;
                vm.SelectedTheme = theme;
                content.Measure(new Size(1380, 860));
                content.Arrange(new Rect(0, 0, 1380, 860));
                content.UpdateLayout();
                if (directory is null) continue;
                var bitmap = new RenderTargetBitmap(1380, 860, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(directory, $"{theme.Replace(' ', '-')}-{density}.png"));
                encoder.Save(file);
            }
            vm.IsSettingsPanelOpen = true;
            content.Measure(new Size(1020, 680));
            content.Arrange(new Rect(0, 0, 1020, 680));
            content.UpdateLayout();
            if (directory is not null)
            {
                var settingsBitmap = new RenderTargetBitmap(1020, 680, 96, 96, PixelFormats.Pbgra32);
                settingsBitmap.Render(content);
                var settingsEncoder = new PngBitmapEncoder();
                settingsEncoder.Frames.Add(BitmapFrame.Create(settingsBitmap));
                using var file = File.Create(Path.Combine(directory, "Settings-minimum.png"));
                settingsEncoder.Save(file);
            }
            if (errors.Messages.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Messages));
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            // Never show the window or create/attach a native playback surface.
            window.Content = null;
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static PlaybackSnapshot Playing(string source, string title) => new(PlaybackState.Playing, source, title,
        TimeSpan.Zero, TimeSpan.FromHours(1), 68, false);
    private static IReadOnlyList<MediaTrack> Tracks(string video, string audio) =>
    [
        new(1, MediaTrackKind.Video, "Video 1", null, "hevc", video, true, false, true),
        new(2, MediaTrackKind.Audio, "Audio 2", "eng", audio, "7.1 • 48 kHz", true, false, true)
    ];

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { if (!string.IsNullOrWhiteSpace(message)) Messages.Add(message); }
        public override void WriteLine(string? message) => Write(message);
    }
    private sealed class SettingsDouble : ISettingsService
    {
        public AppSettings? Saved { get; private set; }
        public Task<AppSettings> LoadAsync(CancellationToken token = default)
        {
            var loaded = JsonSerializer.Deserialize<AppSettings>("{\"SchemaVersion\":4}")!;

            // Presentation tests exercise deterministic local artwork behavior.
            // TMDB networking/cache behavior has its own isolated test suite.
            loaded.OnlineArtworkEnabled = false;
            loaded.CacheOnlineArtwork = false;

            return Task.FromResult(loaded);
        }
        public Task SaveAsync(AppSettings settings, CancellationToken token = default)
        { Saved = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings)); return Task.CompletedTask; }
    }
    private sealed class ResumeDouble : IResumeStore
    {
        public Dictionary<string, ResumeEntry> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
        public TaskCompletionSource? LookupEntered { get; set; }
        public TaskCompletionSource? LookupGate { get; set; }
        public async Task<ResumeEntry?> GetAsync(string path, CancellationToken token = default)
        {
            LookupEntered?.TrySetResult();
            if (LookupGate is { } gate) await gate.Task.ConfigureAwait(false);
            return Entries.TryGetValue(path, out var entry) ? entry : null;
        }
        public Task UpsertAsync(ResumeEntry entry, CancellationToken token = default)
        {
            Entries[entry.Path] = entry;
            return Task.CompletedTask;
        }
        public Task RemoveAsync(string path, CancellationToken token = default)
        {
            Entries.Remove(path);
            return Task.CompletedTask;
        }
    }
    private sealed class DiscDouble : IDiscService
    {
        public Task<IReadOnlyList<DiscSource>> GetAvailableDiscsAsync(CancellationToken token = default) => Task.FromResult<IReadOnlyList<DiscSource>>([]);
    }
    private sealed class LoggerDouble : IAppLogger
    {
        public Task InfoAsync(string message, CancellationToken token = default) => Task.CompletedTask;
        public Task WarningAsync(string message, CancellationToken token = default) => Task.CompletedTask;
        public Task ErrorAsync(string message, Exception? exception = null, CancellationToken token = default) => Task.CompletedTask;
    }
}

// DispatchProxy keeps the double focused on presentation; unused playback methods
// have no native side effects and unexpected additions fail explicitly.
public class PlaybackDouble : DispatchProxy
{
    private EventHandler<PlaybackStateChangedEventArgs>? _changed;
    public PlaybackSnapshot Snapshot { get; private set; } = PlaybackSnapshot.Disconnected();
    public IReadOnlyList<MediaTrack> Tracks { get; set; } = [];
    public Task<IReadOnlyList<MediaTrack>>? NextTrackRead { get; set; }
    public Task? FileOpenBarrier { get; set; }
    public Exception? OpenFailure { get; set; }
    public string? LastPlaybackError { get; set; }
    public int DiscoveryCalls { get; private set; }
    public IReadOnlyList<BluRayTitle> TitlesToReturn { get; set; } = [];
    public bool LibMmbdAvailable { get; set; }
    public int BluRayOpens { get; private set; }
    public int BluRayTitleOpens { get; private set; }
    public int DvdOpens { get; private set; }
    public int DvdTitleOpens { get; private set; }
    public int FileOpens { get; private set; }
    public List<Uri> NetworkOpens { get; } = [];
    public List<(string? Path, bool Hardware)> EngineConfigurations { get; } = [];
    public bool IsInitialized { get; set; } = true;
    public Func<string?, PlaybackBackendStatus> Engines { get; set; } = _ => new(false, "Presentation tests");
    public int RelativeSeeks { get; private set; }
    public int Stops { get; private set; }
    public List<double> SeekPositions { get; } = [];
    public List<CancellationToken> SeekTokens { get; } = [];
    public TaskCompletionSource? SeekEntered { get; set; }
    public TaskCompletionSource? SeekGate { get; set; }
    public List<double> SubtitleLifts { get; } = [];
    public TaskCompletionSource? SubtitleLiftGate { get; set; }
    public Exception? SubtitleLiftFailure { get; set; }
    public void Publish(PlaybackSnapshot snapshot)
    {
        Snapshot = snapshot.State == PlaybackState.Faulted && snapshot.FailureDetail == null
            ? snapshot with { FailureDetail = LastPlaybackError } : snapshot;
        _changed?.Invoke(this, new(Snapshot));
    }
    /// <summary>Raises an event that was queued before the current snapshot was published.</summary>
    public void PublishStale(PlaybackSnapshot snapshot) => _changed?.Invoke(this, new(snapshot));
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "add_StateChanged": _changed += (EventHandler<PlaybackStateChangedEventArgs>)args![0]!; return null;
            case "remove_StateChanged": _changed -= (EventHandler<PlaybackStateChangedEventArgs>)args![0]!; return null;
            case "get_Snapshot": return Snapshot;
            case "get_IsInitialized": return IsInitialized;
            case "get_BackendDescription": return "Presentation test double";
            case "get_LastPlaybackError": return LastPlaybackError;
            case "get_DiscDecryptionProvider": return "Test double";
            case "IsMakeMkvLibMmbdAvailable": return LibMmbdAvailable;
            case "InitializeAsync": IsInitialized = true; return Task.CompletedTask;
            case "ConfigureEngineAsync": EngineConfigurations.Add(((string?)args![0], (bool)args[1]!)); return Task.CompletedTask;
            case "CheckEngineAsync": return Task.FromResult(Engines((string)args![0]!).Error);
            case "ProbeAsync": return Task.FromResult(Engines(EngineConfigurations.Count > 0 ? EngineConfigurations[^1].Path : null));
            case "GetTracksAsync":
                var pending = NextTrackRead;
                NextTrackRead = null;
                return pending ?? Task.FromResult(Tracks);
            case "GetChaptersAsync": return Task.FromResult<IReadOnlyList<MediaChapter>>([]);
            case "GetBluRayTitlesAsync": case "GetDvdTitlesAsync":
                DiscoveryCalls++; return Task.FromResult(TitlesToReturn);
            case "OpenNetworkAsync":
                NetworkOpens.Add((Uri)args![0]!);
                return OpenFailure is null ? Task.CompletedTask : Task.FromException(OpenFailure);
            case "SeekRelativeAsync": RelativeSeeks++; return Task.CompletedTask;
            case "StopAsync": Stops++; return Task.CompletedTask;
            case "OpenFileAsync": FileOpens++; return FileOpenBarrier ?? (OpenFailure is null ? Task.CompletedTask : Task.FromException(OpenFailure));
            case "OpenBluRayAsync":
                BluRayOpens++;
                if (OpenFailure is not null) return Task.FromException(OpenFailure);
                if (Snapshot.State == PlaybackState.Faulted) Snapshot = Snapshot with { FailureDetail = LastPlaybackError };
                return Task.CompletedTask;
            case "OpenBluRayTitleAsync": BluRayTitleOpens++; return OpenFailure is null ? Task.CompletedTask : Task.FromException(OpenFailure);
            case "OpenDvdAsync": DvdOpens++; return OpenFailure is null ? Task.CompletedTask : Task.FromException(OpenFailure);
            case "SetMutedAsync": return OpenFailure is null ? Task.CompletedTask : Task.FromException(OpenFailure);
            case "OpenDvdTitleAsync": DvdTitleOpens++; return OpenFailure is null ? Task.CompletedTask : Task.FromException(OpenFailure);
            case "SeekAbsoluteAsync":
                if (args is { Length: >= 1 } && args[0] is double pos) SeekPositions.Add(pos);
                if (args is { Length: >= 2 } && args[1] is CancellationToken seekToken) SeekTokens.Add(seekToken);
                SeekEntered?.TrySetResult();
                return SeekGate is { } gate ? gate.Task : Task.CompletedTask;
            case "SetSubtitleLiftAsync":
                SubtitleLifts.Add((double)args![0]!);
                return SubtitleLiftFailure is not null ? Task.FromException(SubtitleLiftFailure) : SubtitleLiftGate?.Task ?? Task.CompletedTask;
            case "DisposeAsync": return ValueTask.CompletedTask;
            default:
                if (method.ReturnType == typeof(Task)) return Task.CompletedTask;
                throw new NotSupportedException(method.Name);
        }
    }
}
