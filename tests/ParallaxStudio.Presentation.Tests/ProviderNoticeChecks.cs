using System.Text.RegularExpressions;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

/// <summary>
/// 1.0-dev.5.7: the protected-Blu-ray notice is nonblocking, appears only for Blu-ray attempts
/// whose protection the current build cannot handle, appears once per physical disc per
/// session, never claims readiness the build does not have, and opens the MakeMKV website
/// only from an explicit click. No disc, provider or browser is touched.
/// </summary>
internal static partial class ViewModelChecks
{
    private static readonly DiscSource UnprotectedDisc = new(@"U:\", "HOME_MOVIE", DiscKind.BluRay, true);
    private static readonly DiscSource ProtectedDiscA = new(@"P:\", "FILM_A", DiscKind.BluRay, true);
    private static readonly DiscSource ProtectedDiscB = new(@"Q:\", "FILM_B", DiscKind.BluRay, true);
    private static readonly DiscSource UnknownDisc = new(@"K:\", "ODD_DISC", DiscKind.BluRay, true);
    private static readonly DiscSource DvdDisc = new(@"D:\", "SOME_DVD", DiscKind.Dvd, true);

    public static async Task<int> RunProviderNoticeAsync()
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        var protection = new ProtectionDouble();
        protection.Discs[@"U:\"] = new(BluRayProtection.Unprotected, "a BDMV structure is present without an AACS directory", "bd:home-movie");
        protection.Discs[@"P:\"] = new(BluRayProtection.Protected, "an AACS directory is present", "bd:film-a");
        protection.Discs[@"Q:\"] = new(BluRayProtection.Protected, "an AACS directory is present", "bd:film-b");
        protection.Discs[@"K:\"] = new(BluRayProtection.Unknown, "BDMV\\index.bdmv is missing", null);

        var launched = new List<Uri>();
        var (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            // B13: unprotected Blu-ray, no provider, no KEYDB: opened and browsed, never blocked.
            protection.State = LibMmbdProviderState.Missing;
            await PlayDiscAsync(vm, backend, UnprotectedDisc);
            Check(backend.BluRayOpens == 1, "An unprotected Blu-ray must be opened without a provider or KEYDB.cfg");
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 0, "An unprotected Blu-ray must not raise the notice");
            Check(!vm.StatusText.Contains("KEYDB", StringComparison.OrdinalIgnoreCase), "KEYDB.cfg must not be presented as a requirement");
            var discoveries = backend.DiscoveryCalls;
            await BrowseAsync(vm, backend, UnprotectedDisc, discoveries);
            Check(backend.DiscoveryCalls == discoveries + 1, "Title browsing of an unprotected Blu-ray must be attempted");
            Check(!vm.IsProviderNoticeVisible, "Browsing an unprotected Blu-ray must not raise the notice");

            // B17: DVDs and local files never consult the provider or raise the notice.
            var inspections = protection.ProviderInspections;
            await PlayDiscAsync(vm, backend, DvdDisc);
            Check(backend.DvdOpens == 1 && !vm.IsProviderNoticeVisible, "A DVD must play without the notice");
            Check(protection.ProviderInspections == inspections, "A DVD must not require a provider inspection");
            await vm.OpenPathAsync(@"C:\presentation-fixture\Local Film.mkv");
            Check(!vm.IsProviderNoticeVisible && protection.ProviderInspections == inspections, "A local file must not raise the notice or inspect the provider");

            // B14 + B18 + B19 + B20: protected disc without a usable provider.
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(backend.BluRayOpens == 2, "A protected Blu-ray must still be attempted through the normal path");
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "The notice must appear for a protected disc without a provider");
            Check(vm.ProviderNoticeTitle == "Blu-ray playback may be limited", "Notice title");
            Check(vm.ProviderNoticeMessage == "A compatible LibMMBD provider was not detected. Protected Blu-ray discs may not play. Unprotected Blu-rays and other supported media remain available.", "Missing-provider wording");
            Check(vm.ProviderNoticeDetail.Contains("AACS", StringComparison.Ordinal), "The detail must explain the protection signal");
            Check(vm.StatusText.StartsWith("Blu-ray loading failed", StringComparison.Ordinal), "Failure must be reported through normal playback error handling");
            Check(MainViewModel.MakeMkvWebsiteUrl == "https://www.makemkv.com/" && vm.MakeMkvWebsite == MainViewModel.MakeMkvWebsiteUrl, "The link must point to the official MakeMKV website");
            Check(launched.Count == 0, "The browser must never open automatically");

            // B21: same disc again (title browser, title switch, replay) never re-raises it.
            await BrowseAsync(vm, backend, ProtectedDiscA, backend.DiscoveryCalls);
            Check(vm.ProviderNoticeShowCount == 1 && vm.IsProviderNoticeVisible, "Reopening the title browser must not re-raise the notice");
            inspections = protection.ProviderInspections;
            vm.PlayBluRayTitleCommand.Execute(vm.BluRayTitles.First());
            await WaitAsync(() => backend.BluRayTitleOpens == 1);
            await WaitAsync(() => !vm.StatusText.StartsWith("Switching", StringComparison.Ordinal));
            Check(vm.ProviderNoticeShowCount == 1, "A title change must not re-raise the notice");
            Check(protection.ProviderInspections == inspections, "A title change must not rescan the provider");

            // Dismissal hides it, and the same disc stays quiet for the session.
            vm.DismissProviderNoticeCommand.Execute(null);
            Check(!vm.IsProviderNoticeVisible, "Dismiss must hide the notice");
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A dismissed disc must not re-raise the notice in this session");
            Check(backend.BluRayOpens == 3, "Playback must still be attempted after dismissal");

            // A different physical disc may raise it again.
            await PlayDiscAsync(vm, backend, ProtectedDiscB);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 2, "A different disc must be able to raise a new notice");

            // B15: Unknown protection, provider present but unusable: attempted, notice with the reason.
            protection.State = LibMmbdProviderState.PresentButUnusable;
            await PlayDiscAsync(vm, backend, UnknownDisc);
            Check(backend.BluRayOpens == 5, "A Blu-ray of unknown protection must be attempted");
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 3, "Unknown protection without a usable provider may raise the notice");
            Check(vm.ProviderNoticeMessage.StartsWith("A LibMMBD provider was found but cannot be used (x86 (32-bit) DLL", StringComparison.Ordinal), "Unusable wording must carry the reason");
            Check(vm.ProviderNoticeDetail.Contains("could not be determined", StringComparison.Ordinal), "Unknown must not be presented as protected");

            // Leaving for a local file hides the Blu-ray notice.
            await vm.OpenPathAsync(@"C:\presentation-fixture\Local Film.mkv");
            Check(!vm.IsProviderNoticeVisible, "Opening a local file must hide the Blu-ray notice");

            // B11 (UI side): the link opens only from the explicit command.
            vm.OpenMakeMkvWebsiteCommand.Execute(null);
            Check(launched.Count == 1 && launched[0].AbsoluteUri == "https://www.makemkv.com/", "The link command must open the MakeMKV website once");
        }
        finally { await vm.ShutdownAsync(); }

        // B6/B19: a statically compatible provider in a build that cannot activate it is never "ready".
        protection.State = LibMmbdProviderState.StaticallyCompatible;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A restart resets suppression, and a compatible-but-inactive provider still raises the notice");
            Check(vm.ProviderNoticeMessage.Contains("passes static checks, but this Parallax Studio build cannot activate it", StringComparison.Ordinal), "Compatible-but-inactive wording");
            var readiness = new Regex(@"\bready\b", RegexOptions.IgnoreCase);
            Check(!readiness.IsMatch(vm.ProviderNoticeMessage) && !readiness.IsMatch(vm.StatusText), "A public build must not claim protected-Blu-ray readiness");
        }
        finally { await vm.ShutdownAsync(); }

        // B16: an active (development-staged) provider raises no notice for protected discs.
        protection.State = LibMmbdProviderState.Active;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            var statuses = new List<string>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.StatusText)) statuses.Add(vm.StatusText); };
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 0, "An active provider must not raise the notice");
            Check(statuses.Any(s => s.StartsWith("Protected Blu-ray provider active", StringComparison.Ordinal)), "An active provider must be reported as active");
            Check(backend.BluRayOpens == 1, "Playback must be attempted with an active provider");
        }
        finally { await vm.ShutdownAsync(); }

        Check(launched.Count == 1, "No other browser launch may occur");
        return passed;
    }

    private static (MainViewModel Vm, PlaybackDouble Backend) NewNoticeViewModel(ProtectionDouble protection, List<Uri> launched)
    {
        var playback = System.Reflection.DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var backend = (PlaybackDouble)(object)playback;
        backend.TitlesToReturn =
        [
            new BluRayTitle(0, false, TimeSpan.FromMinutes(111), ChapterCount: 16, Playlist: "00004.mpls", Name: "Feature", IsLikelyMainFeature: true),
            new BluRayTitle(1, false, TimeSpan.FromMinutes(20), Playlist: "00010.mpls", Name: "Extra")
        ];
        var vm = new MainViewModel(playback, new SettingsDouble(), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), protection)
        {
            ExternalLinkLauncher = launched.Add
        };
        return (vm, backend);
    }

    // A stopped snapshot lets the open flow finish immediately through normal error handling.
    private static async Task PlayDiscAsync(MainViewModel vm, PlaybackDouble backend, DiscSource disc)
    {
        var opens = backend.BluRayOpens + backend.DvdOpens;
        backend.Publish(Playing($"{disc.KindLabel} disc • {disc.DriveRoot}", disc.DisplayName) with { State = PlaybackState.Stopped });
        vm.PlayDiscCommand.Execute(disc);
        await WaitAsync(() => backend.BluRayOpens + backend.DvdOpens > opens);
        await WaitAsync(() => vm.StatusText.Contains("loading failed", StringComparison.Ordinal));
    }

    private static async Task BrowseAsync(MainViewModel vm, PlaybackDouble backend, DiscSource disc, int discoveriesBefore)
    {
        vm.BrowseDiscTitlesCommand.Execute(disc);
        await WaitAsync(() => !vm.IsBluRayTitleDiscoveryBusy && (backend.DiscoveryCalls > discoveriesBefore || vm.BluRayTitles.Count > 0));
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for the view model (a blocking dialog would also end here).");
            await Task.Delay(20);
        }
    }

    private sealed class ProtectionDouble : IBluRayProtectionService
    {
        public LibMmbdProviderState State { get; set; } = LibMmbdProviderState.Missing;
        public Dictionary<string, BluRayProtectionReport> Discs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ProviderInspections { get; private set; }

        public LibMmbdProviderReport InspectProvider()
        {
            ProviderInspections++;
            const string provider = @"C:\Program Files (x86)\MakeMKV\libmmbd64.dll";
            return State switch
            {
                LibMmbdProviderState.Missing => new(State, null, null, [provider], ["no libmmbd64.dll candidate exists"], []),
                LibMmbdProviderState.PresentButUnusable => new(State, provider, null, [provider], ["x86 (32-bit) DLL; the x64 libmmbd64.dll is required"], []),
                _ => new(State, provider, @"C:\Program Files (x86)\MakeMKV\makemkvcon64.exe", [provider], [], [])
            };
        }

        public BluRayProtectionReport ClassifyDisc(DiscSource disc) =>
            Discs.TryGetValue(disc.DriveRoot, out var report) ? report : new(BluRayProtection.Unknown, "test default", null);
    }
}
