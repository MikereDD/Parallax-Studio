using System.Diagnostics;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Discs;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// SUP-3 review findings F2, F3 and R1-D1. The real MpvPlaybackService, poll loop, event translation
/// and runtime observer run against <see cref="FakeMpv"/>; only libmpv, the disc and the
/// loaded-module result are synthetic.
/// </summary>
internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] PlaybackAttributionChecks =>
    [
        ("PX-512: a subtitle lift restores exactly the position it found", SubtitleLiftAsync),
        ("PX-512: the picture shape belongs to the media that is shown", PictureShapeAsync),
        ("wiring: F2 a queued start and load of the previous disc is not the new disc", () => StaleLoadAsync(sameDisc: false)),
        ("wiring: F2 the same holds when the same disc is reopened", () => StaleLoadAsync(sameDisc: true)),
        ("wiring: F2 a queued failure of the previous disc does not fail the new disc", () => StaleFailureAsync(sameDisc: false)),
        ("wiring: F2 the same holds for a same-disc retry", () => StaleFailureAsync(sameDisc: true)),
        ("wiring: F2 both loads in one drain resolve to the new disc", CoalescedReplacementAsync),
        ("wiring: F2 a failed load and its late log lines in one drain are not blamed on the new disc", CoalescedFailureAsync),
        ("wiring: F2 stop, then late events of the stopped load, then a new load", StopThenLoadAsync),
        ("wiring: F2 a provider result requested for the previous load is dropped", StaleProviderResultAsync),
        ("wiring: a failed open of the current disc is still reported", CurrentFailureAsync),
        ("wiring: an untagged warning after a clean load makes evidence incomplete", CurrentErrorAsync),
        ("wiring: ordinary playback after replacing a playing disc is confirmed", OrdinaryConfirmationAsync),
        ("wiring: F3 an overflow before the threshold prevents confirmation until a fresh load", OverflowBeforeAsync),
        ("wiring: F3 an overflow while the threshold check is pending prevents confirmation", OverflowDuringCheckAsync),
        ("wiring: F3 an overflow after confirmation keeps the observation and marks it", OverflowAfterAsync),
        ("wiring: a libmpv without entry ids still plays but confirms nothing", NoEntryIdsAsync),
        ("wiring: F3 an overflow during loading does not stop playback from being shown", OverflowWhileLoadingAsync),
        ("wiring: R1-D1 an earlier error in the drain that crosses to another disc is not its cause", () => AmbiguousErrorThenPlaysAsync(sameDisc: false)),
        ("wiring: R1-D1 the same holds when the same disc is reopened", () => AmbiguousErrorThenPlaysAsync(sameDisc: true)),
        ("wiring: R1-D1 another disc that fails without a reason gets no earlier reason", () => AmbiguousErrorThenFailsAsync(sameDisc: false)),
        ("wiring: R1-D1 the same holds for a same-disc retry", () => AmbiguousErrorThenFailsAsync(sameDisc: true)),
        ("wiring: R1-D1 a replacement that fails with its own error reports exactly that", OwnErrorAfterEarlierFailureAsync),
        ("wiring: R1-D1 a line logged after the end event of the earlier file is not blamed on the next", LineAfterEndEventAsync),
        ("wiring: R1-D1 an error drained before a new open is not assigned after it", ErrorDrainedBeforeOpenAsync),
        ("wiring: R1-D1 an error that arrives while a new open is being prepared is cleared by it", ErrorWhileOpeningAsync),
        ("wiring: R1-D1 opening a file clears the error of the disc before", OpenFileClearsErrorAsync),
        ("wiring: R1-D1 stop clears the error, and an immediate retry does not get it back", StopThenRetryAsync),
        ("wiring: R1-D1 three rapid requests: only the last one's own error counts", RapidReplacementErrorsAsync),
        ("wiring: R1-D1 lost history is never a cause and does not make an earlier error one", LostHistoryIsNoCauseAsync),
        ("wiring: R1-D1 without entry ids a failure is shown without a specific cause", NoEntryIdsNoCauseAsync),
        ("wiring: R1-D1 a request libmpv refuses does not inherit errors of the file before", RefusedRequestAsync),
        ("wiring: R3 file to disc late diagnostics after empty drains", LateFileErrorAsync),
        ("wiring: a failed title verification keeps its own cause", TitleVerificationCauseAsync),
        ("wiring: a new DVD open clears the error of the DVD host before", DvdOpenClearsErrorAsync)
    ];

    private static bool Incomplete(BluRayRuntimeObservation observation) => observation.EvidenceIncomplete;

    private sealed class WiringRig : IAsyncDisposable
    {
        private readonly ProtectionFixture _a = new(("BDMV/index.bdmv", "INDX-A"), ("BDMV/MovieObject.bdmv", "A"), ("BDMV/PLAYLIST/00000.mpls", "A"), ("AACS/Unit_Key_RO.inf", "k"));
        private readonly ProtectionFixture _b = new(("BDMV/index.bdmv", "INDX-B"), ("BDMV/MovieObject.bdmv", "B"), ("BDMV/PLAYLIST/00000.mpls", "B"), ("AACS/Unit_Key_RO.inf", "k"));
        private int _checks;

        private WiringRig()
        {
            Service = new MpvPlaybackService(Log, Mpv.Library, () =>
            {
                var number = Interlocked.Increment(ref _checks);
                if (number == BlockCheck) { CheckEntered.Set(); Release.Wait(TimeSpan.FromSeconds(10)); }
                return new LoadedProviderModule(true, "synthetic verified module");
            });
            KeyA = Service.EstablishDiscIdentity(_a.Disc);
            KeyB = Service.EstablishDiscIdentity(_b.Disc);
            Check(KeyA != KeyB, "The two synthetic discs must have different identities");
        }

        public FakeMpv Mpv { get; } = new();
        public TestLogger Log { get; } = new();
        public MpvPlaybackService Service { get; }
        public string KeyA { get; }
        public string KeyB { get; }
        public int BlockCheck { get; set; } = -1;
        public ManualResetEventSlim CheckEntered { get; } = new();
        public ManualResetEventSlim Release { get; } = new();
        public BluRayRuntimeObservation Runtime => Service.Snapshot.BluRayRuntime;

        public static async Task<WiringRig> CreateAsync()
        {
            var rig = new WiringRig();
            await rig.Service.InitializeAsync(1);
            return rig;
        }

        public async Task<long> OpenAsync(bool second = false)
        {
            await Service.OpenBluRayAsync(second ? _b.Disc : _a.Disc);
            return Mpv.LastEntry;
        }

        public Task OpenTitleAsync(int index) => Service.OpenBluRayTitleAsync(_a.Disc, index);

        /// <summary>Opens, starts and loads normally, then waits for the provider observation.</summary>
        public async Task<long> LoadAsync(bool second = false)
        {
            var entry = await OpenAsync(second);
            Mpv.Start(entry);
            Mpv.Loaded();
            await UntilAsync(() => Runtime.State == BluRayRuntimeState.ProviderLoaded, "ProviderLoaded");
            return entry;
        }

        public async Task UntilAsync(Func<bool> condition, string what, double seconds = 5)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.Elapsed.TotalSeconds > seconds) throw new TimeoutException($"Timed out waiting for {what}; runtime {Runtime}, playback {Service.Snapshot.State}");
                await Task.Delay(20);
            }
        }

        public void Expect(BluRayRuntimeState state, string? key, string why) =>
            Check(Runtime.State == state && Runtime.DiscKey == key, $"{why}: expected {state} for {key}, got {Runtime}");

        public async ValueTask DisposeAsync()
        {
            Release.Set();
            await Service.DisposeAsync();
            Mpv.Dispose();
            _a.Dispose();
            _b.Dispose();
        }
    }

    private static async Task SubtitleLiftAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.Properties["sub-pos"] = "92.500000"; // not the default: whatever was there must come back
        string Sent() => string.Join(" ", rig.Mpv.Calls.Where(call => call.StartsWith("set sub-pos", StringComparison.Ordinal)));
        await rig.Service.SetSubtitleLiftAsync(0);
        Check(Sent() == "", "Nothing to restore, nothing sent");
        await rig.Service.SetSubtitleLiftAsync(12);
        rig.Mpv.Properties["sub-pos"] = "80.500000";
        await rig.Service.SetSubtitleLiftAsync(20);
        rig.Mpv.Properties["sub-pos"] = "72.500000";
        await rig.LoadAsync();
        await rig.Service.SetSubtitleLiftAsync(0);
        await rig.Service.SetSubtitleLiftAsync(0);
        Check(Sent() == "set sub-pos=80.5 set sub-pos=72.5 set sub-pos=92.500000", $"Each lift starts from the original position, also across media: {Sent()}");
        rig.Mpv.Properties["sub-pos"] = "unreadable";
        await rig.Service.SetSubtitleLiftAsync(12);
        Check(Sent().EndsWith("92.500000", StringComparison.Ordinal) && rig.Service.Snapshot.State != PlaybackState.Faulted, "An unreadable position is left alone and playback is unaffected");
    }

    private static async Task PictureShapeAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        (rig.Mpv.Properties["video-params/dw"], rig.Mpv.Properties["video-params/dh"], rig.Mpv.Properties["video-params/rotate"]) = ("1280", "720", "90");
        await rig.LoadAsync();
        await rig.UntilAsync(() => rig.Service.Snapshot.DisplayAspect == 0.5625, "the shape of a rotated picture");
        await rig.OpenAsync(second: true);
        Check(rig.Service.Snapshot is { State: PlaybackState.Loading, DisplayAspect: 0 }, "While the next one loads, the previous shape is not its shape");
    }

    private static async Task StaleLoadAsync(bool sameDisc)
    {
        await using var rig = await WiringRig.CreateAsync();
        var key = sameDisc ? rig.KeyA : rig.KeyB;
        rig.Mpv.Hold = true;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.Loaded();
        var second = await rig.OpenAsync(second: !sameDisc);
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(4);
        rig.Expect(BluRayRuntimeState.NotObserved, key, "Before the new load has started");
        Check(rig.Service.Snapshot.State == PlaybackState.Loading, $"The new load must still be loading, got {rig.Service.Snapshot.State}");

        rig.Mpv.EndStopped(first);
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.ProviderLoaded, "the new load");
        rig.Expect(BluRayRuntimeState.ProviderLoaded, key, "The new load");
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, "The new load must play");
    }

    private static async Task StaleFailureAsync(bool sameDisc)
    {
        await using var rig = await WiringRig.CreateAsync();
        var key = sameDisc ? rig.KeyA : rig.KeyB;
        rig.Mpv.Hold = true;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.EndFailed(first);
        var second = await rig.OpenAsync(second: !sameDisc);
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(4);
        rig.Expect(BluRayRuntimeState.NotObserved, key, "Before the new load has started");
        Check(rig.Service.Snapshot.State == PlaybackState.Loading, $"An earlier failure must not fault the new load, got {rig.Service.Snapshot.State}");
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.ProviderLoaded, "the new load");
        rig.Expect(BluRayRuntimeState.ProviderLoaded, key, "The new load");
    }

    private static async Task CoalescedReplacementAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.Hold = true;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.Loaded();
        var second = await rig.OpenAsync(second: true);
        rig.Mpv.EndStopped(first);
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        rig.Mpv.Hold = false;
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.ProviderLoaded, "the new load");
        rig.Expect(BluRayRuntimeState.ProviderLoaded, rig.KeyB, "One drain with both loads");
        Check(!Incomplete(rig.Runtime), "A clean replacement is not ambiguous");
    }

    private static async Task CoalescedFailureAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.Hold = true;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.EndFailed(first);
        rig.Mpv.Log("error", "bd", "AACS error: no matching processing key");
        var second = await rig.OpenAsync(second: true);
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(4);
        Check(rig.Runtime.State is not (BluRayRuntimeState.PlaybackErrors or BluRayRuntimeState.LoadFailed), $"The earlier error must not be attributed to the new disc, got {rig.Runtime}");
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, $"The new disc plays, got {rig.Service.Snapshot.State}");
        Check(Incomplete(rig.Runtime), "A log line that cannot be attributed leaves the evidence incomplete");
        await Task.Delay(TimeSpan.FromSeconds(11));
        Check(rig.Runtime.State != BluRayRuntimeState.PlaybackConfirmed, "Ambiguous evidence must never be confirmed");
    }

    private static async Task StopThenLoadAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.Hold = true;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.EndFailed(first);
        await rig.Service.StopAsync();
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Runtime.State == BluRayRuntimeState.NotObserved && rig.Runtime.DiscKey is null, $"After stop, got {rig.Runtime}");
        Check(rig.Service.Snapshot.State != PlaybackState.Faulted, "A late failure must not fault a stopped player");
        rig.Mpv.Log("error", "bd", "late line of the stopped load");
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Service.LastPlaybackError is null, $"An earlier file's error is not a cause for later playback, got {rig.Service.LastPlaybackError}");
        rig.Mpv.Hold = true;
        var second = await rig.OpenAsync(second: true);
        rig.Mpv.Hold = false;
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.ProviderLoaded, "the new load");
        rig.Expect(BluRayRuntimeState.ProviderLoaded, rig.KeyB, "A new load after stop");
    }

    private static async Task StaleProviderResultAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.BlockCheck = 1;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.Loaded();
        Check(rig.CheckEntered.Wait(TimeSpan.FromSeconds(5)), "The provider check of the first load must be running");
        var second = await rig.OpenAsync(second: true);
        rig.Release.Set();
        await rig.Mpv.DrainedAsync(3);
        rig.Expect(BluRayRuntimeState.NotObserved, rig.KeyB, "A result for the previous load");
        rig.Mpv.EndStopped(first);
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.ProviderLoaded, "the new load");
    }

    private static async Task CurrentFailureAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var entry = await rig.OpenAsync();
        rig.Mpv.Start(entry);
        rig.Mpv.EndFailed(entry);
        rig.Mpv.Log("error", "bd", "AACS encryption detected but cannot find libaacs.");
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.LoadFailed, "LoadFailed");
        rig.Expect(BluRayRuntimeState.LoadFailed, rig.KeyA, "A failed open");
        await rig.Mpv.DrainedAsync();
        Check(rig.Service.Snapshot.State is PlaybackState.Faulted or PlaybackState.Stopped && rig.Service.LastPlaybackError == EndFailure, $"The failure must be reported, got {rig.Service.LastPlaybackError}");
    }

    private static async Task CurrentErrorAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await rig.LoadAsync();
        await rig.Mpv.DrainedAsync();
        rig.Mpv.Log("warn", "bd", "Blu-ray read error, skipping unit.");
        await rig.UntilAsync(() => Incomplete(rig.Runtime), "incomplete warning evidence");
        Check(rig.Runtime.State != BluRayRuntimeState.PlaybackErrors, "An untagged warning cannot prove a current error");
    }

    private static async Task OrdinaryConfirmationAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var first = await rig.LoadAsync();
        var second = await rig.OpenAsync(second: true);
        rig.Mpv.EndStopped(first);
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        var watch = Stopwatch.StartNew();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.PlaybackConfirmed, "confirmation", 14);
        Check(watch.Elapsed.TotalSeconds >= 9.9, $"Confirmed too early, after {watch.Elapsed.TotalSeconds:0.0} s");
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, rig.KeyB, "Ordinary playback");
        Check(!Incomplete(rig.Runtime), "Ordinary evidence is complete");
    }

    private static async Task OverflowBeforeAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var entry = await rig.LoadAsync();
        await Task.Delay(3000);
        rig.Mpv.Overflow();
        await Task.Delay(9500);
        Check(rig.Runtime.State != BluRayRuntimeState.PlaybackConfirmed, "Lost history must not be confirmed");
        Check(rig.Runtime.State != BluRayRuntimeState.PlaybackErrors && Incomplete(rig.Runtime), $"Lost history is incomplete evidence, not an error: {rig.Runtime}");
        Check(rig.Service.Snapshot.State == PlaybackState.Playing && rig.Service.LastPlaybackError is null, "Playback itself continues without a reported error");
        var retry = await rig.OpenAsync();
        rig.Mpv.EndStopped(entry);
        rig.Mpv.Start(retry);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.PlaybackConfirmed, "a fresh load of the same disc", 14);
        Check(!Incomplete(rig.Runtime), "The fresh load has complete evidence");
    }

    private static async Task OverflowDuringCheckAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.BlockCheck = 2;
        await rig.LoadAsync();
        Check(rig.CheckEntered.Wait(TimeSpan.FromSeconds(14)), "The threshold check must start");
        rig.Mpv.Overflow();
        rig.Release.Set();
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Runtime.State != BluRayRuntimeState.PlaybackConfirmed && Incomplete(rig.Runtime), $"An overflow before the result is applied must win: {rig.Runtime}");
    }

    private static async Task OverflowAfterAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await rig.LoadAsync();
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.PlaybackConfirmed, "confirmation", 14);
        rig.Mpv.Overflow();
        await rig.Mpv.DrainedAsync(3);
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, rig.KeyA, "What was observed stays observed");
        Check(Incomplete(rig.Runtime), "Later evidence for this load must be marked incomplete");
        rig.Mpv.Log("fatal", "overflow", "log message buffer overflow: 9 messages skipped");
        await rig.Mpv.DrainedAsync(3);
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, rig.KeyA, "Dropped log messages are not an error either");
        Check(rig.Service.LastPlaybackError is null, "Dropped messages must not be reported as the cause of a failure");
    }

    private static async Task NoEntryIdsAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.ReportEntryIds = false;
        var entry = await rig.OpenAsync();
        rig.Mpv.Start(entry);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Playing, "Playing");
        await rig.Mpv.DrainedAsync(4);
        rig.Expect(BluRayRuntimeState.NotObserved, rig.KeyA, "Without a request id");
    }

    private static async Task OverflowWhileLoadingAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var entry = await rig.OpenAsync();
        rig.Mpv.Start(entry);
        rig.Mpv.Overflow();
        await rig.Mpv.DrainedAsync();
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Playing, "Playing");
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Runtime.State == BluRayRuntimeState.NotObserved && Incomplete(rig.Runtime), $"The load cannot be identified reliably: {rig.Runtime}");
    }

    // ----- R1-D1: LastPlaybackError belongs to the current request or is null ------------

    private const string AlphaReason = "alpha-only: no matching processing key";
    private const string BetaReason = "beta-only: missing config file";
    private const string EndFailure = "Media ended. reason=4, error=-13 (error -13).";
    private const string EarlierMark = " [not from the current request]";
    private const string UnattributedMark = " [unattributed: may belong to another request]";

    private static void CheckLogged(WiringRig rig, string entry) =>
        Check(rig.Log.Errors().Contains(entry), $"The log must hold exactly '{entry}', got:\n  {string.Join("\n  ", rig.Log.Errors())}");

    private static void CheckCause(WiringRig rig, string? expected, string why) =>
        Check(rig.Service.LastPlaybackError == expected, $"{why}: expected {expected ?? "<null>"}, got {rig.Service.LastPlaybackError ?? "<null>"}");

    /// <summary>One drain holds the failure of the first load, its late error line and the start of the second.</summary>
    private static async Task<long> CrossingDrainAsync(WiringRig rig, bool sameDisc)
    {
        rig.Mpv.Hold = true;
        var first = await rig.OpenAsync();
        rig.Mpv.Start(first);
        rig.Mpv.EndFailed(first);
        rig.Mpv.Log("error", "bd", AlphaReason);
        var second = await rig.OpenAsync(second: !sameDisc);
        rig.Mpv.Start(second);
        return second;
    }

    private static async Task AmbiguousErrorThenPlaysAsync(bool sameDisc)
    {
        await using var rig = await WiringRig.CreateAsync();
        await CrossingDrainAsync(rig, sameDisc);
        rig.Mpv.Loaded();
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, $"The new load plays, got {rig.Service.Snapshot.State}");
        CheckCause(rig, null, "An error that may belong to the earlier load");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{UnattributedMark}");
    }

    private static async Task AmbiguousErrorThenFailsAsync(bool sameDisc)
    {
        await using var rig = await WiringRig.CreateAsync();
        var second = await CrossingDrainAsync(rig, sameDisc);
        rig.Mpv.EndFailed(second);
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Runtime.State == BluRayRuntimeState.LoadFailed && rig.Service.Snapshot.State is PlaybackState.Faulted or PlaybackState.Stopped, $"The new load failed, got {rig.Runtime}");
        CheckCause(rig, EndFailure, "Only the new load's own end event is its cause");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{UnattributedMark}");
        Check(rig.Log.Errors().Count(entry => entry.StartsWith("mpv[player/error] Media ended.", StringComparison.Ordinal) && entry.EndsWith(EarlierMark, StringComparison.Ordinal)) == 1, "The failure of the earlier load is logged as earlier");
    }

    private static async Task OwnErrorAfterEarlierFailureAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var second = await CrossingDrainAsync(rig, sameDisc: false);
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "Before the new load has reported anything");
        rig.Mpv.EndFailed(second);
        rig.Mpv.Log("error", "bd", BetaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "The new load's own error");
        CheckLogged(rig, $"mpv[bd/error] {BetaReason}{UnattributedMark}");
    }

    // Measured on the pinned libmpv: "Failed to recognize file format." is logged after the end
    // event, so the drain that holds the end event can miss it and the next one brings it.
    private static async Task LineAfterEndEventAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var first = await rig.OpenAsync();
        using var drained = rig.Log.BlockOn("mpv[player/error] Media ended.");
        rig.Mpv.Start(first);
        rig.Mpv.EndFailed(first);
        await drained.EnteredAsync();
        var second = await rig.OpenAsync(second: true);
        rig.Mpv.Log("error", "bd", AlphaReason);
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        drained.Release();
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, $"The new load plays, got {rig.Service.Snapshot.State}");
        CheckCause(rig, null, "A line in the drain after the earlier file's end");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{UnattributedMark}");
        rig.Mpv.Log("error", "bd", BetaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "Another drain still cannot identify a log line");
    }

    private static async Task ErrorDrainedBeforeOpenAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var first = await rig.OpenAsync();
        // The poll loop has drained the failure as current and is writing its log lines.
        using var logging = rig.Log.BlockOn("mpv[player/info] Starting media load.");
        rig.Mpv.Start(first);
        rig.Mpv.EndFailed(first);
        rig.Mpv.Log("error", "bd", AlphaReason);
        await logging.EnteredAsync();
        var whileLogging = rig.Service.LastPlaybackError;
        var second = await rig.OpenAsync(second: true);
        CheckCause(rig, null, "A new open starts without a cause");
        logging.Release();
        await rig.Mpv.DrainedAsync(3);
        CheckCause(rig, null, "Logging an older drain must not assign its error to the new load");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{EarlierMark}");
        rig.Mpv.Start(second);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Playing, "Playing");
        CheckCause(rig, null, "The new load plays");
        Check(whileLogging == EndFailure, $"The cause must be known as soon as the failure is shown, not after logging, got {whileLogging ?? "<null>"}");
    }

    private static async Task ErrorWhileOpeningAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await rig.LoadAsync();
        using var preparing = rig.Log.BlockOn("Blu-ray request: source=bd://longest");
        var opening = rig.OpenAsync(second: true);
        await preparing.EnteredAsync();
        rig.Mpv.EndFailed(rig.Mpv.LastEntry);
        rig.Mpv.Log("error", "bd", AlphaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "Until it is replaced, the error belongs to the first disc");
        preparing.Release();
        await opening;
        CheckCause(rig, null, "The new request starts without a cause");
    }

    private static async Task FailWithCauseAsync(WiringRig rig)
    {
        var entry = await rig.OpenAsync();
        rig.Mpv.Start(entry);
        rig.Mpv.EndFailed(entry);
        rig.Mpv.Log("error", "bd", AlphaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "A current failure keeps its exact message");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{UnattributedMark}");
    }

    private static async Task OpenFileClearsErrorAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await FailWithCauseAsync(rig);
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        CheckCause(rig, null, "A local file does not inherit the disc's error");
        rig.Mpv.Start(rig.Mpv.LastEntry);
        rig.Mpv.EndFailed(rig.Mpv.LastEntry);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "The file's own failure");
    }

    private static async Task StopThenRetryAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await FailWithCauseAsync(rig);
        await rig.Service.StopAsync();
        CheckCause(rig, null, "Stop ends the request and its cause");
        rig.Mpv.Log("error", "bd", "late line after stop");
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "A late line of stopped playback");
        CheckLogged(rig, $"mpv[bd/error] late line after stop{EarlierMark}");

        rig.Mpv.Hold = true;
        var stopped = await rig.OpenAsync();
        rig.Mpv.Start(stopped);
        rig.Mpv.EndFailed(stopped);
        rig.Mpv.Log("error", "bd", AlphaReason);
        await rig.Service.StopAsync();
        var retry = await rig.OpenAsync();
        rig.Mpv.Start(retry);
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "An immediate retry of the same disc");
        rig.Mpv.EndFailed(retry);
        rig.Mpv.Log("error", "bd", BetaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "The retry's own error");
    }

    private static async Task RapidReplacementErrorsAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var second = await CrossingDrainAsync(rig, sameDisc: false);
        rig.Mpv.EndFailed(second);
        rig.Mpv.Log("error", "bd", BetaReason);
        var third = await rig.OpenAsync();
        rig.Mpv.Start(third);
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "Neither earlier error belongs to the third request");
        Check(rig.Service.Snapshot.State == PlaybackState.Loading, $"The third request is still loading, got {rig.Service.Snapshot.State}");
        rig.Mpv.EndFailed(third);
        rig.Mpv.Log("error", "bd", "gamma-only reason");
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "The third request's own error");
    }

    private static async Task LostHistoryIsNoCauseAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await CrossingDrainAsync(rig, sameDisc: false);
        rig.Mpv.Loaded();
        rig.Mpv.Overflow();
        rig.Mpv.Log("fatal", "overflow", "log message buffer overflow: 9 messages skipped");
        rig.Mpv.Hold = false;
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Service.Snapshot.State == PlaybackState.Playing && Incomplete(rig.Runtime), $"The new load plays with incomplete evidence, got {rig.Runtime}");
        CheckCause(rig, null, "Lost history and an error of unknown origin");
        rig.Mpv.Log("error", "bd", "after the loss");
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "After lost events the file is not certain");
        CheckLogged(rig, $"mpv[bd/error] after the loss{UnattributedMark}");

        var fresh = await rig.OpenAsync();
        rig.Mpv.Start(fresh);
        rig.Mpv.Loaded();
        await rig.Mpv.DrainedAsync();
        rig.Mpv.Log("fatal", "overflow", "log message buffer overflow: 9 messages skipped");
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "Dropped messages of the current load are not a cause either");
        CheckLogged(rig, "mpv[overflow/fatal] log message buffer overflow: 9 messages skipped [log messages were lost, not a playback error]");
        rig.Mpv.EndFailed(fresh);
        rig.Mpv.Log("error", "bd", BetaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, EndFailure, "A fresh, identified load reports its own error");
    }

    private static async Task NoEntryIdsNoCauseAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.ReportEntryIds = false;
        var entry = await rig.OpenAsync();
        rig.Mpv.Start(entry);
        rig.Mpv.EndFailed(entry);
        rig.Mpv.Log("error", "bd", AlphaReason);
        await rig.UntilAsync(() => rig.Service.Snapshot.State is PlaybackState.Faulted or PlaybackState.Stopped, "the failure");
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "Nothing proves which request failed");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{UnattributedMark}");
    }

    private static async Task RefusedRequestAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await rig.LoadAsync();
        rig.Mpv.RefuseLoads = true;
        var refused = false;
        try { await rig.OpenAsync(second: true); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "libmpv must have refused the request");
        rig.Mpv.Log("error", "bd", AlphaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, null, "The refused request is the newest one; the file before is not its cause");
        CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{EarlierMark}");
    }

    private static async Task LateFileErrorAsync()
    {
        foreach (var gap in new[] { 1, 5 })
        foreach (var failed in new[] { false, true })
        {
            await using var rig = await WiringRig.CreateAsync();
            var mpv = rig.Mpv;
            mpv.Hold = true;
            await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
            mpv.Start(mpv.LastEntry);
            mpv.EndFailed(mpv.LastEntry);
            mpv.Hold = false;
            await mpv.DrainedAsync(gap + 1);
            CheckCause(rig, EndFailure, "Identified file failure");
            var disc = await rig.OpenAsync(second: true);
            mpv.Start(disc);
            if (failed) mpv.EndFailed(disc);
            else mpv.Loaded();
            await mpv.DrainedAsync(gap + 1);
            mpv.Log("error", "bd", AlphaReason);
            await mpv.DrainedAsync(2);
            CheckCause(rig, failed ? EndFailure : null, "Late file error after replacement");
            CheckLogged(rig, $"mpv[bd/error] {AlphaReason}{UnattributedMark}");
        }
    }

    private static async Task TitleVerificationCauseAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        // MakeMKV and the edition probe are not run: their session caches are filled instead.
        // The synthetic disc reports 2:04:19, the requested title one hour.
        var hour = TimeSpan.FromHours(1);
        Cache<IReadOnlyList<BluRayTitle>>("_bluRayTitleCache")[rig.KeyA] = [new BluRayTitle(0, false, hour)];
        Cache<IReadOnlyList<BluRayEditionInfo>>("_bluRayEditionCache")[rig.KeyA] = [new BluRayEditionInfo(3, hour, null, "synthetic (01:00:00)")];
        await FailWithCauseAsync(rig);
        await rig.OpenTitleAsync(0);
        var request = rig.Service.Snapshot.RequestId;
        CheckCause(rig, null, "A title request starts without the earlier cause");
        var entry = rig.Mpv.LastEntry;
        rig.Mpv.Start(entry);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Stopped, "the refusal");
        rig.Mpv.EndStopped(entry);
        rig.Mpv.Log("error", "bd", BetaReason);
        await rig.Mpv.DrainedAsync();
        CheckCause(rig, "The loaded Blu-ray content does not match the selected title. Playback was stopped.", "The verification result");
        Check(rig.Service.Snapshot.RequestId == request && rig.Service.Snapshot.FailureDetail == rig.Service.LastPlaybackError,
            "Stopping a mismatched title must retain the failed request's identity and explanation");
        await rig.OpenAsync(second: true);
        CheckCause(rig, null, "The next request starts without it");

        Dictionary<string, T> Cache<T>(string name) => (Dictionary<string, T>)typeof(MpvPlaybackService)
            .GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(rig.Service)!;
    }

    private static async Task DvdOpenClearsErrorAsync()
    {
        var log = new TestLogger();
        await using var service = NewService(log);
        UseStub("die-after", delayMs: 300);
        await service.OpenDvdAsync(Disc);
        await WaitUntilAsync(() => service.LastPlaybackError is not null, TimeSpan.FromSeconds(4), "the DVD host failure");
        UseStub("normal");
        await service.OpenDvdAsync(Disc);
        Check(service.LastPlaybackError is null, $"A new DVD open starts without a cause, got {service.LastPlaybackError}");
    }
}
