using System.IO;
using System.Reflection;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure;
using ParallaxStudio.Infrastructure.Persistence;

/// <summary>Holds a native stop open, so that another open can arrive while a service waits for it.</summary>
public class HandoffPlayback : PlaybackDouble
{
    public TaskCompletionSource? StopGate { get; set; }
    public bool HonorsStopToken { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name != "StopAsync") return base.Invoke(method, args);
        base.Invoke(method, args);
        return StopAsync((CancellationToken)args![0]!);
    }

    private async Task StopAsync(CancellationToken token)
    {
        if (StopGate is { } gate) await (HonorsStopToken ? gate.Task.WaitAsync(token) : gate.Task);
        Publish(Snapshot with { State = PlaybackState.Stopped, Position = TimeSpan.Zero, Duration = TimeSpan.Zero });
    }
}

internal static partial class ViewModelChecks
{
    private const string HandoffFile = @"C:\presentation-fixture\handoff.mkv";

    private static PlaybackSnapshot HandoffAt(double position, PlaybackState state = PlaybackState.Playing) =>
        new(state, HandoffFile, "Handoff", TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(3600), 68, false);

    private static async Task WithHandoffAsync(Func<MainViewModel, HandoffPlayback, ResumeDouble, StreamingServiceEntry, Task> checks)
    {
        var root = Path.Combine(Path.GetTempPath(), "ParallaxStudio-PX512-Tests-" + Guid.NewGuid().ToString("N")[..8]);
        var logger = new RecordingLogger();
        var proxy = System.Reflection.DispatchProxy.Create<IPlaybackService, HandoffPlayback>();
        var resume = new ResumeDouble();
        var vm = new MainViewModel(proxy, new SettingsDouble(), resume, new DiscDouble(), logger, new FilePickerService(), new ProtectionDouble(),
            new JsonStreamingServiceStore(new AppPaths(root), logger));
        try
        {
            await vm.InitializeViewAsync();
            await checks(vm, (HandoffPlayback)(object)proxy, resume, await vm.AddStreamingServiceAsync("Service", "https://service.example/"));
        }
        finally
        {
            await vm.ShutdownAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>PX-511 N1: opening a service must save the film's position, as the Stop button does.</summary>
    public static async Task<int> RunServiceSavesResumePositionChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        foreach (var state in new[] { PlaybackState.Playing, PlaybackState.Paused })
            await WithHandoffAsync(async (vm, backend, resume, service) =>
            {
                backend.Publish(HandoffAt(600));
                await vm.OpenPathAsync(HandoffFile);
                backend.Publish(HandoffAt(700)); // the periodic checkpoint; the next is due ten seconds later
                Check(resume.Entries[HandoffFile].PositionSeconds == 700, "Precondition: periodic checkpoint");
                backend.Publish(HandoffAt(709, state));
                await vm.OpenStreamingServiceAsync(service);
                Check(vm.IsStreamingServiceActive, "The service must open");
                Check(resume.Entries[HandoffFile].PositionSeconds == 709, $"N1 ({state}): saved {resume.Entries[HandoffFile].PositionSeconds}, not the position at the switch");
            });
        return passed;
    }

    /// <summary>PX-511 N2: media opened while a service waits for native playback to stop wins; both must never be live.</summary>
    public static async Task<int> RunServiceYieldsToNewerOpenChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        foreach (var honorsToken in new[] { false, true })
        foreach (var kind in new[] { "file", "network", "disc" })
            await WithHandoffAsync(async (vm, backend, resume, service) =>
            {
                var activations = 0;
                vm.StreamingServiceActivationRequested += (_, _) => activations++;
                backend.Publish(HandoffAt(100));
                backend.HonorsStopToken = honorsToken;
                backend.StopGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var opening = vm.OpenStreamingServiceAsync(service);
                await Task.Delay(30);
                Check(backend.Stops == 1 && !opening.IsCompleted, "Precondition: the service waits for the stop");
                if (kind == "file") _ = vm.OpenPathAsync(HandoffFile);
                else if (kind == "network") _ = vm.OpenNetworkAsync(new Uri("https://media.example/live.m3u8"));
                else vm.PlayDiscCommand.Execute(new DiscSource(@"E:\", "DISC", DiscKind.Dvd, true));
                await Task.Delay(30);
                backend.StopGate.SetResult();
                await opening;
                Check(!vm.IsStreamingServiceActive && activations == 0, $"N2 ({kind}): the service opened over newer native media");
                Check(!vm.StatusText.Contains("Could not stop", StringComparison.Ordinal), $"N2 ({kind}): giving way is not an error: {vm.StatusText}");
                await vm.OpenStreamingServiceAsync(service);
                Check(vm.IsStreamingServiceActive && activations == 1, $"N2 ({kind}): the service must still open when asked again");
            });
        return passed;
    }
}
