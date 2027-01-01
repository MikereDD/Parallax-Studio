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

        // PX-516: the accepted libmpv has its own libdvdcss, so no message may ask for a separate file.
        foreach (var error in new[] { "libdvdcss error: css authentication failed", "the disc is encrypted" })
        {
            var shown = MainViewModel.FormatDvdFailure(error);
            Check(shown.StartsWith("This DVD appears to be protected and could not be opened.", StringComparison.Ordinal), $"Protected DVD wording: {shown}");
            Check(!Regex.IsMatch(shown, @"\.dll|libdvdcss|app output|install|download", RegexOptions.IgnoreCase), $"No library is asked for: {shown}");
        }

        // B6/B19: an installed provider that is not staged is never "ready", and never ruled out either (F1).
        protection.State = LibMmbdProviderState.StaticallyCompatible;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A restart resets suppression, and a compatible-but-inactive provider still raises the notice");
            Check(vm.ProviderNoticeMessage.Contains("is not confirmed yet", StringComparison.Ordinal), "Installed-but-not-staged wording");
            Check(vm.ProviderNoticeMessage.StartsWith("A MakeMKV LibMMBD provider is installed. Whether this disc can use it is not confirmed yet.", StringComparison.Ordinal), "The notice must separate installed from staged");
            Check(vm.ProviderNoticeDetail.Contains("closes by itself once playback is confirmed", StringComparison.Ordinal), "The notice must say how it ends");
            var readiness = new Regex(@"\bready\b", RegexOptions.IgnoreCase);
            Check(!readiness.IsMatch(vm.ProviderNoticeMessage) && !readiness.IsMatch(vm.StatusText), "A public build must not claim protected-Blu-ray readiness");
        }
        finally { await vm.ShutdownAsync(); }

        // B16: a provider beside the application raises no notice for protected discs.
        protection.State = LibMmbdProviderState.Staged;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            var statuses = new List<string>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.StatusText)) statuses.Add(vm.StatusText); };
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 0, "A staged provider must not raise the notice");
            Check(statuses.Any(s => s.StartsWith("Blu-ray provider found beside Parallax Studio", StringComparison.Ordinal)), "A provider beside the application must be reported");
            Check(backend.BluRayOpens == 1, "Playback must be attempted with a staged provider");
        }
        finally { await vm.ShutdownAsync(); }


        // PX-B03: provider changes keep a visible notice truthful without raising it again;
        // a cached title-browser reopen re-inspects the provider without touching the drive.
        var launchedBeforeTransitions = launched.Count;
        protection.State = LibMmbdProviderState.Missing;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1 && vm.ProviderNoticeMessage.Contains("was not detected", StringComparison.Ordinal), "Missing raises the notice");

            protection.State = LibMmbdProviderState.PresentButUnusable;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeMessage.StartsWith("A LibMMBD provider was found but cannot be used", StringComparison.Ordinal), "Missing -> PresentButUnusable must update the visible notice");
            Check(vm.ProviderNoticeShowCount == 1, "An update is not a new notice");

            protection.State = LibMmbdProviderState.StaticallyCompatible;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeMessage.Contains("is not confirmed yet", StringComparison.Ordinal), "PresentButUnusable -> StaticallyCompatible must update the visible notice");

            protection.State = LibMmbdProviderState.Missing;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeMessage.Contains("was not detected", StringComparison.Ordinal), "A provider removed after earlier presence must update the visible notice");

            protection.State = LibMmbdProviderState.StaticallyCompatible;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            protection.State = LibMmbdProviderState.Staged;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(!vm.IsProviderNoticeVisible, "StaticallyCompatible -> Staged must clear the obsolete notice");
            Check(vm.ProviderNoticeShowCount == 1, "Updates and clearing never count as new notices");
        }
        finally { await vm.ShutdownAsync(); }

        protection.State = LibMmbdProviderState.Missing;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            protection.State = LibMmbdProviderState.Staged;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "Missing -> Staged must clear the obsolete notice");

            protection.State = LibMmbdProviderState.PresentButUnusable;
            await PlayDiscAsync(vm, backend, ProtectedDiscB);
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 2, "A new disc raises its own notice");
            protection.State = LibMmbdProviderState.Staged;
            await PlayDiscAsync(vm, backend, ProtectedDiscB);
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 2, "PresentButUnusable -> Staged must clear the obsolete notice");
        }
        finally { await vm.ShutdownAsync(); }

        // Cached title-browser reopen after a provider change.
        protection.State = LibMmbdProviderState.Missing;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await BrowseAsync(vm, backend, ProtectedDiscA, backend.DiscoveryCalls);
            Check(vm.IsProviderNoticeVisible && vm.BluRayTitles.Count > 0, "The first browse discovers titles and raises the notice");
            var discoveries = backend.DiscoveryCalls;
            var classifications = protection.Classifications;
            var inspections = protection.ProviderInspections;

            protection.State = LibMmbdProviderState.StaticallyCompatible;
            await BrowseAsync(vm, backend, ProtectedDiscA, discoveries);
            Check(protection.ProviderInspections == inspections + 1, "A cached browser reopen must re-inspect the provider");
            // Title metadata is refreshed through the playback service's per-disc cache (unchanged
            // behaviour); the protection check must reuse the earlier classification, not reread the disc.
            Check(protection.Classifications == classifications, "A cached browser reopen must not reclassify (touch) the disc");
            Check(vm.IsProviderNoticeVisible && vm.ProviderNoticeMessage.Contains("is not confirmed yet", StringComparison.Ordinal) && vm.ProviderNoticeShowCount == 1,
                "A cached browser reopen must update the visible notice without raising it again");

            protection.State = LibMmbdProviderState.Staged;
            await BrowseAsync(vm, backend, ProtectedDiscA, discoveries);
            Check(!vm.IsProviderNoticeVisible && vm.BluRayTitles.Count > 0, "A cached browser reopen after the provider is staged must clear the notice and keep the titles");
        }
        finally { await vm.ShutdownAsync(); }

        // A dismissed notice stays dismissed for that disc, whatever the provider does.
        protection.State = LibMmbdProviderState.Missing;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await BrowseAsync(vm, backend, ProtectedDiscA, backend.DiscoveryCalls);
            vm.DismissProviderNoticeCommand.Execute(null);
            protection.State = LibMmbdProviderState.StaticallyCompatible;
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            Check(!vm.IsProviderNoticeVisible, "A dismissed notice must not return after a provider change");
            protection.State = LibMmbdProviderState.PresentButUnusable;
            await BrowseAsync(vm, backend, ProtectedDiscA, backend.DiscoveryCalls);
            Check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A dismissed notice must not return on a cached browser reopen");
        }
        finally { await vm.ShutdownAsync(); }

        await RunRuntimeNoticeAsync(protection, launched, Check);

        Check(launched.Count == launchedBeforeTransitions, "Provider transitions must never open the browser");
        Check(launched.Count == 1, "No other browser launch may occur");
        return passed;
    }

    // SUP-3 (1.0-dev.5.8): the notice follows runtime evidence for this disc and load only.
    private static async Task RunRuntimeNoticeAsync(ProtectionDouble protection, List<Uri> launched, Action<bool, string> check)
    {
        const string keyA = "bd:film-a";
        var load = 0L;
        PlaybackSnapshot Observed(DiscSource disc, BluRayRuntimeState state, string? key, long id, PlaybackState playback = PlaybackState.Playing) =>
            Playing($"{disc.KindLabel} disc • {disc.DriveRoot}", disc.DisplayName) with { State = playback, BluRayRuntime = new(state, id, key) };

        // A visible notice is cleared by confirmed playback of that disc, and by nothing less.
        protection.State = LibMmbdProviderState.StaticallyCompatible;
        var (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "Control: a provider that is not staged raises the notice");
            foreach (var state in new[] { BluRayRuntimeState.NotObserved, BluRayRuntimeState.ProviderLoaded, BluRayRuntimeState.PlaybackErrors, BluRayRuntimeState.LoadFailed })
            {
                backend.Publish(Observed(ProtectedDiscA, state, keyA, ++load));
                check(vm.IsProviderNoticeVisible, $"{state} must not clear the notice");
            }

            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, "bd:film-b", ++load));
            check(vm.IsProviderNoticeVisible, "Confirmation of another disc must not clear the notice");
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, null, ++load));
            check(vm.IsProviderNoticeVisible, "Confirmation without a disc identity must not clear the notice");

            var stale = Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, keyA, ++load);
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.NotObserved, keyA, ++load, PlaybackState.Loading));
            backend.PublishStale(stale);
            check(vm.IsProviderNoticeVisible, "A stale confirmation from an earlier load must not clear the notice");

            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, keyA, ++load));
            check(!vm.IsProviderNoticeVisible, "Confirmed playback of this disc must clear the notice");

            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackErrors, keyA, load));
            check(!vm.IsProviderNoticeVisible, "Later errors use normal error reporting and do not bring the notice back");
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A cleared notice must not be raised again for that disc in this session");
            await PlayDiscAsync(vm, backend, ProtectedDiscB);
            check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 2, "Confirmation of one disc must not suppress the notice for another");
        }
        finally { await vm.ShutdownAsync(); }

        // F1: no static state may be reported as a verdict on playback, and a visible notice
        // follows the attempt: installed or missing, then loaded, or failed.
        var verdict = new Regex(@"cannot activate|can't activate|will not play|cannot play|not supported|does not work", RegexOptions.IgnoreCase);
        var promise = new Regex(@"\bready\b|\bwill play\b|\bwill work\b|\bsystem\b", RegexOptions.IgnoreCase);
        foreach (var (state, failure) in new[]
        {
            (LibMmbdProviderState.Missing, "No compatible LibMMBD provider was detected"),
            (LibMmbdProviderState.PresentButUnusable, "cannot be used (x86 (32-bit) DLL"),
            (LibMmbdProviderState.StaticallyCompatible, "provider is installed, but this attempt did not succeed")
        })
        {
            protection.State = state;
            (vm, backend) = NewNoticeViewModel(protection, launched);
            try
            {
                await PlayDiscAsync(vm, backend, ProtectedDiscA);
                var initial = vm.ProviderNoticeMessage;
                check(vm.IsProviderNoticeVisible && initial.Contains("may not play", StringComparison.Ordinal), $"{state}: the first notice is a possibility");
                check(!verdict.IsMatch(initial) && !promise.IsMatch(initial), $"{state}: neither a verdict nor a promise: {initial}");

                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.ProviderLoaded, "bd:film-b", ++load));
                check(vm.ProviderNoticeMessage == initial, $"{state}: a provider loaded for another disc changes nothing");
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.ProviderLoaded, keyA, ++load));
                check(vm.IsProviderNoticeVisible && vm.ProviderNoticeMessage.StartsWith("A LibMMBD provider is loaded for this disc.", StringComparison.Ordinal) && vm.ProviderNoticeMessage.Contains("not confirmed yet", StringComparison.Ordinal),
                    $"{state}: a loaded provider updates the notice without confirming playback: {vm.ProviderNoticeMessage}");
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, keyA, load));
                check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, $"{state}: confirmed playback closes the notice, whatever the static state said");
            }
            finally { await vm.ShutdownAsync(); }

            (vm, backend) = NewNoticeViewModel(protection, launched);
            try
            {
                await PlayDiscAsync(vm, backend, ProtectedDiscA);
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, ++load, PlaybackState.Faulted));
                check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, $"{state}: a failed attempt keeps the one notice");
                check(vm.ProviderNoticeMessage.StartsWith("This Blu-ray could not be opened.", StringComparison.Ordinal) && vm.ProviderNoticeMessage.Contains(failure, StringComparison.Ordinal), $"{state}: a failed attempt is reported as such: {vm.ProviderNoticeMessage}");
                check(!vm.ProviderNoticeDetail.Contains("closes by itself", StringComparison.Ordinal), $"{state}: after a failure the notice does not announce a confirmation");

                vm.DismissProviderNoticeCommand.Execute(null);
                await PlayDiscAsync(vm, backend, ProtectedDiscA);
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, ++load, PlaybackState.Faulted));
                check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, $"{state}: a dismissed notice does not return on a same-disc retry");
            }
            finally { await vm.ShutdownAsync(); }
        }

        protection.State = LibMmbdProviderState.StaticallyCompatible;

        // Incomplete evidence never closes a notice; a confirmation observed before it still does.
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.NotObserved, keyA, ++load) with { BluRayRuntime = new(BluRayRuntimeState.NotObserved, load, keyA) { EvidenceIncomplete = true } });
            check(vm.IsProviderNoticeVisible, "Incomplete evidence must not close the notice");
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, keyA, ++load) with { BluRayRuntime = new(BluRayRuntimeState.PlaybackConfirmed, load, keyA) { EvidenceIncomplete = true } });
            check(!vm.IsProviderNoticeVisible, "A confirmation reached with complete evidence stands");
        }
        finally { await vm.ShutdownAsync(); }

        // A restart forgets the confirmation.
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "Confirmation must not survive a restart");
        }
        finally { await vm.ShutdownAsync(); }

        // A staged provider raises nothing in advance; a disc that fails to open raises one notice.
        foreach (var differs in new[] { false, true })
        {
            protection.State = LibMmbdProviderState.Staged;
            protection.StagedDiffers = differs;
            (vm, backend) = NewNoticeViewModel(protection, launched);
            try
            {
                await PlayDiscAsync(vm, backend, ProtectedDiscA);
                foreach (var state in new[] { BluRayRuntimeState.NotObserved, BluRayRuntimeState.ProviderLoaded, BluRayRuntimeState.PlaybackErrors })
                {
                    backend.Publish(Observed(ProtectedDiscA, state, keyA, ++load));
                    check(!vm.IsProviderNoticeVisible, $"A staged provider must not raise the notice for {state} (differs: {differs})");
                }

                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, "bd:film-b", ++load, PlaybackState.Faulted));
                check(!vm.IsProviderNoticeVisible, "A failure of another disc must not raise this disc's notice");
                // IRV-17: genuine event loss leaves NotObserved + EvidenceIncomplete=true and must not raise the staged notice.
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.NotObserved, keyA, ++load, PlaybackState.Faulted) with
                {
                    BluRayRuntime = new(BluRayRuntimeState.NotObserved, load, keyA) { EvidenceIncomplete = true }
                });
                check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 0,
                    $"NotObserved with incomplete evidence must not raise the staged provider notice (differs: {differs})");
                // R4R-O1: LoadFailed with EvidenceIncomplete=true (R3-D1 split-drain output) must still raise the staged notice.
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, ++load, PlaybackState.Faulted) with
                {
                    BluRayRuntime = new(BluRayRuntimeState.LoadFailed, load, keyA) { EvidenceIncomplete = true }
                });
                check(vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A staged provider whose disc does not open raises the notice once even with incomplete log evidence");
                check(vm.ProviderNoticeMessage.Contains("could not be opened", StringComparison.Ordinal) && !vm.ProviderNoticeMessage.Contains("cannot activate", StringComparison.Ordinal), "The failure wording must describe the failure");
                check(!Regex.IsMatch(vm.ProviderNoticeMessage + vm.ProviderNoticeDetail, "rebuild|restage|reinstall|update MakeMKV|build\\.ps1", RegexOptions.IgnoreCase), "No recovery action may be recommended by default");
                check(vm.ProviderNoticeDetail.Contains("differs from the installed MakeMKV version", StringComparison.Ordinal) == differs, "A version difference is mentioned only when there is one");
                check(!differs || vm.ProviderNoticeDetail.Contains("not a confirmed cause", StringComparison.Ordinal), "A version difference must be presented as diagnostic information");

                vm.DismissProviderNoticeCommand.Execute(null);
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, load, PlaybackState.Faulted) with { Volume = 41 });
                await PlayDiscAsync(vm, backend, ProtectedDiscA);
                backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, ++load, PlaybackState.Faulted));
                check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 1, "A dismissed failure notice must stay dismissed for that disc");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // Once the disc has played, a later title that fails is not blamed on the provider.
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.PlaybackConfirmed, keyA, ++load));
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, ++load, PlaybackState.Faulted));
            check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 0, "A failed title after confirmed playback must not raise the provider notice");
        }
        finally { await vm.ShutdownAsync(); }

        // R1-D1: a failure whose cause is not attributed gets the generic message, for the main
        // feature and for a title; an attributed cause is still explained.
        const string unknownCause = "Blu-ray loading failed. Open the Parallax Studio log for details.";
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            check(vm.StatusText == unknownCause, $"A failed disc without an attributed cause must point to the log, got: {vm.StatusText}");
            await BrowseAsync(vm, backend, ProtectedDiscA, backend.DiscoveryCalls);
            vm.PlayBluRayTitleCommand.Execute(vm.BluRayTitles[1]);
            await WaitAsync(() => backend.BluRayTitleOpens == 1 && !vm.StatusText.StartsWith("Switching", StringComparison.Ordinal));
            check(vm.StatusText == unknownCause, $"A failed title without an attributed cause must point to the log, got: {vm.StatusText}");
            backend.LastPlaybackError = "no matching processing key";
            vm.PlayDiscCommand.Execute(ProtectedDiscB);
            await WaitAsync(() => vm.StatusText.Contains("KEYDB.cfg", StringComparison.Ordinal));
            check(vm.StatusText == "Protected Blu-ray could not be opened: KEYDB.cfg has no matching processing key for this disc.", "An attributed cause must still be explained");
        }
        finally { await vm.ShutdownAsync(); }

        // Unprotected discs, and discs without a staged provider, never get the staged-failure notice.
        protection.StagedDiffers = false;
        (vm, backend) = NewNoticeViewModel(protection, launched);
        try
        {
            await PlayDiscAsync(vm, backend, UnprotectedDisc);
            backend.Publish(Observed(UnprotectedDisc, BluRayRuntimeState.LoadFailed, "bd:home-movie", ++load, PlaybackState.Faulted));
            check(!vm.IsProviderNoticeVisible && vm.ProviderNoticeShowCount == 0, "An unprotected disc that fails to open must not blame the provider");
            await PlayDiscAsync(vm, backend, ProtectedDiscA);
            await vm.OpenPathAsync(@"C:\presentation-fixture\Local Film.mkv");
            backend.Publish(Observed(ProtectedDiscA, BluRayRuntimeState.LoadFailed, keyA, ++load, PlaybackState.Faulted));
            check(!vm.IsProviderNoticeVisible, "A late failure after leaving the disc must not raise the notice");
        }
        finally { await vm.ShutdownAsync(); }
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
            ExternalLinkLauncher = launched.Add,
            OnlineArtworkEnabled = false
        };
        return (vm, backend);
    }

    // A faulted snapshot lets the open flow finish immediately through normal error handling.
    private static async Task PlayDiscAsync(MainViewModel vm, PlaybackDouble backend, DiscSource disc)
    {
        var opens = backend.BluRayOpens + backend.DvdOpens;
        backend.Publish(Playing($"{disc.KindLabel} disc • {disc.DriveRoot}", disc.DisplayName) with { State = PlaybackState.Faulted });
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
        public bool StagedDiffers { get; set; }
        public int ProviderInspections { get; private set; }
        public int Classifications { get; private set; }

        public LibMmbdProviderReport InspectProvider()
        {
            ProviderInspections++;
            const string provider = @"C:\Program Files (x86)\MakeMKV\libmmbd64.dll";
            return State switch
            {
                LibMmbdProviderState.Missing => new(State, null, null, [provider], ["no libmmbd64.dll candidate exists"], []),
                LibMmbdProviderState.PresentButUnusable => new(State, provider, null, [provider], ["x86 (32-bit) DLL; the x64 libmmbd64.dll is required"], []),
                _ => new(State, provider, @"C:\Program Files (x86)\MakeMKV\makemkvcon64.exe", [provider], [], [])
                {
                    StagedDiffersFromInstalled = State == LibMmbdProviderState.Staged && StagedDiffers
                }
            };
        }

        public BluRayProtectionReport ClassifyDisc(DiscSource disc)
        {
            Classifications++;
            return Discs.TryGetValue(disc.DriveRoot, out var report) ? report : new(BluRayProtection.Unknown, "test default", null);
        }
    }
}
