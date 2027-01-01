using System.Diagnostics;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure.Discs;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// The user-supplied playback engine: which file is accepted, where it is looked for, that the
/// application, DVD host and DVD probe agree, and how video is decoded. Checks named "engine real:"
/// need the qualified libmpv (PARALLAX_STUDIO_LIBMPV or native/libmpv-2.dll) and print SKIP without it.
/// The decoding checks also need PARALLAX_TEST_MEDIA, a folder with h264_ac3_aac_subs.mkv and mpeg2_mp2.ts.
/// </summary>
internal static partial class Program
{
    private static readonly (string Name, Func<Task> Run)[] EngineChecks =
    [
        ("engine file: nothing selected, missing, relative and unreadable files are refused", EngineLocationAsync),
        ("engine file: other files, architectures and libraries are refused", EngineIdentityAsync),
        ("engine file: the checked functions are the bound ones", EngineExportsAsync),
        ("engine file: the override wins over the selected file", EngineOverrideAsync),
        ("engine service: without an engine every playback request says why", EngineMissingAsync),
        ("engine service: the decoding choice reaches the engine at once", EngineDecodingChoiceAsync),
        ("engine real: a changed copy is refused and a checked file cannot be replaced", RealEngine(TamperedEngineAsync)),
        ("engine real: nothing is found outside the selected location", RealEngine(NoDiscoveryAsync)),
        ("engine real: libraries beside the engine are not loaded", RealEngine(PlantedDependencyAsync)),
        ("engine real: an engine chosen later works without a restart", RealEngine(LateSelectionAsync)),
        ("engine real: DVD host and probe use and check the same file", RealEngine(SharedByDvdProcessesAsync)),
        ("engine real: a file changed after loading is the reason when a DVD fails", RealEngine(ChangedAfterLoadingAsync)),
        ("engine real: automatic decoding uses the hardware and can be switched while playing", RealEngine(HardwareDecodingAsync)),
        ("engine real: automatic decoding falls back to software", RealEngine(SoftwareFallbackAsync))
    ];

    private static string? QualifiedEngine { get; } = FindQualifiedEngine();

    private static string? FindQualifiedEngine()
    {
        var candidates = new List<string?> { Environment.GetEnvironmentVariable(MpvEngineFile.OverrideVariable) };
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            candidates.Add(Path.Combine(folder.FullName, "native", "libmpv-2.dll"));
        return candidates.FirstOrDefault(path =>
        {
            using var file = MpvEngineFile.OpenVerified(path, out _, out _);
            return file is not null;
        });
    }

    /// <summary>Runs with the override cleared, so that only the selected location counts.</summary>
    private static async Task WithOverrideAsync(string? value, Func<Task> run)
    {
        var before = Environment.GetEnvironmentVariable(MpvEngineFile.OverrideVariable);
        Environment.SetEnvironmentVariable(MpvEngineFile.OverrideVariable, value);
        try { await run(); }
        finally { Environment.SetEnvironmentVariable(MpvEngineFile.OverrideVariable, before); }
    }

    private static Func<Task> RealEngine(Func<string, string, Task> check) => async () =>
    {
        if (QualifiedEngine is not { } engine)
        {
            Console.WriteLine("SKIP: the qualified libmpv-2.dll is not available; set PARALLAX_STUDIO_LIBMPV.");
            return;
        }

        await WithOverrideAsync(null, () => InFolderAsync(folder => check(engine, folder)));
    };

