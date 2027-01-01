using System.IO;
using System.Reflection;
using ParallaxStudio.App.Services;
using ParallaxStudio.App.ViewModels;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure;
using ParallaxStudio.Infrastructure.Persistence;

// Choosing the user-supplied playback engine and the decoding preference (PX-513).
internal static partial class ViewModelChecks
{
    public static async Task<int> RunEngineChecksAsync()
    {
        var passed = 0;
        void Check(bool condition, string message) { Require(condition, message); passed++; }

        var root = Path.Combine(Path.GetTempPath(), "ParallaxStudio-PX513-Tests-" + Guid.NewGuid().ToString("N")[..8]);
        const string good = @"D:\Engines\libmpv-2.dll", bad = @"D:\Engines\other.dll", refusal = "other.dll is a different version.";
        try
        {
            var paths = new AppPaths(root);
            paths.EnsureCreated();
            (MainViewModel Vm, PlaybackDouble Playback) Session()
            {
                var playback = DispatchProxy.Create<IPlaybackService, PlaybackDouble>();
                var backend = (PlaybackDouble)(object)playback;
                backend.IsInitialized = false;
                backend.Engines = path => path is null ? new(false, "none", Error: "No playback engine is selected.", IsEngineSelected: false)
                    : path == good ? new(true, "ready", good) : new(false, "bad", Error: refusal);
                var vm = new MainViewModel(playback, new JsonSettingsService(paths, new LoggerDouble()), new ResumeDouble(), new DiscDouble(), new LoggerDouble(), new FilePickerService(), new ProtectionDouble());
                return (vm, backend);
            }
            async Task ChooseAsync(MainViewModel vm, string? path)
            {
                vm.EnginePrompt = _ => path;
                vm.ChooseEngineCommand.Execute(null);
                await Task.Delay(50);
            }

            // First start: the video surface arrives before the settings, which must be awaited.
            var (vm, backend) = Session();
            var attached = vm.AttachVideoAsync(1);
            await Task.Delay(30);
            Check(!attached.IsCompleted && backend.EngineConfigurations.Count == 0, "The engine must not be looked for before the settings are known");
            await vm.InitializeViewAsync();
            await attached;
            Check(backend.EngineConfigurations is [(null, true)], "Automatic decoding is the default");
            Check(vm.IsEngineMissing && !vm.HasProblem && vm.EngineStatus == "No playback engine is selected.", "Not having chosen an engine is a hint, not a fault");
            Check(vm.OpenNetworkStreamCommand.CanExecute(null) && vm.AddStreamingServiceCommand.CanExecute(null) && vm.ToggleSettingsCommand.CanExecute(null), "Other features stay available");

            await ChooseAsync(vm, null);
            Check(vm.GetWindowSettings().PlaybackEnginePath is null && !vm.HasProblem, "Cancelling changes nothing");
            await ChooseAsync(vm, bad);
            Check(vm.GetWindowSettings().PlaybackEnginePath is null && vm.ProblemText == refusal && vm.IsEngineMissing, "A refused file is explained and not kept");
            vm.DismissProblemCommand.Execute(null);
            await ChooseAsync(vm, bad);
            Check(vm.ProblemText == refusal, "Choosing the same wrong file again must explain it again");
            await ChooseAsync(vm, good);
            Check(vm.GetWindowSettings().PlaybackEnginePath == good && !vm.IsEngineMissing && !vm.HasProblem && vm.EngineStatus.Contains(good, StringComparison.Ordinal), $"A usable file connects at once: {vm.EngineStatus}");
            await ChooseAsync(vm, bad);
            Check(vm.GetWindowSettings().PlaybackEnginePath == good, "A refused file must not replace a working choice");

            vm.VideoDecoding = "Software";
            await Task.Delay(30);
            Check(backend.EngineConfigurations[^1] == (good, false), "The decoding choice applies at once");
            await vm.ShutdownAsync();

            (vm, backend) = Session();
            await vm.InitializeViewAsync();
            await vm.AttachVideoAsync(1);
            Check(vm.VideoDecoding == "Software" && backend.EngineConfigurations is [(good, false)] && !vm.IsEngineMissing, "Location and decoding survive a restart");
            vm.VideoDecoding = "Something else";
            Check(vm.VideoDecoding == "Automatic", "An unknown value means Automatic");
            await vm.ShutdownAsync();

            File.WriteAllText(paths.SettingsFile, File.ReadAllText(paths.SettingsFile).Replace("libmpv-2.dll", "other.dll", StringComparison.Ordinal).Replace("\"Automatic\"", "\"Turbo\"", StringComparison.Ordinal));
            (vm, backend) = Session();
            await vm.InitializeViewAsync();
            await vm.AttachVideoAsync(1);
            Check(vm.ProblemText == refusal && vm.IsEngineMissing && vm.VideoDecoding == "Automatic", "A selected engine that became unusable is a problem");
            await vm.ShutdownAsync();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
        return passed;
    }
}
