using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] OutcomeChecks =>
    [
        ("retention: refused controls do not end an active file; engine failure still does", RefusedPlayerCommandsAsync),
        ("R4: ordered identified failure independent of log timing", OrderedFailureAsync),
        ("R4: uncertainty wording and full severity marks", DiagnosticOwnershipAsync),
        ("R4: non-expiring diagnostic isolation", Sync(ArbitraryDelay)),
        ("R4: playlist parent, sibling and replacement ownership", PlaylistOwnershipAsync),
        ("R4: playlist stopped before redirect, retry stays isolated", PlaylistCancelledAsync),
        ("R4: drained playlist redirect cleared by Stop before retry", PlaylistDrainedRedirectCancelledAsync),
        ("R4: tracker EndRequest clears pending playlist entries", Sync(TrackerEndRequestClearsPendingPlaylist)),
        ("R4: non-adjacent playlist rejects unlisted neighbor and clears prior sibling cause", PlaylistNonAdjacentAndSiblingCauseAsync),
        ("R4: failed playlist child stays Faulted across subsequent idle polls", PlaylistLastChildStaysFaultedAsync),
        ("R4: dropped log messages do not withhold LoadFailed", DroppedLogMessagesKeepLoadFailedAsync),
        ("R4: earlier event loss resets at owning load start", EventLossBeforeStartResetsAsync),
        ("R4: unowned redirect cannot adopt the next start", RejectUnknownRedirectAsync)
    ];

    private static async Task RefusedPlayerCommandsAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var file = typeof(Program).Assembly.Location;
        var service = rig.Service;
        await service.OpenFileAsync(file);
        var entry = rig.Mpv.LastEntry;
        rig.Mpv.Start(entry);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => service.Snapshot.State == PlaybackState.Playing, "active file");
        var active = service.Snapshot;
        foreach (var command in new[] { "sub-add", "seek" })
        {
            rig.Mpv.RefusedCommand = command;
            var error = await CaptureAsync<InvalidOperationException>(() => command == "sub-add"
                ? service.LoadExternalSubtitleAsync(file) : service.SeekAbsoluteAsync(100));
            Check(error.Message.Contains($"command {command}"), "Caller must receive the command error");
            await rig.Mpv.DrainedAsync(2);
            var current = service.Snapshot;
            Check(current.RequestId == active.RequestId && current.Source == file && current.State == PlaybackState.Playing &&
                  current.Position > active.Position && current.FailureDetail is null,
                $"{command} refusal must keep the advancing request active, got {current.State}");
        }

        rig.Mpv.FailWith(entry, -13);
        await rig.Mpv.DrainedAsync(3);
        Check(service.Snapshot.State == PlaybackState.Faulted && service.Snapshot.FailureDetail is not null,
            "An engine end-file error after a refused control must remain terminal");
    }

    private static async Task OrderedFailureAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        foreach (var timing in new[] { "before", "same", "after", "absent", "overflow" })
        {
            m.Hold = true;
            var a = await rig.OpenAsync();
            m.Start(a);
            m.FailWith(a, -17);
            var b = await rig.OpenAsync(second: timing != "same");
            m.Start(b);
            if (timing is "before" or "same") m.Log("error", "bd", AlphaReason);
            if (timing == "overflow") m.Overflow();
            if (timing is "before" or "overflow")
            {
                m.Hold = false;
                await m.DrainedAsync(3);
                Check(Incomplete(rig.Runtime), "Unassigned problem or loss blocks confirmation");
            }
            m.FailWith(b, -19);
            m.Hold = false;
            await m.DrainedAsync(2);
            if (timing == "after")
            {
                m.Log("error", "bd", AlphaReason);
                await m.DrainedAsync();
            }
            Check(rig.Service.LastPlaybackError?.Contains("error=-19 ") == true, "Only B's identified failure is a cause");
            Check(rig.Runtime.State == (timing == "overflow" ? BluRayRuntimeState.NotObserved : BluRayRuntimeState.LoadFailed),
                $"Log timing {timing} must not hide an identified failure; queue loss may hide a load: {rig.Runtime}");
        }
    }

    private static async Task DiagnosticOwnershipAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await rig.LoadAsync();
        rig.Mpv.Log("warn", "bd", "Blu-ray read error, skipping unit.");
        rig.Mpv.Log("info", "player", "context");
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Log.Count("mpv[bd/warn] Blu-ray read error, skipping unit." + UnattributedMark) == 1, "Warning must be marked");
        Check(rig.Log.Count("mpv[player/info] context" + UnattributedMark) == 1, "Information must be marked");
        Check(rig.Log.Contains("evidence is incomplete") && !rig.Log.Contains("This is not a playback error."), "Uncertainty is not a denial");
    }

    private static void ArbitraryDelay()
    {
        var tracker = new PlaybackRequestTracker();
        tracker.BeginRequest(1);
        tracker.Attribute([Native("start-file", 1), Native("end-file", 1)]);
        tracker.BeginRequest(2);
        tracker.Attribute([Native("start-file", 2)]);
        for (var i = 0; i < 4096; ++i)
        {
            tracker.Attribute([]);
            if (i is 0 or 11 or 12 or 40 or 4095)
                Check(Origins(tracker, Native("log", level: "error")) == "U", $"Drain {i} cannot prove log ownership");
        }
    }

    private static async Task PlaylistOwnershipAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var root = m.LastEntry;
        m.Start(root);
        m.Redirect(root, 41, 79, 102);
        m.CurrentPath = "intro.wav";
        m.Start(41);
        m.Loaded();
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing && rig.Service.Snapshot.Title == "intro", "Playlist entry must play with its title");
        m.Hold = true;
        m.FailWith(41, -15);
        m.CurrentPath = "second.wav";
        m.Start(79);
        m.Loaded();
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing && rig.Service.Snapshot.Title == "second" && rig.Service.LastPlaybackError is null, "Successful sibling must not inherit failure");
        m.Hold = true;
        m.EndStopped(79);
        m.Start(102);
        m.FailWith(102, -18);
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.LastPlaybackError?.Contains("error=-18 ") == true, "Failed entry must have its own error");
        var next = await rig.OpenAsync();
        m.Start(41);
        m.Loaded();
        m.FailWith(41, -11);
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Loading && rig.Service.LastPlaybackError is null, "No child survives replacement");
        m.Start(next);
        m.Loaded();
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, "Replacement plays");
    }

    private static async Task PlaylistCancelledAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var root = m.LastEntry;
        m.Start(root);
        m.Redirect(root, 55);
        await rig.Service.StopAsync();
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var retry = m.LastEntry;
        m.Start(55);
        m.Loaded();
        m.FailWith(55, -19);
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Loading && rig.Service.LastPlaybackError is null, "Stopped playlist must not act");
        m.Start(retry);
        m.Loaded();
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, "Immediate retry plays");
    }

    private static async Task PlaylistDrainedRedirectCancelledAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var root = m.LastEntry;
        m.Hold = true;
        m.Start(root);
        m.Redirect(root, 55, 56);
        m.Hold = false;
        // Drain while root is still active so PlaybackRequestTracker populates _pendingEntries = { 55, 56 }.
        await m.DrainedAsync();
        // Stop invokes EndPlaybackRequest -> _requests.EndRequest(), which must clear _pendingEntries.
        await rig.Service.StopAsync();
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var retry = m.LastEntry;
        m.Hold = true;
        m.Start(55);
        m.Loaded();
        m.FailWith(55, -19);
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Loading && rig.Service.LastPlaybackError is null,
            $"Cancelled pending playlist entry must be cleared by EndRequest and ignored by retry, got state={rig.Service.Snapshot.State}, cause={rig.Service.LastPlaybackError ?? "<null>"}");
        m.Start(retry);
        m.Loaded();
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing, "Replacement retry must play normally");
    }

    private static void TrackerEndRequestClearsPendingPlaylist()
    {
        var tracker = new PlaybackRequestTracker();
        tracker.BeginFileRequest(10);
        tracker.Attribute(
            [
                Native("start-file", 10),
                Native("end-file", 10) with { InsertId = 55, InsertCount = 2 }
            ],
            (_, _) => [55L, 56L]);
        Check(tracker.IsPlaylist, "Owned redirect must populate pending playlist entries");
        tracker.EndRequest();
        tracker.BeginFileRequest(20);
        var late = tracker.Attribute(
            [
                Native("start-file", 55),
                Native("file-loaded"),
                Native("end-file", 55, level: "error")
            ]);
        var lateOrigins = string.Concat(late.Select(e => e.Origin.ToString()[0]));
        Check(lateOrigins == "EEE", $"Cancelled pending entry 55 must be Earlier after EndRequest, got {lateOrigins}");
        var owned = tracker.Attribute([Native("start-file", 20), Native("file-loaded")]);
        var ownedOrigins = string.Concat(owned.Select(e => e.Origin.ToString()[0]));
        Check(ownedOrigins == "CC", $"Replacement request 20 must remain Current, got {ownedOrigins}");
    }

    private static async Task PlaylistNonAdjacentAndSiblingCauseAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var root = m.LastEntry;
        m.Start(root);
        m.Redirect(root, 55, 70, 91);
        m.CurrentPath = "one.wav";
        m.Start(55);
        m.Loaded();
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing && rig.Service.Snapshot.Title == "one", "First listed entry plays");

        // Fail 55 in its own drain so LastPlaybackError is set before the next child starts.
        m.FailWith(55, -81);
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Faulted && rig.Service.LastPlaybackError?.Contains("error=-81 ") == true,
            "Failed sibling records its own cause");

        // Numerically adjacent but unlisted entry 56 must not be adopted (IRV-08).
        m.Hold = true;
        m.CurrentPath = "intruder.wav";
        m.Start(56);
        m.Loaded();
        m.FailWith(56, -82);
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Faulted && rig.Service.LastPlaybackError?.Contains("error=-81 ") == true &&
              rig.Service.Snapshot.Title == "one",
            $"Unlisted adjacent entry 56 must not be adopted: state={rig.Service.Snapshot.State} title={rig.Service.Snapshot.Title} err={rig.Service.LastPlaybackError}");

        // Listed sibling 70 in a later drain must clear 55's prior cause (IRV-11).
        m.Hold = true;
        m.CurrentPath = "two.wav";
        m.Start(70);
        m.Loaded();
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Playing && rig.Service.Snapshot.Title == "two" &&
              rig.Service.LastPlaybackError is null && rig.Service.Snapshot.FailureDetail is null,
            $"Listed sibling 70 must play without inheriting prior sibling cause: state={rig.Service.Snapshot.State} err={rig.Service.LastPlaybackError}");
    }

    private static async Task PlaylistLastChildStaysFaultedAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var root = m.LastEntry;
        m.Start(root);
        m.Redirect(root, 81);
        m.Start(81);
        m.FailWith(81, -83);
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Faulted && rig.Service.Snapshot.FailureDetail?.Contains("error=-83 ") == true,
            "Failed child enters Faulted with its own detail");
        // Subsequent idle polls must preserve Faulted (IRV-12).
        await m.DrainedAsync(4);
        Check(rig.Service.Snapshot.State == PlaybackState.Faulted && rig.Service.Snapshot.FailureDetail?.Contains("error=-83 ") == true,
            $"Faulted state must persist across idle polls: state={rig.Service.Snapshot.State} detail={rig.Service.Snapshot.FailureDetail}");
    }

    private static async Task DroppedLogMessagesKeepLoadFailedAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        var a = await rig.OpenAsync();
        m.Start(a);
        m.Hold = false;
        await m.DrainedAsync();
        m.Log("warn", "overflow", "log message buffer overflow: 12 messages skipped");
        await m.DrainedAsync();
        Check(Incomplete(rig.Runtime), $"Dropped log messages mark evidence incomplete: {rig.Runtime}");
        m.FailWith(a, -51);
        await m.DrainedAsync();
        // Dropped log messages cannot hide file-loaded, so LoadFailed stands (IRV-15).
        Check(rig.Runtime.State == BluRayRuntimeState.LoadFailed && Incomplete(rig.Runtime),
            $"Dropped log messages must not withhold LoadFailed: {rig.Runtime}");
    }

    private static async Task EventLossBeforeStartResetsAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        var a = await rig.OpenAsync();
        m.Overflow();
        m.Hold = false;
        await m.DrainedAsync();
        Check(Incomplete(rig.Runtime), $"Event loss before start marks evidence incomplete: {rig.Runtime}");
        m.Start(a);
        await m.DrainedAsync();
        m.FailWith(a, -41);
        await m.DrainedAsync();
        // The load's own start-file resets earlier event loss (IRV-16).
        Check(rig.Runtime.State == BluRayRuntimeState.LoadFailed && !Incomplete(rig.Runtime),
            $"Event loss before owning start-file must reset at start-file: {rig.Runtime}");
    }

    private static async Task RejectUnknownRedirectAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Hold = true;
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        m.Start(m.LastEntry);
        m.Redirect(m.LastEntry, 70, 93);
        m.Start(71);
        m.Loaded();
        m.FailWith(71, -20);
        m.Hold = false;
        await m.DrainedAsync();
        Check(rig.Service.Snapshot.State == PlaybackState.Loading && rig.Service.LastPlaybackError is null, "Neither adjacency nor numeric range proves membership");
    }
}