    private static async Task InFolderAsync(Func<string, Task> run)
    {
        var folder = Directory.CreateTempSubdirectory("parallax-engine-").FullName;
        try { await run(folder); }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void Refused(string? path, MpvEngineProblem expected, string text)
    {
        using var file = MpvEngineFile.OpenVerified(path, out var problem, out var message);
        Check(file is null && problem == expected && message!.Contains(text, StringComparison.Ordinal), $"{path}: expected {expected}, got {problem}: {message}");
    }

    private static Task EngineLocationAsync() => InFolderAsync(folder =>
    {
        foreach (var nothing in new[] { null, "", "  " }) Refused(nothing, MpvEngineProblem.NotSelected, "Choose libmpv-2.dll in Settings");
        Refused(Path.Combine(folder, "libmpv-2.dll"), MpvEngineProblem.NotFound, "was not found");
        Refused(folder, MpvEngineProblem.NotFound, "was not found");
        Refused("libmpv-2.dll", MpvEngineProblem.NotFound, "was not found");
        var locked = Path.Combine(folder, "locked.dll");
        using (new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Refused(locked, MpvEngineProblem.Unreadable, "could not be read");
        return Task.CompletedTask;
    });

    private static Task EngineIdentityAsync() => InFolderAsync(folder =>
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string Write(string name, byte[] bytes)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        var library = File.ReadAllBytes(Path.Combine(windows, "System32", "version.dll"));
        Refused(Write("empty.dll", []), MpvEngineProblem.NotALibrary, "not a Windows library");
        Refused(Write("text.dll", "not a library"u8.ToArray()), MpvEngineProblem.NotALibrary, "not a Windows library");
        Refused(Write("short.dll", library[..600]), MpvEngineProblem.NotALibrary, "not a Windows library");
        Refused(Path.Combine(windows, "System32", "where.exe"), MpvEngineProblem.NotALibrary, "not a Windows library");
        Refused(Path.Combine(windows, "SysWOW64", "version.dll"), MpvEngineProblem.WrongArchitecture, "32-bit");
        Refused(Write("libmpv-2.dll", library), MpvEngineProblem.MissingFunctions, "mpv_create");
        return Task.CompletedTask;
    });

    private static Task EngineExportsAsync()
    {
        var bound = new List<string>();
        using var mpv = new FakeMpv();
        _ = new LibMpvLibrary(name => { bound.Add(name); return mpv.Export(name); });
        Check(bound.Order().SequenceEqual(MpvEngineFile.RequiredExports.Order()), $"Bound: {string.Join(", ", bound)}");
        return Task.CompletedTask;
    }

    private static async Task EngineOverrideAsync()
    {
        await WithOverrideAsync(null, () => { Check(MpvEngineFile.Resolve(@"C:\a.dll") == @"C:\a.dll" && MpvEngineFile.Resolve(null) is null, "The selected file counts"); return Task.CompletedTask; });
        await WithOverrideAsync(" ", () => { Check(MpvEngineFile.Resolve(@"C:\a.dll") == @"C:\a.dll", "A blank override is none"); return Task.CompletedTask; });
        await WithOverrideAsync(@"C:\b.dll", () =>
        {
            using var library = new LibMpvLibrary();
            Check(!library.TryLoad(@"C:\a.dll", out var error) && error!.Contains(@"C:\b.dll", StringComparison.Ordinal), $"An unusable override must not fall back: {error}");
            return Task.CompletedTask;
        });
    }

    private static Task EngineMissingAsync() => WithOverrideAsync(null, () => InFolderAsync(async folder =>
    {
        var log = new TestLogger();
        await using var service = new MpvPlaybackService(log, logger => new DvdPlaybackHostClient(logger, StubPath, TestTimeouts));
        await service.ConfigureEngineAsync(null, true);
        var status = await service.ProbeAsync();
        Check(status is { IsAvailable: false, IsEngineSelected: false }, $"{status}");

        var media = Path.Combine(folder, "film.mkv");
        File.WriteAllText(media, "film");
        async Task SaysWhyAsync(Func<Task> request, string text)
        {
            try { await request(); }
            catch (PlaybackEngineUnavailableException ex) when (ex.Message.Contains(text, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"The request must fail with: {text}");
        }

        foreach (var request in new Func<Task>[]
                 {
                     () => service.OpenFileAsync(media), () => service.OpenNetworkAsync(new Uri("http://127.0.0.1:9/a.mp4")),
                     () => service.OpenDvdAsync(Disc), () => service.OpenDvdTitleAsync(Disc, 0),
                     () => service.OpenBluRayAsync(new DiscSource(folder, "Disc", DiscKind.BluRay, true))
                 })
            await SaysWhyAsync(request, "Choose libmpv-2.dll in Settings");
        Check(log.StubPids().Count == 0, "No DVD process may start without an engine");
        await service.SetVolumeAsync(40);
        await service.StopAsync();

        await service.ConfigureEngineAsync(Path.Combine(folder, "gone.dll"), true);
        status = await service.ProbeAsync();
        Check(status is { IsAvailable: false, IsEngineSelected: true } && status.Error!.Contains("was not found", StringComparison.Ordinal), $"{status}");
        await SaysWhyAsync(() => service.OpenFileAsync(media), "was not found");
        // A failure with another reason must not be taken for a missing engine.
        try { await service.OpenFileAsync(Path.Combine(folder, "no such film.mkv")); }
        catch (FileNotFoundException) { }
        Check(await service.CheckEngineAsync(media) is { } refusal && refusal.Contains("not a Windows library", StringComparison.Ordinal), "A file is checked before it is selected");
    }));

    private static async Task EngineDecodingChoiceAsync()
    {
        foreach (var (hardware, option) in new[] { (true, "auto-safe"), (false, "no") })
        {
            using var mpv = new FakeMpv();
            await using var service = new MpvPlaybackService(new TestLogger(), mpv.Library, () => new LoadedProviderModule(false, "none"));
            if (!hardware) await service.ConfigureEngineAsync(null, false);
            await service.InitializeAsync(1);
            Check(mpv.Calls.Contains($"option hwdec={option}"), $"Expected hwdec={option} before the engine starts");
            await service.ConfigureEngineAsync(null, hardware);
            Check(!mpv.Calls.Any(call => call.StartsWith("set hwdec", StringComparison.Ordinal)), "An unchanged choice must not disturb playback");
            await service.ConfigureEngineAsync(null, !hardware);
            Check(mpv.Calls.Contains($"set hwdec={(hardware ? "no" : "auto-safe")}"), "A changed choice applies at once");
        }
    }

    private static Task TamperedEngineAsync(string engine, string folder)
    {
        var copy = Path.Combine(folder, "libmpv-2.dll");
        File.Copy(engine, copy);
        using (var file = MpvEngineFile.OpenVerified(copy, out var problem, out var message))
        {
            Check(file is not null && problem == MpvEngineProblem.None && message is null, $"The qualified file must pass: {message}");
            foreach (var change in new Action[] { () => File.WriteAllText(copy, "x"), () => File.Delete(copy), () => File.Move(copy, copy + ".old") })
            {
                try { change(); }
                catch (IOException) { continue; }
                throw new InvalidOperationException("A checked file must stay as it is until it is loaded");
            }
        }

        using (var file = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Position = file.Length / 2;
            var value = file.ReadByte();
            file.Position--;
            file.WriteByte((byte)(value ^ 1));
        }
        Refused(copy, MpvEngineProblem.NotQualified, "was changed");
        using var library = new LibMpvLibrary();
        Check(!library.TryLoad(copy, out _) && !library.IsLoaded && library.Problem == MpvEngineProblem.NotQualified, "One changed bit must prevent loading");
        return Task.CompletedTask;
    }

    private static Task NoDiscoveryAsync(string engine, string folder)
    {
        // The places searched up to 1.0-dev.5.12: beside the program, the working directory and PATH.
        var beside = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
        var (directory, path) = (Environment.CurrentDirectory, Environment.GetEnvironmentVariable("PATH"));
        var placed = !File.Exists(beside);
        try
        {
            if (placed) File.Copy(engine, beside);
            File.Copy(engine, Path.Combine(folder, "libmpv-2.dll"));
            Environment.CurrentDirectory = folder;
            Environment.SetEnvironmentVariable("PATH", folder + ";" + path);
            using var library = new LibMpvLibrary();
            Check(!library.TryLoad(null, out var error) && library.Problem == MpvEngineProblem.NotSelected, $"Nothing may be searched for: {error}");
            Check(!library.TryLoad("libmpv-2.dll", out _), "A bare name must not start a search");
        }
        finally
        {
            Environment.CurrentDirectory = directory;
            Environment.SetEnvironmentVariable("PATH", path);
            if (placed) File.Delete(beside);
        }
        return Task.CompletedTask;
    }

    private static Task PlantedDependencyAsync(string engine, string folder)
    {
        // libmpv imports AVICAP32.dll, which Windows does not protect against a copy in the same folder.
        var copy = Path.Combine(folder, "libmpv-2.dll");
        File.Copy(engine, copy);
        var planted = Path.Combine(folder, "AVICAP32.dll");
        File.WriteAllText(planted, "not a library");
        using (var library = new LibMpvLibrary())
        {
            Check(library.TryLoad(copy, out var error) && library.LoadedPath == copy, $"Loading must ignore the planted file: {error}");
            Check(library.GetClientApiVersion() == "libmpv client API 2.6", library.GetClientApiVersion());
            var loaded = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(module => module.FileName).ToArray();
            Check(loaded.Contains(copy, StringComparer.OrdinalIgnoreCase) && !loaded.Contains(planted, StringComparer.OrdinalIgnoreCase), "Only the engine itself may come from that folder");
        }
        return Task.CompletedTask;
    }

    private static async Task LateSelectionAsync(string engine, string folder)
    {
        await using var service = new MpvPlaybackService(new TestLogger(), logger => new DvdPlaybackHostClient(logger, StubPath, TestTimeouts))
        {
            EngineOptionsForTesting = new Dictionary<string, string> { ["ao"] = "null", ["vo"] = "null" }
        };
        Check(!(await service.ProbeAsync()).IsAvailable, "No engine is selected yet");
        await service.ConfigureEngineAsync(engine, true);
        var status = await service.ProbeAsync();
        Check(status.IsAvailable && status.LibraryPath == engine, $"{status}");
        await service.InitializeAsync(1);
        var clip = Path.Combine(folder, "clip.mp4");
        File.WriteAllBytes(clip, LoopbackMediaServer.Clip);
        await service.OpenFileAsync(clip);
        await PlayingPastAsync(service, 0.3);
    }

    // The application has the engine loaded and keeps working. The DVD process reads the file again.
    private static async Task ChangedAfterLoadingAsync(string engine, string folder)
    {
        var copy = Path.Combine(folder, "libmpv-2.dll");
        File.Copy(engine, copy);
        // Not really loaded, because Windows would keep the file until the tests end.
        using var mpv = new FakeMpv();
        typeof(LibMpvLibrary).GetProperty(nameof(LibMpvLibrary.LoadedPath))!.SetValue(mpv.Library, copy);
        await using var service = new MpvPlaybackService(new TestLogger(), mpv.Library, () => new LoadedProviderModule(false, "none"));
        typeof(MpvPlaybackService).GetField("_dvdHostFactory", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(service, (Func<IAppLogger, DvdPlaybackHostClient>)(logger => new DvdPlaybackHostClient(logger, Path.Combine(folder, "no-host.exe"), TestTimeouts)));
        await service.InitializeAsync(1);
        async Task<Exception> FailureAsync(Func<Task> open)
        {
            try { await open(); }
            catch (Exception ex) { return ex; }
            throw new InvalidOperationException("The DVD must fail");
        }

        foreach (var open in new Func<Task>[] { () => service.OpenDvdAsync(Disc), () => service.OpenDvdTitleAsync(Disc, 0) })
            Check(await FailureAsync(open) is not PlaybackEngineUnavailableException, "With an intact engine the DVD's own failure is reported");
        File.Move(copy, copy + ".moved"); // Windows allows this even for a loaded library.
        foreach (var open in new Func<Task>[] { () => service.OpenDvdAsync(Disc), () => service.OpenDvdTitleAsync(Disc, 0) })
            Check(await FailureAsync(open) is PlaybackEngineUnavailableException { InnerException: not null } missing && missing.Message.Contains("was not found", StringComparison.Ordinal), "A missing engine is the reason to show");
        File.WriteAllText(copy, "replaced");
        Check(await FailureAsync(() => service.OpenDvdAsync(Disc)) is PlaybackEngineUnavailableException { Message: var text } && text.Contains("not a Windows library", StringComparison.Ordinal), "So is a replaced one");
    }

    private static async Task SharedByDvdProcessesAsync(string engine, string folder)
    {
        var (probe, host) = (FindProgram("ParallaxStudio.DvdProbe"), FindProgram("ParallaxStudio.DvdPlaybackHost"));
        if (probe is null || host is null)
        {
            Console.WriteLine("SKIP: build the solution first; the DVD programs were not found.");
            return;
        }

        var changed = Path.Combine(folder, "libmpv-2.dll");
        File.Copy(engine, changed);
        using (var file = new FileStream(changed, FileMode.Append)) file.WriteByte(0);
        var noDisc = Path.Combine(folder, "no-disc");
        async Task<(int Code, string Text)> ProbeAsync(string selected)
        {
            var start = new ProcessStartInfo(probe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { noDisc, "0", selected }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync();
            return (process.ExitCode, await output + await error);
        }

        var good = await ProbeAsync(engine);
        Check(good.Code == 20 && good.Text.Contains("PROBE source=", StringComparison.Ordinal), $"The probe must load the engine and then miss the disc: {good}");
        var refused = await ProbeAsync(changed);
        Check(refused.Code == 10 && refused.Text.Contains("was changed", StringComparison.Ordinal), $"The probe must refuse a changed engine: {refused}");
        var none = await ProbeAsync(string.Empty);
        Check(none.Code == 10 && none.Text.Contains("No playback engine is selected", StringComparison.Ordinal), $"The probe must not search: {none}");

        var log = new TestLogger();
        var limits = TestTimeouts with { Connect = TimeSpan.FromSeconds(10), Shutdown = TimeSpan.FromSeconds(5), ExitWait = TimeSpan.FromSeconds(5) };
        await using var client = new DvdPlaybackHostClient(log, host, limits) { Engine = new DvdHostEngine(engine, true) };
        await client.StartAsync(HiddenWindow.Create(), Disc, null, 0, true, CancellationToken.None);
        Check(client.IsActive, "The DVD host must start with the selected engine");
        client.Engine = new DvdHostEngine(changed, true);
        try
        {
            await client.StartAsync(HiddenWindow.Create(), Disc, null, 0, true, CancellationToken.None);
        }
        catch (Exception)
        {
            await WaitUntilAsync(() => log.Contains("was changed"), 5);
            return;
        }
        throw new InvalidOperationException("The DVD host must refuse a changed engine");
    }

    private static string? FindProgram(string name)
    {
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Debug" : "Release";
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Path.Combine(folder.FullName, "src", name, "bin", configuration, "net10.0-windows", "win-x64", name + ".exe") is var path && File.Exists(path)) return path;
        return null;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, double seconds)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > seconds) throw new TimeoutException("The expected result did not appear.");
            await Task.Delay(20);
        }
    }

