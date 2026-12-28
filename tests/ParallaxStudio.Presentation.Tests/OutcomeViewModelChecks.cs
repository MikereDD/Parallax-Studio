using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;

internal static partial class ViewModelChecks
{
    public static async Task<int> RunOutcomeChecksAsync()
    {
        int passed = 0;
        void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
            passed++;
        }
        const string file = @"C:\presentation-fixture\broken.mkv";
        const string cause = "Media ended. reason=4, error=-17 (unrecognized file format).";
        foreach (var step in new[] { "broken", "stop", "retry", "success", "cancel", "own" })
        {
            var protection = new ProtectionDouble { State = LibMmbdProviderState.Staged };
            protection.Discs[@"P:\"] = new(BluRayProtection.Protected, "fixture", "bd:film-a");
            var (vm, backend) = NewNoticeViewModel(protection, []);
            var trail = new List<string>();
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.StatusText)) trail.Add(vm.StatusText); };
            try
            {
                var disc = Playing("Blu-ray disc • P:\\", "Film A");
                backend.Publish(disc with { State = PlaybackState.Loading });
                vm.PlayDiscCommand.Execute(ProtectedDiscA);
                await WaitAsync(() => backend.BluRayOpens == 1);
                trail.Clear();
                if (step == "own")
                {
                    backend.LastPlaybackError = "disc-specific error";
                    backend.Publish(disc with { State = PlaybackState.Faulted });
                }
                else if (step is "stop" or "retry")
                {
                    vm.StopCommand.Execute(null);
                    backend.Publish(disc with { State = PlaybackState.Stopped });
                    await WaitAsync(() => vm.StopCommand.CanExecute(null));
                    if (step == "retry")
                    {
                        backend.Publish(Playing(file, "retry"));
                        backend.Tracks = Tracks("24 fps", "aac");
                        await vm.OpenPathAsync(file);
                    }
                }
                else
                {
                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    backend.FileOpenBarrier = gate.Task;
                    var opening = vm.OpenPathAsync(file);
                    backend.Tracks = Tracks("24 fps", "aac");
                    backend.LastPlaybackError = step == "broken" ? cause : null;
                    backend.Publish(Playing(file, "file") with { State = step == "broken" ? PlaybackState.Faulted : PlaybackState.Playing });
                    if (step == "cancel") gate.SetCanceled(); else gate.SetResult();
                    await opening;
                }
                await WaitAsync(() => vm.PlayDiscCommand.CanExecute(ProtectedDiscA));
                var history = string.Join(" | ", trail);
                if (step == "own")
                    Require(vm.StatusText.Contains("Blu-ray loading failed") && vm.StatusText.Contains("disc-specific error"), history);
                else
                    Require(!trail.Any(s => s.Contains("Blu-ray loading failed")), step + ": " + history);
                if (step == "broken") Require(vm.StatusText.Contains("File loading failed") && vm.StatusText.Contains("error=-17"), history);
                if (step == "stop") Require(vm.StatusText == "Playback stopped.", history);
                if (step == "cancel") Require(!trail.Any(x => x.Contains("failed", StringComparison.OrdinalIgnoreCase)) && vm.StatusText.Contains("cancel", StringComparison.OrdinalIgnoreCase), history);
                if (step is "success" or "retry") Require(vm.StatusText.Contains("Playback active"), history);
            }
            finally { await vm.ShutdownAsync(); }
        }
        // The second request reuses exactly the same source. Neither the old continuation
        // nor a queued event from it may overwrite the successful replacement.
        var (player, service) = NewNoticeViewModel(new ProtectionDouble(), []);
        try
        {
            var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.FileOpenBarrier = blocked.Task;
            var prior = player.OpenPathAsync(file);
            service.FileOpenBarrier = null;
            service.Tracks = Tracks("24 fps", "aac");
            service.Publish(Playing(file, "second") with { RequestId = 42 });
            await player.OpenPathAsync(file);
            var active = player.StatusText;
            service.PublishStale(Playing(file, "first") with { State = PlaybackState.Faulted, RequestId = 41, FailureDetail = "old" });
            blocked.SetException(new InvalidOperationException("stale failure"));
            await prior;
            Require(player.StatusText == active && active.Contains("Playback active"), "Late exception replaced a successful retry");
            service.LastPlaybackError = "wrong separate property";
            service.Publish(Playing(file, "second") with { State = PlaybackState.Faulted, RequestId = 42, FailureDetail = "owned failure" });
            Require(player.StatusText == "File loading failed: owned failure", "Outcome must read the cause in its own snapshot");
        }
        finally { await player.ShutdownAsync(); }
        return passed;
    }
}
