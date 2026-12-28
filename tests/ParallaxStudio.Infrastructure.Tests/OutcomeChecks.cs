using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] OutcomeChecks =>
    [
        ("R4: ordered identified failure independent of log timing", OrderedFailureAsync),
        ("R4: uncertainty wording and full severity marks", DiagnosticOwnershipAsync),
        ("R4: non-expiring diagnostic isolation", Sync(ArbitraryDelay)),
        ("R4: playlist parent, sibling and replacement ownership", PlaylistOwnershipAsync),
        ("R4: playlist stopped before redirect, retry stays isolated", PlaylistCancelledAsync),
        ("R4: unowned redirect cannot adopt the next start", RejectUnknownRedirectAsync)
    ];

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