    private static Task PlayingPastAsync(MpvPlaybackService service, double seconds) =>
        WaitUntilAsync(() => service.Snapshot.State == PlaybackState.Playing && service.Snapshot.Position.TotalSeconds > seconds, 15);

    /// <summary>Plays into a real (hidden) window, because hardware decoding depends on the video output.</summary>
    private static async Task WithVideoAsync(string engine, bool hardware, Func<MpvPlaybackService, TestLogger, Func<string, string>, Task> check)
    {
        var folder = Environment.GetEnvironmentVariable("PARALLAX_TEST_MEDIA");
        if (string.IsNullOrWhiteSpace(folder))
        {
            Console.WriteLine("SKIP: set PARALLAX_TEST_MEDIA to a folder with the test films.");
            return;
        }

        var log = new TestLogger();
        await using var service = new MpvPlaybackService(log) { EngineOptionsForTesting = new Dictionary<string, string> { ["ao"] = "null" } };
        await service.ConfigureEngineAsync(engine, hardware);
        await service.InitializeAsync(HiddenWindow.Create());
        await check(service, log, name => Path.Combine(folder, name));
        log.AssertNoErrors();
    }

    private static Task HardwareDecodingAsync(string engine, string folder) => WithVideoAsync(engine, true, async (service, log, media) =>
    {
        await service.OpenFileAsync(media("h264_ac3_aac_subs.mkv"));
        await PlayingPastAsync(service, 0.5);
        await WaitUntilAsync(() => log.Contains("Video decoding: hardware ("), 10);
        Console.WriteLine($"  {log.All().Split('\n').First(line => line.StartsWith("Video decoding", StringComparison.Ordinal))}");

        var tracks = await service.GetTracksAsync();
        var audio = tracks.Where(track => track.Kind == MediaTrackKind.Audio).ToArray();
        var subtitles = tracks.Where(track => track is { Kind: MediaTrackKind.Subtitle, Id: > 0 }).ToArray();
        Check(audio.Length >= 2 && subtitles.Length >= 1, $"Tracks: {tracks.Count}");
        await service.SelectTrackAsync(audio.First(track => !track.IsSelected));
        await service.SelectTrackAsync(subtitles[0]);
        await service.SeekAbsoluteAsync(8);
        await PlayingPastAsync(service, 8.2);

        // Switching while playing: position, tracks and playback continue.
        foreach (var (hardware, expected) in new[] { (false, "Video decoding: software."), (true, "Video decoding: hardware (") })
        {
            var (before, reports) = (service.Snapshot.Position.TotalSeconds, log.Count(expected));
            await service.ConfigureEngineAsync(engine, hardware);
            await WaitUntilAsync(() => log.Count(expected) > reports, 10);
            Check(service.Snapshot.State == PlaybackState.Playing && service.Snapshot.Position.TotalSeconds > before, $"Playback must continue: {before} -> {service.Snapshot}");
        }
        var after = await service.GetTracksAsync();
        Check(after.Where(track => track.IsSelected && track.Id > 0).Select(track => (track.Kind, track.Id)).ToHashSet()
            .IsSupersetOf([(MediaTrackKind.Audio, audio.First(track => !track.IsSelected).Id), (MediaTrackKind.Subtitle, subtitles[0].Id)]), "Tracks must stay selected");
        await service.TogglePauseAsync();
        await WaitUntilAsync(() => service.Snapshot.State == PlaybackState.Paused, 5);
    });

    private static async Task SoftwareFallbackAsync(string engine, string folder)
    {
        // mpv does not decode MPEG-2 in hardware by default, so Automatic has to use software here.
        await WithVideoAsync(engine, true, async (service, log, media) =>
        {
            await service.OpenFileAsync(media("mpeg2_mp2.ts"));
            await PlayingPastAsync(service, 0.5);
            await WaitUntilAsync(() => log.Contains("Video decoding: software."), 10);
        });
        // A film the hardware could decode, with the preference set to Software.
        await WithVideoAsync(engine, false, async (service, log, media) =>
        {
            await service.OpenFileAsync(media("h264_ac3_aac_subs.mkv"));
            await PlayingPastAsync(service, 0.5);
            await WaitUntilAsync(() => log.Contains("Video decoding: "), 10);
            Check(log.Contains("Video decoding: software.") && !log.Contains("hardware ("), "Software means software");
        });
    }
}
