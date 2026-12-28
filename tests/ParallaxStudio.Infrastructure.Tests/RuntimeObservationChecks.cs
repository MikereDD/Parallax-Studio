using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Discs;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// 1.0-dev.5.8 (SUP-3): what may be claimed about one Blu-ray load, and how the loaded provider
/// is identified. Engine events, time and module lists are synthetic; no disc, libmpv or
/// MakeMKV binary is used.
/// </summary>
internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] RuntimeObservationChecks =>
    [
        ("runtime: a verified load followed by 10 s of clean playback is confirmed", Sync(RuntimeConfirmed)),
        ("runtime: loading alone is never confirmation", Sync(RuntimeLoadOnly)),
        ("runtime: just under 10 s is not confirmed", Sync(RuntimeBelowThreshold)),
        ("runtime: long clean playback without provider identification claims nothing", Sync(RuntimeUnidentifiedProvider)),
        ("runtime: a provider that is gone at the threshold is not confirmed", Sync(RuntimeProviderGoneAtThreshold)),
        ("runtime: seeks earn no playback time", Sync(RuntimeSeeks)),
        ("runtime: pauses and buffering earn no playback time", Sync(RuntimePauseAndBuffering)),
        ("runtime: a stalled position or a long poll gap earns nothing", Sync(RuntimeStallAndGap)),
        ("runtime: an error before the threshold prevents confirmation", Sync(RuntimeErrorBefore)),
        ("runtime: an error after confirmation withdraws it", Sync(RuntimeErrorAfter)),
        ("runtime: a Blu-ray read warning counts as an error, unrelated warnings do not", Sync(RuntimeWarnings)),
        ("runtime: a failed open is LoadFailed and later log lines do not change it", Sync(RuntimeLoadFailed)),
        ("runtime: events not proven to belong to this load never count", Sync(RuntimeForeignEvents)),
        ("runtime: an ended load's evidence is dropped", Sync(RuntimeLoadEnds)),
        ("runtime: a problem that cannot be attributed leaves the evidence incomplete", Sync(RuntimeUnattributedProblem)),
        ("runtime: F3 lost history prevents confirmation and marks an earlier one", Sync(RuntimeHistoryLost)),
        ("runtime: F3 lost history while the disc is loading", Sync(RuntimeHistoryLostWhileLoading)),
        ("tracker: events are attributed by playlist entry id", Sync(TrackerAttribution)),
        ("tracker: a log line can follow the end of its file across arbitrary drains", Sync(TrackerLateLine)),
        ("tracker: without entry ids nothing is attributed", Sync(TrackerWithoutIds)),
        ("runtime: a provider result for another load is ignored", Sync(RuntimeStaleProviderResult)),
        ("runtime: stop and reopen start from nothing", Sync(RuntimeStopAndReopen)),
        ("runtime: snapshots carry no observation by default", Sync(RuntimeSnapshotDefault)),
        ("module: LibMMBD is identified by content, not by name", Sync(ModuleIdentification)),
        ("module: the real module list can be read and claims no provider here", Sync(ModuleListReadable))
    ];

    // Events of the load under test, as PlaybackRequestTracker attributes them.
    private static readonly MpvDiagnosticEvent StartFile = Own("start-file", "info", "player", "Starting media load.");
    private static readonly MpvDiagnosticEvent FileLoaded = Own("file-loaded", "info", "player", "Media loaded successfully.");
    private static readonly MpvDiagnosticEvent EndStopped = Own("end-file", "info", "player", "Media ended. reason=2, error=0 (none).");
    private static readonly MpvDiagnosticEvent EndFailed = Own("end-file", "error", "player", "Media ended. reason=4, error=-13 (loading failed).");
    private static readonly MpvDiagnosticEvent ReadError = Own("log", "warn", "bd", "Blu-ray read error, skipping unit.");
    private static readonly MpvDiagnosticEvent HistoryLost = new("history-lost", "warn", "player", "libmpv dropped events");

    private static MpvDiagnosticEvent Own(string kind, string level, string prefix, string message) =>
        new(kind, level, prefix, message) { Origin = PlaybackEventOrigin.Current };

    /// <summary>Drives the observer the way the 250 ms poll loop does.</summary>
    private sealed class RuntimeRig
    {
        public BluRayRuntimeObserver Observer { get; } = new();
        public bool ProviderPresent { get; set; } = true;
        public TimeSpan Now { get; private set; } = TimeSpan.FromHours(1);
        public TimeSpan Position { get; set; }
        public BluRayRuntimeState State => Observer.Current.State;

        public RuntimeRig Load(string disc = "bd:a")
        {
            Position = TimeSpan.Zero;
            Observer.BeginLoad(disc);
            Observer.OnEvent(StartFile);
            Observer.OnEvent(FileLoaded);
            Check(Observer.NeedsProviderCheck, "A loaded disc must request a provider check");
            Verify();
            return this;
        }

        public void Verify() => Observer.OnProviderCheck(Observer.Current.LoadId, ProviderPresent);

        public void Tick(double advance, double elapsed = 0.25, bool playing = true, bool seeking = false, bool buffering = false)
        {
            Now += TimeSpan.FromSeconds(elapsed);
            Position += TimeSpan.FromSeconds(advance);
            Observer.OnSample(new BluRayPlaybackSample(Now, Position, playing, seeking, buffering));
            if (Observer.NeedsConfirmationCheck) Verify();
        }

        // The first sample only sets the reference point.
        public void Play(double seconds)
        {
            Tick(0);
            for (var played = 0.0; played < seconds - 1e-9; played += 0.25) Tick(0.25);
        }

        public void Expect(BluRayRuntimeState state, string why) => Check(State == state, $"{why}: expected {state}, got {State} after {Observer.Progress}");
    }

    private static void RuntimeConfirmed()
    {
        Check(BluRayRuntimeObserver.ConfirmationThreshold == TimeSpan.FromSeconds(10), "The approved threshold is 10 seconds");
        var rig = new RuntimeRig().Load();
        rig.Expect(BluRayRuntimeState.ProviderLoaded, "A verified provider");
        rig.Play(10);
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, "10 s of clean playback");
        Check(rig.Observer.Current.DiscKey == "bd:a", "The confirmation must name its disc");
    }

    private static void RuntimeLoadOnly()
    {
        var rig = new RuntimeRig().Load();
        for (var i = 0; i < 400; i++) rig.Tick(0);
        rig.Expect(BluRayRuntimeState.ProviderLoaded, "Loaded but not advancing");
    }

    private static void RuntimeBelowThreshold()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(9.75);
        rig.Expect(BluRayRuntimeState.ProviderLoaded, "9.75 s");
        rig.Tick(0.25);
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, "The next 0.25 s reaches 10 s");
    }

    private static void RuntimeUnidentifiedProvider()
    {
        var rig = new RuntimeRig { ProviderPresent = false }.Load();
        rig.Play(600);
        rig.Expect(BluRayRuntimeState.NotObserved, "Clean playback with an unidentified provider");
        var pending = new RuntimeRig();
        pending.Observer.BeginLoad("bd:a");
        pending.Observer.OnEvent(StartFile);
        pending.Observer.OnEvent(FileLoaded);
        for (var i = 0; i < 100; i++) pending.Tick(0.25);
        pending.Expect(BluRayRuntimeState.NotObserved, "Clean playback before any provider result");
    }

    private static void RuntimeProviderGoneAtThreshold()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(5);
        rig.ProviderPresent = false;
        rig.Play(20);
        rig.Expect(BluRayRuntimeState.NotObserved, "The provider was not loaded at the threshold");
    }

    private static void RuntimeSeeks()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(2);
        for (var i = 0; i < 20; i++) rig.Tick(30);       // forward jumps
        for (var i = 0; i < 20; i++) rig.Tick(-10);      // backward jumps
        for (var i = 0; i < 80; i++) rig.Tick(0.25, seeking: true);
        Check(rig.Observer.Progress == TimeSpan.FromSeconds(2), $"Seeks must earn nothing, got {rig.Observer.Progress}");

        // A small requested seek is within the jump tolerance, so only the request reveals it.
        for (var i = 0; i < 80; i++)
        {
            rig.Observer.OnDiscontinuity();
            rig.Tick(0.25);
        }

        Check(rig.Observer.Progress == TimeSpan.FromSeconds(2), $"Requested seeks must earn nothing, got {rig.Observer.Progress}");
        rig.Play(8);
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, "Genuine playback on both sides of the seeks adds up");
    }

    private static void RuntimePauseAndBuffering()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(4);
        for (var i = 0; i < 100; i++) rig.Tick(0, playing: false);
        for (var i = 0; i < 100; i++) rig.Tick(0.25, playing: false);
        for (var i = 0; i < 100; i++) rig.Tick(0.25, buffering: true);
        Check(rig.Observer.Progress == TimeSpan.FromSeconds(4), $"Pauses and buffering must earn nothing, got {rig.Observer.Progress}");
        rig.Expect(BluRayRuntimeState.ProviderLoaded, "Paused and buffering");
    }

    private static void RuntimeStallAndGap()
    {
        var rig = new RuntimeRig().Load();
        rig.Tick(0);
        for (var i = 0; i < 100; i++) rig.Tick(0.01);
        Check(rig.Observer.Progress < TimeSpan.FromSeconds(1.01), "A crawling position earns only what it advanced");
        var gap = new RuntimeRig().Load();
        gap.Tick(0);
        for (var i = 0; i < 20; i++) gap.Tick(5, elapsed: 5);
        Check(gap.Observer.Progress == TimeSpan.Zero, "Unobserved gaps must earn nothing");
    }

    private static void RuntimeErrorBefore()
    {
        foreach (var problem in new[] { ReadError, Own("log", "error", "ffmpeg/video", "Invalid data"), Own("log", "fatal", "vd", "Decoder failed") })
        {
            var rig = new RuntimeRig().Load();
            rig.Play(5);
            rig.Observer.OnEvent(problem);
            rig.Expect(BluRayRuntimeState.PlaybackErrors, problem.Message);
            rig.Play(60);
            rig.Expect(BluRayRuntimeState.PlaybackErrors, "Later playback must not hide the error");
        }
    }

    private static void RuntimeErrorAfter()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(10);
        rig.Observer.OnEvent(ReadError);
        rig.Expect(BluRayRuntimeState.PlaybackErrors, "An error after confirmation");
    }

    private static void RuntimeWarnings()
    {
        var rig = new RuntimeRig().Load();
        rig.Observer.OnEvent(Own("log", "warn", "ad", "Invalid audio PTS: 53.337833 -> 53.441167"));
        rig.Observer.OnEvent(Own("log", "warn", "ffmpeg/demuxer", "mpegts: Could not find codec parameters for stream 7"));
        rig.Observer.OnEvent(Own("log", "info", "bd", "List of available titles:"));
        rig.Play(10);
        rig.Expect(BluRayRuntimeState.PlaybackConfirmed, "The warnings seen in the accepted Akira sessions are harmless");
        foreach (var text in new[] { "Blu-ray read error, skipping unit.", "AACS error: no matching processing key", "BD+ error" })
        {
            var bad = new RuntimeRig().Load();
            bad.Observer.OnEvent(Own("log", "warn", "bd", text));
            bad.Expect(BluRayRuntimeState.PlaybackErrors, text);
        }
    }

    private static void RuntimeLoadFailed()
    {
        var rig = new RuntimeRig();
        rig.Observer.BeginLoad("bd:a");
        rig.Observer.OnEvent(StartFile);
        rig.Observer.OnEvent(EndFailed);
        rig.Expect(BluRayRuntimeState.LoadFailed, "A failed open");
        rig.Observer.OnEvent(Own("log", "error", "bd", "AACS error: no matching processing key"));
        rig.Play(20);
        rig.Expect(BluRayRuntimeState.LoadFailed, "Log lines that follow the failure");
        Check(!rig.Observer.NeedsProviderCheck, "A failed open needs no provider check");
    }

    private static void RuntimeForeignEvents()
    {
        // Complete event sequences that are not proven to belong to this load never count, in
        // either direction.
        foreach (var origin in new[] { PlaybackEventOrigin.Earlier, PlaybackEventOrigin.Unknown })
        {
            var rig = new RuntimeRig();
            rig.Observer.BeginLoad("bd:b");
            foreach (var item in new[] { StartFile, FileLoaded, EndFailed, StartFile, FileLoaded }) rig.Observer.OnEvent(item with { Origin = origin });
            rig.Expect(BluRayRuntimeState.NotObserved, $"A sequence of origin {origin}");
            Check(!rig.Observer.NeedsProviderCheck, "A foreign load must not request a provider check");
            rig.Play(20);
            rig.Expect(BluRayRuntimeState.NotObserved, "Playback after a foreign load");

            rig.Observer.OnEvent(StartFile);
            rig.Observer.OnEvent(FileLoaded);
            rig.Verify();
            rig.Observer.OnEvent(EndFailed with { Origin = origin });
            rig.Play(10);
            rig.Expect(BluRayRuntimeState.PlaybackConfirmed, "Foreign events must not affect the load itself");
        }

        var idle = new BluRayRuntimeObserver();
        foreach (var item in new[] { StartFile, FileLoaded, EndFailed, HistoryLost }) idle.OnEvent(item);
        Check(idle.Current == BluRayRuntimeObservation.None, "Local files must never create a Blu-ray observation");
    }

    private static void RuntimeLoadEnds()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(9);
        rig.Observer.OnEvent(EndStopped);
        rig.Expect(BluRayRuntimeState.NotObserved, "The load ended");
        rig.Load();
        rig.Play(5);
        rig.Expect(BluRayRuntimeState.ProviderLoaded, "Earlier playback must not count for a new load");
    }

    private static void RuntimeUnattributedProblem()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(5);
        rig.Observer.OnEvent(ReadError with { Origin = PlaybackEventOrigin.Unknown });
        rig.Play(30);
        Check(rig.State == BluRayRuntimeState.NotObserved && rig.Observer.Current.EvidenceIncomplete, $"An unattributed problem is neither an error nor ignorable: {rig.Observer.Current}");
        var earlier = new RuntimeRig().Load();
        earlier.Observer.OnEvent(ReadError with { Origin = PlaybackEventOrigin.Earlier });
        earlier.Play(10);
        earlier.Expect(BluRayRuntimeState.PlaybackConfirmed, "A proven earlier problem must not suppress this load");
    }

    private static void RuntimeHistoryLost()
    {
        var logLoss = Own("log", "fatal", "overflow", "log message buffer overflow: 9 messages skipped");
        foreach (var loss in new[] { HistoryLost, logLoss })
        {
            foreach (var before in new[] { 0.0, 5, 9.75 })
            {
                var rig = new RuntimeRig().Load();
                rig.Play(before);
                rig.Observer.OnEvent(loss);
                rig.Play(30);
                rig.Verify();
                rig.Play(30);
                Check(rig.State == BluRayRuntimeState.NotObserved && rig.Observer.Current.EvidenceIncomplete, $"Loss after {before} s must prevent confirmation: {rig.Observer.Current}");
            }

            var after = new RuntimeRig().Load();
            after.Play(10);
            after.Observer.OnEvent(loss);
            Check(after.State == BluRayRuntimeState.PlaybackConfirmed && after.Observer.Current.EvidenceIncomplete, "A loss after confirmation keeps the observation and marks later evidence");
            after.Observer.OnEvent(ReadError);
            after.Expect(BluRayRuntimeState.PlaybackErrors, "A proven later error still withdraws the confirmation");
            after.Load();
            Check(!after.Observer.Current.EvidenceIncomplete, "A new load starts with complete evidence");
            after.Play(10);
            after.Expect(BluRayRuntimeState.PlaybackConfirmed, "A fresh load can be confirmed");
        }
    }

    private static void RuntimeHistoryLostWhileLoading()
    {
        var rig = new RuntimeRig();
        rig.Observer.BeginLoad("bd:a");
        rig.Observer.OnEvent(HistoryLost);
        Check(rig.Observer.Current.EvidenceIncomplete, "A loss before the start event could have hidden it");
        rig.Observer.OnEvent(StartFile);
        rig.Observer.OnEvent(FileLoaded);
        rig.Verify();
        rig.Play(10);
        Check(rig.State == BluRayRuntimeState.PlaybackConfirmed && !rig.Observer.Current.EvidenceIncomplete, "Nothing of this load was lost if its own start event follows");

        var failed = new RuntimeRig();
        failed.Observer.BeginLoad("bd:a");
        failed.Observer.OnEvent(StartFile);
        failed.Observer.OnEvent(HistoryLost);
        failed.Observer.OnEvent(EndFailed);
        Check(failed.State == BluRayRuntimeState.NotObserved, "Without the full history an ended load is not proven to have failed while opening");
    }

    private static MpvDiagnosticEvent Native(string kind, long? entry = null, string level = "info") => new(kind, level, "player", kind) { EntryId = entry };

    private static string Origins(PlaybackRequestTracker tracker, params MpvDiagnosticEvent[] drain) =>
        string.Join(",", tracker.Attribute(drain).Select(item => item.Origin.ToString()[..1]));

    private static void TrackerAttribution()
    {
        var log = Native("log");
        var tracker = new PlaybackRequestTracker();
        Check(Origins(tracker, Native("start-file", 1), Native("file-loaded"), log) == "E,E,E", "Nothing was requested");

        tracker = new PlaybackRequestTracker();
        tracker.BeginRequest(5);
        Check(Origins(tracker, Native("start-file", 5), Native("file-loaded"), log) == "C,C,U", "A lone load");
        Check(Origins(tracker, log, Native("end-file", 5), log) == "U,C,U", "The log lines of a file can follow its end");
        Check(Origins(tracker, log) == "U", "Also in a later drain");
        tracker.BeginRequest(6);
        Check(Origins(tracker, log) == "U", "Until another file is requested");
        Check(Origins(tracker, Native("start-file", 6), log) == "C,U", "The previous file ended in an earlier drain");

        tracker.BeginRequest(7);
        Check(Origins(tracker, Native("file-loaded"), log) == "E,U", "Queued events of the file before");
        Check(Origins(tracker, Native("end-file", 6), Native("start-file", 7), Native("file-loaded"), log) == "E,C,C,U", "A log line in the drain that crossed the boundary");
        Check(Origins(tracker, log) == "U", "Even the next drain is ambiguous");

        tracker.BeginRequest(8);
        tracker.BeginRequest(9);
        Check(Origins(tracker, Native("end-file", 7), Native("start-file", 8), Native("file-loaded"), Native("end-file", 8), Native("start-file", 9)) == "E,E,E,E,C", "A superseded request in between");
        Check(Origins(tracker, Native("file-loaded"), Native("history-lost"), Native("file-loaded"), log) == "C,U,U,U", "After a loss the file is unknown");
        Check(Origins(tracker, Native("file-loaded")) == "U", "Also in later drains");
        tracker.BeginRequest(10);
        Check(Origins(tracker, Native("start-file", 10), Native("file-loaded")) == "C,C", "An identified start ends the uncertainty");
        tracker.EndRequest();
        Check(Origins(tracker, Native("file-loaded"), Native("end-file", 10, "error"), log) == "E,E,E", "After stop everything is earlier");
    }

    private static void TrackerLateLine()
    {
        var log = Native("log");
        var tracker = new PlaybackRequestTracker();
        tracker.BeginRequest(1);
        Origins(tracker, Native("start-file", 1), Native("end-file", 1, "error"));
        Check(Origins(tracker, log) == "U", "The late line of the same request");

        Origins(tracker, Native("start-file", 1), Native("end-file", 1, "error"));
        tracker.BeginRequest(2);
        Check(Origins(tracker, Native("start-file", 2), log) == "C,U", "The next drain can hold a line of either file");
        Check(Origins(tracker, log) == "U", "Log ownership remains unknown");

        Origins(tracker, Native("end-file", 2));
        tracker.BeginRequest(3);
        Check(Origins(tracker) == "", "A drain without events");
        Check(Origins(tracker, Native("start-file", 3), log) == "C,U", "Empty drains do not prove ownership");

        tracker.BeginRequest(4);
        Origins(tracker, Native("end-file", 3), Native("start-file", 4));
        Check(Origins(tracker, log) == "U", "A later start cannot identify a log line");
    }

    private static void TrackerWithoutIds()
    {
        var tracker = new PlaybackRequestTracker();
        tracker.BeginRequest(null);
        Check(Origins(tracker, Native("start-file", 3), Native("file-loaded"), Native("end-file", 3)) == "U,U,U", "No id for the request");
        tracker.BeginRequest(4);
        Check(Origins(tracker, Native("start-file"), Native("file-loaded")) == "U,U", "No id on the event");
    }

    private static void RuntimeStaleProviderResult()
    {
        var rig = new RuntimeRig();
        rig.Observer.BeginLoad("bd:a");
        var old = rig.Observer.Current.LoadId;
        rig.Observer.BeginLoad("bd:b");
        rig.Observer.OnEvent(StartFile);
        rig.Observer.OnEvent(FileLoaded);
        rig.Observer.OnProviderCheck(old, verified: true);
        rig.Expect(BluRayRuntimeState.NotObserved, "A result for the previous load");
        Check(rig.Observer.NeedsProviderCheck, "The new load must still be checked");
    }

    private static void RuntimeStopAndReopen()
    {
        var rig = new RuntimeRig().Load();
        rig.Play(10);
        var confirmed = rig.Observer.Current;
        rig.Observer.Reset();
        rig.Expect(BluRayRuntimeState.NotObserved, "After stop");
        Check(rig.Observer.Current.DiscKey is null && rig.Observer.Current.LoadId > confirmed.LoadId, "Stop must end the load");
        rig.Load();
        rig.Expect(BluRayRuntimeState.ProviderLoaded, "Reopening the same disc");
        Check(rig.Observer.Progress == TimeSpan.Zero, "A new load starts at zero");
    }

    private static void RuntimeSnapshotDefault() =>
        Check(PlaybackSnapshot.Disconnected().BluRayRuntime == BluRayRuntimeObservation.None, "The default is no observation");

    private static void ModuleIdentification()
    {
        using var fixture = new ProviderFixture();
        string Write(string name, byte[] bytes)
        {
            var path = Path.Combine(fixture.RuntimeDirectory, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        var unrelated = Write("libmpv-2.dll", CompleteProvider());
        Check(!LoadedProviderProbe.Identify([unrelated]).IsLibMmbd, "Only provider modules are considered");
        Check(!LoadedProviderProbe.Identify([]).IsLibMmbd, "No module, no claim");

        var aacs = Write("libaacs.dll", CompleteProvider());
        var found = LoadedProviderProbe.Identify([unrelated, aacs]);
        Check(found.IsLibMmbd && found.Detail.Contains(aacs, StringComparison.Ordinal) && found.Detail.Contains("SHA-256", StringComparison.Ordinal), $"LibMMBD under the libaacs name must be identified: {found.Detail}");

        var direct = Write("libmmbd64.dll", CompleteProvider());
        Check(LoadedProviderProbe.Identify([direct]).IsLibMmbd, "LibMMBD under its own name must be identified");

        Write("libaacs.dll", SyntheticPe.Build(SyntheticPe.X64, dll: true, [.. LibMmbdProviderInspector.RequiredExports.Where(e => e.StartsWith("aacs_", StringComparison.Ordinal))]));
        Check(!LoadedProviderProbe.Identify([aacs]).IsLibMmbd, "Standard libaacs must not be identified as LibMMBD");
        Check(!LoadedProviderProbe.Identify([aacs, direct]).IsLibMmbd, "A loaded standard libaacs outweighs a loaded LibMMBD");
        File.Delete(aacs);
        Check(!LoadedProviderProbe.Identify([aacs]).IsLibMmbd, "A module whose file cannot be read must not be identified");
    }

    private static void ModuleListReadable()
    {
        Check(LoadedProviderProbe.ListModulePaths().Any(p => Path.GetFileName(p).Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase)), "Positive control: kernel32.dll must be listed");
        var result = LoadedProviderProbe.Inspect();
        Check(!result.IsLibMmbd && result.Detail.Contains("no AACS provider module is loaded", StringComparison.Ordinal), $"This process has no provider: {result.Detail}");
    }
}
