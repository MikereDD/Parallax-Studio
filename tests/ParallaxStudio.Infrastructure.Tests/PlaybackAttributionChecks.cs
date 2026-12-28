using System.Diagnostics;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Discs;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// SUP-3 review findings F2 and F3. The real MpvPlaybackService, poll loop, event translation
/// and runtime observer run against <see cref="FakeMpv"/>; only libmpv, the disc and the
/// loaded-module result are synthetic.
/// </summary>
internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] PlaybackAttributionChecks =>
    [
        ("wiring: F2 a queued start and load of the previous disc is not the new disc", () => StaleLoadAsync(sameDisc: false)),
        ("wiring: F2 the same holds when the same disc is reopened", () => StaleLoadAsync(sameDisc: true)),
        ("wiring: F2 a queued failure of the previous disc does not fail the new disc", () => StaleFailureAsync(sameDisc: false)),
        ("wiring: F2 the same holds for a same-disc retry", () => StaleFailureAsync(sameDisc: true)),
        ("wiring: F2 both loads in one drain resolve to the new disc", CoalescedReplacementAsync),
        ("wiring: F2 a failed load and its late log lines in one drain are not blamed on the new disc", CoalescedFailureAsync),
        ("wiring: F2 stop, then late events of the stopped load, then a new load", StopThenLoadAsync),
        ("wiring: F2 a provider result requested for the previous load is dropped", StaleProviderResultAsync),
        ("wiring: a failed open of the current disc is still reported", CurrentFailureAsync),
        ("wiring: an error of the current disc after a clean load is still reported", CurrentErrorAsync),
        ("wiring: ordinary playback after replacing a playing disc is confirmed", OrdinaryConfirmationAsync),
        ("wiring: F3 an overflow before the threshold prevents confirmation until a fresh load", OverflowBeforeAsync),
        ("wiring: F3 an overflow while the threshold check is pending prevents confirmation", OverflowDuringCheckAsync),
        ("wiring: F3 an overflow after confirmation keeps the observation and marks it", OverflowAfterAsync),
        ("wiring: a libmpv without entry ids still plays but confirms nothing", NoEntryIdsAsync),
        ("wiring: F3 an overflow during loading does not stop playback from being shown", OverflowWhileLoadingAsync)
    ];

    private static bool Incomplete(BluRayRuntimeObservation observation) => observation.EvidenceIncomplete;

    private sealed class WiringRig : IAsyncDisposable
    {
        private readonly ProtectionFixture _a = new(("BDMV/index.bdmv", "INDX-A"), ("BDMV/MovieObject.bdmv", "A"), ("BDMV/PLAYLIST/00000.mpls", "A"), ("AACS/Unit_Key_RO.inf", "k"));
        private readonly ProtectionFixture _b = new(("BDMV/index.bdmv", "INDX-B"), ("BDMV/MovieObject.bdmv", "B"), ("BDMV/PLAYLIST/00000.mpls", "B"), ("AACS/Unit_Key_RO.inf", "k"));
        private int _checks;

        private WiringRig()
        {
            Service = new MpvPlaybackService(new TestLogger(), Mpv.Library, () =>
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
        Check(rig.Service.Snapshot.State is PlaybackState.Faulted or PlaybackState.Stopped && rig.Service.LastPlaybackError!.Contains("cannot find libaacs", StringComparison.Ordinal), $"The failure must be reported, got {rig.Service.LastPlaybackError}");
    }

    private static async Task CurrentErrorAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await rig.LoadAsync();
        await rig.Mpv.DrainedAsync();
        rig.Mpv.Log("warn", "bd", "Blu-ray read error, skipping unit.");
        await rig.UntilAsync(() => rig.Runtime.State == BluRayRuntimeState.PlaybackErrors, "PlaybackErrors");
        rig.Expect(BluRayRuntimeState.PlaybackErrors, rig.KeyA, "An error of the current load");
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
}
