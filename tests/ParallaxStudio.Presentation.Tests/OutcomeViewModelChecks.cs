using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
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

        // R4R-D1: delayed local-file loads (still Loading after the 3 s navigation wait) must
        // complete presentation and resume once when the owning Playing snapshot arrives, while
        // Stop, replacement, delayed failure and late events remain isolated.
        passed += await RunDelayedFileLoadChecksAsync(Require);
        return passed;
    }

    private static async Task<int> RunDelayedFileLoadChecksAsync(Action<bool, string> require)
    {
        const string slowFile = @"C:\presentation-fixture\slow.mkv";
        const string secondFile = @"C:\presentation-fixture\second.mkv";
        var extra = 0;
        void Assert(bool ok, string msg) { require(ok, msg); extra++; }

        static (MainViewModel Vm, PlaybackDouble Backend, ResumeDouble Resume) NewSlowRig()
        {
            var playback = System.Reflection.DispatchProxy.Create<ParallaxStudio.Core.Services.IPlaybackService, PlaybackDouble>();
            var backend = (PlaybackDouble)(object)playback;
            var resume = new ResumeDouble();
            var vm = new MainViewModel(playback, new SettingsDouble(), resume, new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble())
            {
                OnlineArtworkEnabled = false
            };
            return (vm, backend, resume);
        }

        static async Task<bool> TryWaitAsync(Func<bool> condition, int timeoutMs = 800)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) return false;
                await Task.Delay(20);
            }
            return true;
        }

        // R5R-D2 / X03: B is waiting to open, so A's poll is still the current snapshot.
        {
            var (vm, backend, resume) = NewSlowRig();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                backend.Tracks = Tracks("24 fps", "aac");
                var a = Playing(slowFile, "A") with { RequestId = 1 };
                var b = Playing(secondFile, "B") with { RequestId = 2 };
                backend.Publish(a);
                await vm.OpenPathAsync(slowFile);
                backend.Publish(a with { Position = TimeSpan.FromSeconds(1000) });
                Assert(resume.Entries[slowFile].PositionSeconds == 1000, "A must save its own checkpoint");
                resume.Entries[secondFile] = new ResumeEntry(secondFile, 300, 3600, DateTimeOffset.UtcNow);
                backend.FileOpenBarrier = gate.Task;
                var opening = vm.OpenPathAsync(secondFile);
                Assert(!opening.IsCompleted, "B must still be waiting for the playback gate");
                backend.Publish(a with { Position = TimeSpan.FromSeconds(1001) });
                var stored = resume.Entries[secondFile].PositionSeconds;
                backend.Publish(b);
                gate.SetResult();
                await opening;
                Assert(stored == 300 && backend.SeekPositions.SequenceEqual(new[] { 300d }),
                    $"R5R-D2: expected B saved/seek=300; saved={stored}, seeks={string.Join(",", backend.SeekPositions)}");
                backend.Publish(b with { State = PlaybackState.Paused, Position = TimeSpan.FromSeconds(400) });
                Assert(resume.Entries[secondFile].PositionSeconds == 400, "Pause must save B");
                backend.Publish(b with { Position = TimeSpan.FromSeconds(401) });
                vm.StopCommand.Execute(null);
                await WaitAsync(() => vm.StatusText == "Playback stopped.");
                backend.Publish(b with { State = PlaybackState.Paused, Position = TimeSpan.FromSeconds(402) });
                Assert(resume.Entries[secondFile].PositionSeconds == 401 && resume.Entries[slowFile].PositionSeconds == 1000,
                    "Stop must force B's last checkpoint, reject subsequent polls and preserve A");
            }
            finally { gate.TrySetResult(); await vm.ShutdownAsync(); }
        }

        // A periodic save must not mask a missing forced save: move within the ten-second window.
        foreach (var action in new[] { "normal", "command", "missing", "disc", "terminal", "reopened" })
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                backend.Tracks = Tracks("24 fps", "aac");
                var a = Playing(slowFile, "A") with { RequestId = 51 };
                backend.Publish(a);
                await vm.OpenPathAsync(slowFile);
                backend.Publish(a with { Position = TimeSpan.FromSeconds(100) });
                var saved = new ResumeEntry(secondFile, 300, 3600, DateTimeOffset.UtcNow);
                resume.Entries[secondFile] = saved;
                switch (action)
                {
                    case "command":
                        // The service reports the refusal to the caller, not as an end-file event.
                        backend.SeekGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        backend.SeekGate.SetException(new InvalidOperationException("seek refused"));
                        await vm.CommitSeekAsync(200);
                        Assert(vm.StatusText == "seek refused", "The control error must reach the caller");
                        break;
                    case "missing":
                        backend.OpenFailure = new System.IO.FileNotFoundException("missing B");
                        await vm.OpenPathAsync(secondFile);
                        Assert(vm.StatusText == "missing B", "B must be refused before replacing A");
                        break;
                    case "disc":
                        backend.OpenFailure = new InvalidOperationException("synthetic refusal");
                        vm.PlayDiscCommand.Execute(ProtectedDiscA);
                        await WaitAsync(() => backend.BluRayOpens == 1 && vm.StatusText.Contains("could not be opened"));
                        break;
                    case "terminal":
                        backend.Publish(a with { State = PlaybackState.Faulted, Position = TimeSpan.FromSeconds(250) });
                        break;
                    case "reopened":
                        backend.Publish(a with { RequestId = 52 });
                        await vm.OpenPathAsync(slowFile);
                        break;
                }
                // A terminal request cannot re-acquire ownership. Nor can a previous ID for the same path.
                backend.Publish(a with { Position = TimeSpan.FromSeconds(400) });
                Assert(resume.Entries[slowFile].PositionSeconds == 100, $"{action}: expected original checkpoint before close");
                await vm.ShutdownAsync();
                var expected = action is "terminal" or "reopened" ? 100 : 400;
                Assert(resume.Entries[slowFile].PositionSeconds == expected && resume.Entries[secondFile] == saved,
                    $"{action}: shutdown must save only active A; expected {expected}, got {resume.Entries[slowFile].PositionSeconds}");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // No checkpoint is eligible until lookup and any resume seek have both completed.
        foreach (var lookup in new[] { true, false })
        {
            var (vm, backend, resume) = NewSlowRig();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                backend.Tracks = Tracks("24 fps", "aac");
                var saved = new ResumeEntry(slowFile, 120, 3600, DateTimeOffset.UtcNow);
                resume.Entries[slowFile] = saved;
                if (lookup) { resume.LookupEntered = entered; resume.LookupGate = gate; }
                else { backend.SeekEntered = entered; backend.SeekGate = gate; }
                var a = Playing(slowFile, "A") with { RequestId = 53 };
                backend.Publish(a);
                var opening = vm.OpenPathAsync(slowFile);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                backend.Publish(a with { State = PlaybackState.Paused, Position = TimeSpan.FromSeconds(500) });
                await vm.ShutdownAsync();
                gate.TrySetResult();
                await opening;
                Assert(resume.Entries[slowFile] == saved && (lookup ? backend.SeekTokens.Count == 0 : backend.SeekTokens.Single().IsCancellationRequested),
                    $"Shutdown during resume {(lookup ? "lookup" : "seek")} must cancel the open and preserve 120");
            }
            finally { gate.TrySetResult(); await vm.ShutdownAsync(); }
        }

        // Exercise forced writes and end-of-file removal while a replacement has no owner.
        foreach (var action in new[] { "stop", "cancel", "fail", "shutdown", "replace", "ended", "accepted", "overlap" })
        {
            var (vm, backend, resume) = NewSlowRig();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                backend.Tracks = Tracks("24 fps", "aac");
                var a = Playing(slowFile, "A") with { RequestId = 31 };
                backend.Publish(a);
                await vm.OpenPathAsync(slowFile);
                backend.Publish(a with { Position = TimeSpan.FromSeconds(1000) });
                var saved = new ResumeEntry(secondFile, 300, 3600, DateTimeOffset.UtcNow);
                resume.Entries[secondFile] = saved;
                backend.FileOpenBarrier = gate.Task;
                var opening = vm.OpenPathAsync(secondFile);
                switch (action)
                {
                    case "stop":
                        vm.StopCommand.Execute(null);
                        await WaitAsync(() => vm.StatusText == "Playback stopped.");
                        break;
                    case "ended":
                        backend.Publish(a with { State = PlaybackState.Faulted });
                        backend.Publish(a);
                        gate.SetException(new InvalidOperationException("refused after A ended"));
                        break;
                    case "accepted":
                        backend.Publish(Playing(secondFile, "B") with { RequestId = 32, State = PlaybackState.Loading });
                        gate.SetException(new InvalidOperationException("failed after submission"));
                        break;
                    case "overlap":
                        backend.FileOpenBarrier = Task.FromException(new InvalidOperationException("second refusal"));
                        await vm.OpenPathAsync(secondFile);
                        break;
                    case "cancel": gate.SetCanceled(); break;
                    case "fail": gate.SetException(new InvalidOperationException("load failed")); break;
                    case "shutdown": await vm.ShutdownAsync(); break;
                    case "replace":
                        // Retry A under a new request, then let B's cancelled open finish last.
                        backend.FileOpenBarrier = null;
                        backend.Publish(a with { RequestId = 33 });
                        await vm.OpenPathAsync(slowFile);
                        break;
                }
                gate.TrySetResult();
                await opening;
                backend.Publish(a with { State = PlaybackState.Paused, Position = TimeSpan.FromSeconds(1001) });
                var retained = action is "cancel" or "fail" or "overlap";
                Assert(resume.Entries[secondFile] == saved && resume.Entries[slowFile].PositionSeconds == (retained ? 1001 : 1000),
                    $"{action}: only a refused open with A still active can checkpoint A");
                backend.Publish(a with { State = PlaybackState.Stopped, Position = a.Duration });
                Assert(resume.Entries[secondFile] == saved && resume.Entries.ContainsKey(slowFile) == !retained,
                    $"{action}: only the active owner can clear A at completion");
                if (action == "replace")
                {
                    backend.Publish(a with { RequestId = 33, State = PlaybackState.Stopped, Position = a.Duration });
                    Assert(!resume.Entries.ContainsKey(slowFile) && resume.Entries[secondFile] == saved,
                        "Only the current request may clear A at completion");
                }
            }
            finally { gate.TrySetResult(); await vm.ShutdownAsync(); }
        }

        // 1. Delayed load with saved resume entry completes and seeks exactly once (explicit behavioral assertion).
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 10 });
                await vm.OpenPathAsync(slowFile); // finishes after 10x300ms while still Loading
                Assert(backend.SeekPositions.Count == 0, "No resume seek before Playing");
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 10 });
                var resumed = await TryWaitAsync(() => vm.StatusText.StartsWith("Playback resumed at 02:00", StringComparison.Ordinal));
                Assert(resumed && vm.StatusText.StartsWith("Playback resumed at 02:00", StringComparison.Ordinal) && backend.SeekPositions.Count == 1,
                    $"Delayed load must complete presentation and resume once, got status='{vm.StatusText}' seeks={backend.SeekPositions.Count}");
                // Second Playing snapshot for the same request must not trigger a second resume seek.
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 10, Position = TimeSpan.FromSeconds(121) });
                await Task.Delay(100);
                Assert(backend.SeekPositions.Count == 1, $"Delayed load must resume exactly once, got {backend.SeekPositions.Count}");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 2. Delayed load without saved resume entry updates status to Playback active with zero seeks.
        {
            var (vm, backend, _) = NewSlowRig();
            try
            {
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 11 });
                await vm.OpenPathAsync(slowFile);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 11 });
                var active = await TryWaitAsync(() => vm.StatusText.StartsWith("Playback active", StringComparison.Ordinal));
                Assert(active && vm.StatusText.StartsWith("Playback active", StringComparison.Ordinal),
                    $"Delayed load without resume must reach Playback active, got status='{vm.StatusText}'");
                Assert(backend.SeekPositions.Count == 0, "No resume seek when no resume entry exists");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 3. Stop during pending loading revokes deferred completion; late Playing is ignored.
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 12 });
                await vm.OpenPathAsync(slowFile);
                vm.StopCommand.Execute(null);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Stopped, RequestId = 13 });
                await WaitAsync(() => vm.StatusText == "Playback stopped.");
                backend.PublishStale(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 12 });
                await Task.Delay(100);
                Assert(vm.StatusText == "Playback stopped." && backend.SeekPositions.Count == 0,
                    $"Stop must cancel pending completion: status='{vm.StatusText}' seeks={backend.SeekPositions.Count}");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 4. Replacement during pending loading revokes old resume and presents only replacement.
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 14 });
                await vm.OpenPathAsync(slowFile);
                backend.Publish(Playing(secondFile, "second") with { State = PlaybackState.Playing, RequestId = 15 });
                await vm.OpenPathAsync(secondFile);
                backend.PublishStale(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 14 });
                await Task.Delay(100);
                Assert(vm.StatusText.StartsWith("Playback active", StringComparison.Ordinal) && backend.SeekPositions.Count == 0,
                    $"Replacement must not inherit old resume: status='{vm.StatusText}' seeks={backend.SeekPositions.Count}");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 5. Delayed failure presents File loading failed and never resumes.
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 16 });
                await vm.OpenPathAsync(slowFile);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Faulted, RequestId = 16, FailureDetail = "delayed fault" });
                await WaitAsync(() => vm.StatusText == "File loading failed: delayed fault");
                Assert(backend.SeekPositions.Count == 0, "Delayed failure must not seek");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 6. N-1: Stopping the owning request cancels its in-flight resume seek token.
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                backend.SeekEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.SeekGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 20 });
                await vm.OpenPathAsync(slowFile);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 20 });
                await backend.SeekEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert(backend.SeekTokens.Count == 1 && backend.SeekTokens[0].CanBeCanceled && !backend.SeekTokens[0].IsCancellationRequested,
                    "Resume seek must receive the owning request's cancellable token");
                var seekToken = backend.SeekTokens[0];
                vm.StopCommand.Execute(null);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Stopped, RequestId = 21 });
                await WaitAsync(() => vm.StatusText == "Playback stopped.");
                Assert(seekToken.IsCancellationRequested, "Stopping the request must cancel its in-flight resume seek token");
                backend.SeekGate.TrySetCanceled(seekToken);
                await Task.Delay(100);
                Assert(vm.StatusText == "Playback stopped.", $"Stopped status must hold after cancelled seek, got '{vm.StatusText}'");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 7. N-2: Replacement during asynchronous resume lookup prevents issuing a resume seek.
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                resume.LookupEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                resume.LookupGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 22 });
                await vm.OpenPathAsync(slowFile);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Playing, RequestId = 22 });
                await resume.LookupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                // Replace with secondFile (no resume entry) while slowFile's resume lookup is still in flight.
                resume.LookupEntered = null;
                var gate = resume.LookupGate;
                resume.LookupGate = null;
                backend.Publish(Playing(secondFile, "second") with { State = PlaybackState.Playing, RequestId = 23 });
                await vm.OpenPathAsync(secondFile);
                gate.TrySetResult();
                await Task.Delay(150);
                Assert(backend.SeekPositions.Count == 0,
                    $"Replacement during async resume lookup must not issue a resume seek, got {backend.SeekPositions.Count}");
                Assert(vm.StatusText.StartsWith("Playback active", StringComparison.Ordinal),
                    $"Replacement status must remain Playback active, got '{vm.StatusText}'");
            }
            finally { await vm.ShutdownAsync(); }
        }

        // 8. N-3: Delayed load that arrives Paused still completes presentation and resumes once.
        {
            var (vm, backend, resume) = NewSlowRig();
            try
            {
                resume.Entries[slowFile] = new ResumeEntry(slowFile, 120, 7459, DateTimeOffset.UtcNow);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Loading, RequestId = 24 });
                await vm.OpenPathAsync(slowFile);
                backend.Publish(Playing(slowFile, "slow") with { State = PlaybackState.Paused, RequestId = 24 });
                var resumed = await TryWaitAsync(() => vm.StatusText.StartsWith("Playback resumed at 02:00", StringComparison.Ordinal));
                Assert(resumed && vm.StatusText.StartsWith("Playback resumed at 02:00", StringComparison.Ordinal) && backend.SeekPositions.Count == 1,
                    $"Delayed load arriving Paused must complete presentation and resume once, got status='{vm.StatusText}' seeks={backend.SeekPositions.Count}");
            }
            finally { await vm.ShutdownAsync(); }
        }

        return extra;
    }
}
