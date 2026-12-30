using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ParallaxStudio.App;
using ParallaxStudio.App.Common;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

internal static partial class ViewModelChecks
{
    private const string StreamSource = "Network stream • https://media.example.com";
    private static readonly Uri StreamAddress = new("https://media.example.com/a.mp4?token=QUERYSECRET");

    private sealed class RecordingLogger : IAppLogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public Task InfoAsync(string message, CancellationToken token = default) { Lines.Enqueue(message); return Task.CompletedTask; }
        public Task WarningAsync(string message, CancellationToken token = default) { Lines.Enqueue(message); return Task.CompletedTask; }
        public Task ErrorAsync(string message, Exception? exception = null, CancellationToken token = default) { Lines.Enqueue(message + exception?.Message); return Task.CompletedTask; }
    }

    private static PlaybackSnapshot Stream(PlaybackState state, long request = 7, double position = 0, double length = 0, NetworkStreamState? network = null) =>
        new(state, StreamSource, "media.example.com", TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(length), 68, false)
        { RequestId = request, Network = network ?? new NetworkStreamState(request) { HasFixedDuration = length > 0, CanSeek = length > 0 } };

    public static async Task<int> RunNetworkStreamChecksAsync(string[] args)
    {
        var passed = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            passed++;
        }

        await StreamPresentationAsync(Check);
        SeekConfirmationLogicChecks(Check);
        await StreamSeekingAsync(Check);
        await StreamPrivacyAsync(Check);
        await StreamResumeIsolationAsync(Check);
        await StreamEntryPointsAsync(Check);
        DialogChecks(Check);
        var preview = Array.IndexOf(args, "--preview") is >= 0 and var index && index + 1 < args.Length ? args[index + 1] : null;
        await StreamLayoutAsync(Check, preview);
        return passed;
    }

    private static async Task<(MainViewModel Vm, PlaybackDouble Backend, ResumeDouble Resume, SettingsDouble Settings, RecordingLogger Log)> NewStreamViewModelAsync()
    {
        var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
        var (resume, settings, log) = (new ResumeDouble(), new SettingsDouble(), new RecordingLogger());
        var vm = new MainViewModel(playback, settings, resume, new DiscDouble(), log, new FilePickerService(), new ProtectionDouble());
        await vm.InitializeViewAsync();
        return (vm, (PlaybackDouble)(object)playback, resume, settings, log);
    }

    private static async Task StreamPresentationAsync(Action<bool, string> check)
    {
        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        try
        {
            backend.Publish(Stream(PlaybackState.Loading));
            await vm.OpenNetworkAsync(StreamAddress);
            check(backend.NetworkOpens.Single() == StreamAddress, "The address must reach the playback service");
            check(vm.StatusText == "Connecting to media.example.com..." && vm.NowPlayingStateText == "LOADING", $"Loading: {vm.StatusText}");
            check(vm.StopCommand.CanExecute(null) && vm.OpenNetworkStreamCommand.CanExecute(null) && vm.OpenCommand.CanExecute(null), "Stop and another open must stay available while a stream loads");
            check(!vm.CanSeek, "Seeking must wait until it is known to work");

            backend.Publish(Stream(PlaybackState.Playing, position: 14));
            check(vm.StatusText == "Stream playing." && vm.NowPlayingStateText == "PLAYING", vm.StatusText);
            check(vm.DurationText == "--:--" && vm.ProgressText == "Live or unknown length" && vm.RemainingText.Length == 0, $"No length may be invented: {vm.DurationText}, {vm.ProgressText}");
            check(vm.ScrubPosition == 0 && vm.NowPlayingProgress == 0 && vm.PositionText == "00:14", "The timeline must not suggest a position in an unknown length");
            check(vm.MediaDetails.All(row => row.Label != "Runtime") && vm.MediaBadges.FirstOrDefault() == "Network", "Details of a live stream");

            backend.Publish(Stream(PlaybackState.Playing, position: 15, network: new NetworkStreamState(7) { IsBuffering = true }));
            check(vm.StatusText == "Buffering..." && vm.NowPlayingStateText == "BUFFERING" && vm.PlayPauseText == "Pause", "Buffering is shown, and it is not a pause");
            backend.Publish(Stream(PlaybackState.Playing, position: 16));
            check(vm.StatusText == "Stream playing." && vm.NowPlayingStateText == "PLAYING", "Recovery");
            backend.Publish(Stream(PlaybackState.Paused, position: 16));
            check(vm.StatusText == "Stream paused." && vm.PlayPauseText == "Play", "A pause by the user");

            foreach (var (ending, text) in new[]
                     {
                         (NetworkStreamEnding.Finished, "Playback finished."), (NetworkStreamEnding.Ended, "The stream ended."),
                         (NetworkStreamEnding.EndedEarly, "Playback stopped before the end. The connection may have been lost.")
                     })
            {
                backend.Publish(Stream(PlaybackState.Playing, position: 20));
                backend.Publish(Stream(PlaybackState.Stopped, network: new NetworkStreamState(7) { Ending = ending }));
                check(vm.StatusText == text && !vm.HasActiveMedia && vm.NowPlayingStateText == "READY", $"{ending}: {vm.StatusText}");
            }

            backend.LastPlaybackError = "The server did not start the stream within 45 seconds.";
            backend.Publish(Stream(PlaybackState.Loading, request: 8));
            await vm.OpenNetworkAsync(StreamAddress);
            backend.Publish(Stream(PlaybackState.Faulted, request: 7));
            check(vm.StatusText.StartsWith("Connecting", StringComparison.Ordinal), "A failure of an earlier request must not be shown");
            backend.Publish(Stream(PlaybackState.Faulted, request: 8));
            check(vm.StatusText == backend.LastPlaybackError, $"The reason must be shown as it is: {vm.StatusText}");

            // A failure that arrives before the open call returns.
            backend.Publish(Stream(PlaybackState.Faulted, request: 9));
            await vm.OpenNetworkAsync(StreamAddress);
            check(vm.StatusText == backend.LastPlaybackError, "An early failure must not be lost");
            backend.LastPlaybackError = null;

            // A second stream from the same server is new media.
            backend.Tracks = Tracks("1920×1080 • 24 fps", "aac");
            backend.Publish(Stream(PlaybackState.Playing, request: 10, position: 1));
            await WaitAsync(() => vm.AudioTracks.Count > 0);
            backend.Tracks = [];
            backend.Publish(Stream(PlaybackState.Playing, request: 11, position: 1));
            check(vm.AudioTracks.Count == 0, "Tracks of the previous stream must not stay");

            const string file = @"C:\presentation-fixture\local.mkv";
            backend.Publish(Playing(file, "Local film") with { RequestId = 12, Position = TimeSpan.FromMinutes(1) });
            check(vm.CanSeek && vm.DurationSeconds == 3600 && vm.DurationText != "--:--", $"Local files keep their timeline: {vm.DurationText}");
            check(vm.ScrubPosition == 60, "Local position");
        }
        finally { await vm.ShutdownAsync(); }
    }

    private static void SeekConfirmationLogicChecks(Action<bool, string> check)
    {
        static PlaybackSnapshot At(PlaybackState state, double pos, double speed = 1, bool seeking = false, bool buffering = false) =>
            new(state, StreamSource, "media.example.com", TimeSpan.FromSeconds(pos), TimeSpan.FromSeconds(600), 68, false)
            {
                RequestId = 7,
                Network = new NetworkStreamState(7) { HasFixedDuration = true, CanSeek = true, PlaybackSpeed = speed, IsSeeking = seeking, IsBuffering = buffering }
            };

        // Non-moving short forward seeks must never be confirmed by linear playback across speeds.
        foreach (var (speed, reportedSpeed) in new[] { (1.0, 1.0), (0.5, 0.5), (2.0, 2.0), (2.0, 1.0) })
        {
            var c = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Playing, 10, reportedSpeed), 15);
            var pos = 10.0;
            for (var tick = 0; tick < 60; tick++)
            {
                pos += speed * 0.25;
                check(!c.Observe(At(PlaybackState.Playing, pos, reportedSpeed), 0.25), $"Linear playback at {speed}x (reported {reportedSpeed}x) must not confirm a +5s seek");
            }
            check(c.ReachedWithoutJump, $"Linear playback at {speed}x should record ReachedWithoutJump");
        }

        // Non-moving forward seek interrupted by buffering still must not confirm.
        {
            var c = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Playing, 10), 15);
            check(!c.Observe(At(PlaybackState.Playing, 10.25), 0.25), "Tick 1");
            check(!c.Observe(At(PlaybackState.Playing, 10.25, buffering: true), 0.25), "Buffering");
            check(!c.Observe(At(PlaybackState.Playing, 10.50), 0.25), "Recovered without jump");
            for (var t = 0; t < 24; t++)
                check(!c.Observe(At(PlaybackState.Playing, 10.50 + (t + 1) * 0.25), 0.25), "Linear drift after buffering must not confirm");
        }

        // Non-moving paused seek and non-moving backward seek must not confirm.
        {
            var paused = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Paused, 10), 15);
            for (var t = 0; t < 20; t++) check(!paused.Observe(At(PlaybackState.Paused, 10), 0.25), "Non-moving paused seek");
            check(!paused.ReachedWithoutJump, "Stationary paused stream never reached target");

            var back = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Playing, 20), 15);
            for (var t = 0; t < 20; t++) check(!back.Observe(At(PlaybackState.Playing, 20 + (t + 1) * 0.25), 0.25), "Non-moving backward seek");
        }

        // Genuine forward and backward seeks across speeds (0.5x, 1x, 2x) must confirm.
        foreach (var speed in new[] { 0.5, 1.0, 2.0 })
        {
            var fwd = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Playing, 10, speed), 15);
            check(fwd.Observe(At(PlaybackState.Playing, 15 + speed * 0.25, speed), 0.25), $"Genuine +5s forward seek at {speed}x must confirm");

            var back = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Playing, 20, speed), 15);
            check(back.Observe(At(PlaybackState.Playing, 15 + speed * 0.25, speed), 0.25), $"Genuine -5s backward seek at {speed}x must confirm");
        }

        // Genuine paused forward and backward seeks must confirm.
        {
            var pausedFwd = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Paused, 10), 15);
            check(pausedFwd.Observe(At(PlaybackState.Paused, 15), 0.25), "Paused forward seek must confirm");

            var pausedBack = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Paused, 20), 15);
            check(pausedBack.Observe(At(PlaybackState.Paused, 15), 0.25), "Paused backward seek must confirm");
        }

        // Genuine seek that buffers before settling must confirm.
        {
            var buffered = new MainViewModel.NetworkSeekConfirmation(At(PlaybackState.Playing, 10), 15);
            check(!buffered.Observe(At(PlaybackState.Playing, 15, seeking: true), 0.25), "Seeking is not yet settled");
            check(!buffered.Observe(At(PlaybackState.Playing, 15, buffering: true), 0.25), "Buffering is not yet settled");
            check(buffered.Observe(At(PlaybackState.Playing, 15.2), 0.25), "Settled jump after buffering must confirm");
        }
    }

    private static async Task StreamSeekingAsync(Action<bool, string> check)
    {
        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        try
        {
            backend.Publish(Stream(PlaybackState.Playing, position: 10));
            await vm.OpenNetworkAsync(StreamAddress);
            check(!vm.SeekBackCommand.CanExecute(null) && !vm.SeekForwardCommand.CanExecute(null), "Seek buttons must be disabled");
            check(vm.TimelineToolTip.Contains("not available"), "The disabled timeline must say why");
            TransportKeyboardShortcuts.TryHandle(vm, Key.Left);
            TransportKeyboardShortcuts.TryHandle(vm, Key.Right);
            await vm.CommitSeekAsync(100);
            await vm.SelectChapterAsync(new MediaChapter(1, "Two", TimeSpan.FromSeconds(30), false));
            check(backend.RelativeSeeks == 0 && backend.SeekPositions.Count == 0, "No way to seek may reach an unseekable stream");

            backend.Publish(Stream(PlaybackState.Playing, position: 10, length: 600));
            check(vm.CanSeek && vm.SeekForwardCommand.CanExecute(null) && vm.DurationSeconds == 600 && vm.ScrubPosition == 10, "An on-demand stream gets its timeline");
            await vm.CommitSeekAsync(100);
            check(backend.SeekPositions.SequenceEqual([100d]) && vm.StatusText == "Seeking to 01:40...", $"A seek is only requested so far: {vm.StatusText}");
            await Task.Delay(700);
            check(vm.StatusText == "Seeking to 01:40...", "The accepted command alone is not success");
            // While seeking, the engine already reports the target as its position.
            backend.Publish(Stream(PlaybackState.Playing, position: 100, network: new NetworkStreamState(7) { HasFixedDuration = true, CanSeek = true, IsSeeking = true }) with { Duration = TimeSpan.FromSeconds(600) });
            await Task.Delay(400);
            check(vm.StatusText == "Seeking to 01:40...", "The target position during a seek is not arrival");
            backend.Publish(Stream(PlaybackState.Playing, position: 100.5, length: 600));
            await WaitAsync(() => vm.StatusText == "Seeked to 01:40.");
            check(true, "Arrival is reported");

            // Genuine backward seek confirms.
            vm.SeekStepSeconds = 10;
            vm.SeekBackCommand.Execute(null);
            check(vm.StatusText == "Seeking to 01:30...", $"Backward seek requested: {vm.StatusText}");
            backend.Publish(Stream(PlaybackState.Playing, position: 90.2, length: 600));
            await WaitAsync(() => vm.StatusText == "Seeked to 01:30.");
            check(true, "Backward seek arrival is reported");

            // Genuine paused forward seek confirms.
            backend.Publish(Stream(PlaybackState.Paused, position: 10, length: 600));
            await vm.CommitSeekAsync(15);
            backend.Publish(Stream(PlaybackState.Paused, position: 15, length: 600));
            await WaitAsync(() => vm.StatusText == "Seeked to 00:15.");
            check(true, "Paused forward seek arrival is reported");

            // Non-moving short forward seek must not be falsely confirmed by linear 1x playback.
            backend.Publish(Stream(PlaybackState.Playing, position: 10, length: 600));
            vm.SeekStepSeconds = 5;
            vm.SeekForwardCommand.Execute(null);
            check(vm.StatusText == "Seeking to 00:15...", $"Short forward seek requested: {vm.StatusText}");
            for (var tick = 1; tick <= 16; tick++)
            {
                await Task.Delay(250);
                backend.Publish(Stream(PlaybackState.Playing, position: 10 + tick * 0.25, length: 600));
            }
            await Task.Delay(300);
            check(!vm.StatusText.StartsWith("Seeked", StringComparison.Ordinal), $"Linear playback must not falsely confirm a non-moving forward seek: {vm.StatusText}");

            // Stop cancels an in-flight seek confirmation without later status corruption.
            await vm.StopAndSettleAsync();
            await Task.Delay(400);
            check(vm.StatusText == "Playback stopped.", $"Stop during seek confirmation must stay stopped: {vm.StatusText}");

            // Replacement cancels an in-flight seek confirmation.
            backend.Publish(Stream(PlaybackState.Playing, position: 100, length: 600));
            await vm.OpenNetworkAsync(StreamAddress);
            backend.Publish(Stream(PlaybackState.Playing, position: 100, length: 600));
            vm.SeekStepSeconds = 10;
            vm.SeekForwardCommand.Execute(null);
            check(vm.StatusText.StartsWith("Seeking to 01:50", StringComparison.Ordinal), vm.StatusText);
            backend.Publish(Stream(PlaybackState.Loading, request: 20));
            await vm.OpenNetworkAsync(StreamAddress);
            backend.Publish(Stream(PlaybackState.Playing, request: 20, position: 110, length: 600));
            await Task.Delay(700);
            check(!vm.StatusText.StartsWith("Seeked", StringComparison.Ordinal), "A seek in a replaced stream must not be confirmed by the next one");
        }
        finally { await vm.ShutdownAsync(); }
    }

    private static async Task StreamPrivacyAsync(Action<bool, string> check)
    {
        using var fixture = new ArtworkFixture();
        fixture.WriteImage("poster.png", 100, 150);
        using var handler = new AcceptedMetadataHandler(File.ReadAllBytes(fixture.PathFor("poster.png")));
        using var http = new System.Net.Http.HttpClient(handler);
        var (vm, backend, _, settings, log) = await NewStreamViewModelAsync();
        typeof(MainViewModel).GetField("_tmdbArtworkService", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(vm, new TmdbArtworkService(http, "test-token", fixture.DirectoryPath));
        try
        {
            vm.OnlineArtworkEnabled = true;
            vm.CacheOnlineArtwork = true;
            backend.Publish(Stream(PlaybackState.Playing, position: 1, length: 600) with { Title = "Fixture film" });
            await vm.OpenNetworkAsync(StreamAddress);
            backend.Publish(Stream(PlaybackState.Playing, position: 2, length: 600) with { Title = "Another film" });
            vm.OnlineArtworkEnabled = false;
            vm.OnlineArtworkEnabled = true;
            await Task.Delay(400);
            check(handler.Calls == 0 && vm.Artwork is null && !vm.HasOverview, "A network stream must never cause an online lookup");

            backend.OpenFailure = new InvalidOperationException($"libmpv failed to open {StreamAddress}");
            await vm.OpenNetworkAsync(StreamAddress);
            backend.OpenFailure = null;
            backend.Publish(Stream(PlaybackState.Playing, position: 3, length: 600));
            var shown = string.Join('\n', vm.StatusText, vm.NowPlayingTitle, vm.SourceText, vm.SourceLocation, vm.MediaDetailsText, string.Join('\n', vm.MediaDetails));
            check(!shown.Contains("QUERYSECRET") && !shown.Contains("a.mp4"), $"The address must not be shown: {shown}");
            check(log.Lines.Any(line => line.Contains("Could not open Network stream", StringComparison.Ordinal)), "Precondition: the failure is logged");
            await vm.StopAndSettleAsync();
            check(settings.Saved is not null && !System.Text.Json.JsonSerializer.Serialize(settings.Saved).Contains("example.com"), "Settings must not contain the address");

            // Positive control: the same lookup does run for a local file.
            backend.Publish(Playing(fixture.Media, "Fixture film"));
            for (var attempt = 0; attempt < 100 && handler.Calls == 0; attempt++) await Task.Delay(25);
            check(handler.Calls > 0, "Control: a local file still uses the lookup");
        }
        finally { await vm.ShutdownAsync(); }
    }

    private static async Task StopAndSettleAsync(this MainViewModel vm)
    {
        vm.StopCommand.Execute(null);
        await WaitAsync(() => vm.StopCommand.CanExecute(null));
    }

    private static async Task StreamResumeIsolationAsync(Action<bool, string> check)
    {
        const string file = @"C:\presentation-fixture\film.mkv";
        const string list = @"C:\presentation-fixture\list.m3u";
        var (vm, backend, resume, _, _) = await NewStreamViewModelAsync();
        try
        {
            backend.Tracks = Tracks("24 fps", "aac");
            var film = Playing(file, "Film") with { RequestId = 30, Position = TimeSpan.FromMinutes(5) };
            backend.Publish(film);
            await vm.OpenPathAsync(file);
            backend.Publish(film with { State = PlaybackState.Paused, Position = TimeSpan.FromMinutes(6) });
            await WaitAsync(() => resume.Entries.ContainsKey(file));
            var saved = resume.Entries[file];

            // A stream that is refused before it replaces anything leaves the file its owner.
            backend.OpenFailure = new InvalidOperationException("refused");
            await vm.OpenNetworkAsync(StreamAddress);
            backend.OpenFailure = null;
            backend.Publish(film with { State = PlaybackState.Paused, Position = TimeSpan.FromMinutes(7) });
            await WaitAsync(() => resume.Entries[file].PositionSeconds == 420);
            check(resume.Entries.Count == 1, "The refused stream must not disturb the file's saved position");
            saved = resume.Entries[file];

            // A stream that replaces the file, plays, ends, fails and stops.
            backend.Publish(Stream(PlaybackState.Loading, request: 31));
            await vm.OpenNetworkAsync(StreamAddress);
            foreach (var state in new[] { PlaybackState.Playing, PlaybackState.Paused })
                backend.Publish(Stream(state, request: 31, position: 300, length: 3600));
            await vm.StopAndSettleAsync();
            backend.Publish(Stream(PlaybackState.Stopped, request: 31, position: 3599, length: 3600));
            backend.Publish(Stream(PlaybackState.Faulted, request: 31));
            await Task.Delay(100);
            check(resume.Entries.Count == 1 && resume.Entries[file] == saved, "A stream must neither write nor remove a saved position");

            // A local playlist that leads to a network entry owns the playlist's path.
            resume.Entries[list] = new ResumeEntry(list, 900, 3600, DateTimeOffset.UtcNow);
            backend.Publish(Stream(PlaybackState.Playing, request: 32, position: 100, length: 3600));
            await vm.OpenPathAsync(list);
            check(backend.SeekPositions.Count == 0, "A saved local position must not be applied to a network entry");
            backend.Publish(Stream(PlaybackState.Paused, request: 32, position: 400, length: 3600));
            backend.Publish(Stream(PlaybackState.Stopped, request: 32, position: 3599, length: 3600));
            await vm.StopAndSettleAsync();
            check(resume.Entries[list].PositionSeconds == 900, "A network entry must not change the local playlist's saved position");

            backend.Publish(film with { RequestId = 33, Position = TimeSpan.FromMinutes(1) });
            await vm.OpenPathAsync(file);
            check(backend.SeekPositions.SequenceEqual([420d]), "The file must resume where it was before the streams");
        }
        finally { await vm.ShutdownAsync(); }
    }

    private static async Task StreamEntryPointsAsync(Action<bool, string> check)
    {
        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        try
        {
            var prompts = 0;
            Uri? answer = null;
            vm.NetworkAddressPrompt = () => { prompts++; return answer; };
            check(TransportKeyboardShortcuts.TryHandleGlobal(vm, Key.U, ModifierKeys.Control) && prompts == 1, "Ctrl+U must open the dialog");
            check(backend.NetworkOpens.Count == 0 && backend.Stops == 0, "Cancelling the dialog must change nothing");
            foreach (var (key, modifiers) in new[] { (Key.U, ModifierKeys.None), (Key.U, ModifierKeys.Control | ModifierKeys.Shift), (Key.U, ModifierKeys.Alt), (Key.F, ModifierKeys.Control), (Key.M, ModifierKeys.None), (Key.Space, ModifierKeys.None) })
                check(!TransportKeyboardShortcuts.TryHandleGlobal(vm, key, modifiers), $"{modifiers}+{key} is not the new shortcut");
            check(prompts == 1 && !TransportKeyboardShortcuts.TryHandle(vm, Key.U), "Plain U has no meaning");
            answer = StreamAddress;
            vm.OpenNetworkStreamCommand.Execute(null);
            await WaitAsync(() => vm.OpenNetworkStreamCommand.CanExecute(null));
            check(backend.NetworkOpens.Single() == StreamAddress, "The entered address must be opened");
        }
        finally { await vm.ShutdownAsync(); }
    }

    // The real modal dialog, outside the visible desktop and never activated.
    private static void DialogChecks(Action<bool, string> check)
    {
        static (bool? Result, Uri? Address) Show(Action<OpenNetworkStreamWindow> act)
        {
            var window = new OpenNetworkStreamWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
            Exception? failure = null;
            window.ContentRendered += (_, _) =>
            {
                try { act(window); }
                catch (Exception exception) { failure = exception; }
                if (window.IsVisible) window.Close();
            };
            var result = window.ShowDialog();
            if (failure is not null) throw failure;
            return (result, window.Address);
        }

        static void Press(OpenNetworkStreamWindow window, string key) => AccessKeyManager.ProcessKey(PresentationSource.FromVisual(window), key, false);

        var accepted = Show(window =>
        {
            check(!window.PlayButton.IsEnabled && window.PlayButton.IsDefault && window.CancelButton.IsCancel, "Enter submits, Escape cancels, and nothing can be submitted yet");
            check(ReferenceEquals(FocusManager.GetFocusedElement(window), window.AddressBox), "The address field must have the focus");
            Press(window, "\r");
            check(window.IsVisible, "Enter without an address must do nothing");
            foreach (var bad in new[] { "example.com/a", "ftp://example.com/a", "https://user:secret@example.com/a" })
            {
                window.AddressBox.Text = bad;
                Press(window, "\r");
                check(window.IsVisible && window.ProblemText.Text.Length > 0 && !window.ProblemText.Text.Contains("secret") && window.AddressBox.Text == bad, $"{bad}: {window.ProblemText.Text}");
            }

            window.AddressBox.Text = $" {StreamAddress} ";
            check(window.ProblemText.Text.Length == 0, "Editing must clear the message");
            Press(window, "\r");
        });
        check(accepted.Result == true && accepted.Address == StreamAddress, $"Enter must submit a valid address: {accepted}");
        var cancelled = Show(window =>
        {
            window.AddressBox.Text = StreamAddress.ToString();
            Press(window, "\x1B");
        });
        check(cancelled.Result != true && cancelled.Address is null, "Escape must cancel");
        var order = Show(window =>
        {
            window.AddressBox.Text = "x";
            foreach (var expected in new Control[] { window.PasteButton, window.CancelButton, window.PlayButton, window.AddressBox })
            {
                ((UIElement)FocusManager.GetFocusedElement(window)).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                check(ReferenceEquals(FocusManager.GetFocusedElement(window), expected), $"Tab must reach {expected.Name}");
            }
        });
        check(order.Address is null, "Closing must not submit");
    }

    private static async Task StreamLayoutAsync(Action<bool, string> check, string? directory)
    {
        var (vm, backend, _, _, _) = await NewStreamViewModelAsync();
        var errors = new BindingErrors();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        var window = new MainWindow(vm);
        try
        {
            vm.CinemaAutoExpand = false;
            vm.PresentationLayout = ParallaxStudio.App.Presentation.PresentationLayout.Basic;
            var content = (FrameworkElement)window.Content;
            async Task LayoutAsync()
            {
                await content.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                content.Measure(new Size(1380, 860));
                content.Arrange(new Rect(0, 0, 1380, 860));
                content.UpdateLayout();
            }

            void Save(FrameworkElement element, string name)
            {
                if (directory is null) return;
                Directory.CreateDirectory(directory);
                var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(element);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(directory, name + ".png"));
                encoder.Save(file);
            }

            await LayoutAsync();
            var button = Descendants(content).OfType<Button>().Single(item => System.Windows.Automation.AutomationProperties.GetName(item) == "Open network stream");
            check(ReferenceEquals(button.Command, vm.OpenNetworkStreamCommand) && button.ActualHeight > 20, "The entry must be visible beside Open video");
            Save(content, "Network-idle");
            var timeline = (Slider)window.DockedTransport.FindName("TimelineSlider");
            backend.Publish(Stream(PlaybackState.Playing, position: 65));
            await vm.OpenNetworkAsync(StreamAddress);
            await LayoutAsync();
            check(!timeline.IsEnabled && timeline.Value == 0, "Live: the timeline is disabled");
            Save(content, "Network-live");
            backend.Publish(Stream(PlaybackState.Playing, position: 65, network: new NetworkStreamState(7) { IsBuffering = true }));
            await LayoutAsync();
            Save(content, "Network-buffering");
            backend.Publish(Stream(PlaybackState.Playing, position: 65, length: 600));
            await LayoutAsync();
            check(timeline.IsEnabled && timeline.Value == 65 && timeline.Maximum == 600, "On demand: the timeline works");
            Save(content, "Network-on-demand");
            foreach (var theme in StudioAppearanceService.Themes)
            {
                vm.SelectedTheme = theme;
                var dialog = new OpenNetworkStreamWindow();
                dialog.AddressBox.Text = "example.com/stream";
                dialog.TryAccept();
                var body = (FrameworkElement)dialog.Content;
                body.Measure(new Size(560, double.PositiveInfinity));
                body.Arrange(new Rect(0, 0, 560, body.DesiredSize.Height));
                body.UpdateLayout();
                check(body.ActualHeight is > 180 and < 400, $"Dialog height {body.ActualHeight}");
                Save(body, "Network-dialog-" + theme.Replace(' ', '-'));
                dialog.Close();
            }

            vm.SelectedTheme = "Dark Monochrome";
            if (errors.Messages.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Messages));
        }
        finally
        {
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            window.Content = null;
            await vm.ShutdownAsync();
        }
    }
}
