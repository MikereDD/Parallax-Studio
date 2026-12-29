using System.Diagnostics;
using System.Runtime.InteropServices;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// The production playback service with the real libmpv against a scripted loopback server. Video
/// and audio output are null. Skipped when native/libmpv-2.dll has not been restored.
/// </summary>
internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] NetworkPlaybackChecks =>
    [
        ("network engine: direct file over HTTP plays and seeks with byte ranges", Engine(DirectFileAsync)),
        ("network engine: a server without ranges plays but cannot be sought", Engine(NoRangesAsync)),
        ("network engine: certificate and host name are verified", Engine(CertificatesAsync)),
        ("network engine: HLS on demand plays, seeks and finishes", Engine(HlsOnDemandAsync)),
        ("network engine: live HLS never claims a length, whatever its segment length", Engine(LiveHlsAsync)),
        ("network engine: live audio plays, ends neutrally and does not pause the next file", Engine(LiveAudioAsync)),
        ("network engine: content decides, not the file extension", Engine(ContentDecidesAsync)),
        ("network engine: hostile sources never reach their target", Engine(HostileSourcesAsync)),
        ("network engine: a local playlist cannot bypass the policy", Engine(LocalPlaylistsAsync)),
        ("network engine: a playlist plays every entry to its end", Engine(PlaylistCompletionAsync)),
        ("network engine: local files are unaffected by streams before them", Engine(OptionIsolationAsync)),
        ("network engine: buffering is reported and recovers", Engine(BufferingAsync)),
        ("network engine: an interrupted file is reported as such", Engine(InterruptedAsync)),
        ("network engine: a silent server is given up at the deadline", Engine(SilentServerAsync)),
        ("network engine: an old deadline does not end a newer stream", Engine(DeadlineReplacementAsync)),
        ("network engine: stop, replacement and shutdown stay within two seconds", Engine(ResponsivenessAsync)),
        ("network engine: only the last of several rapid requests plays", Engine(RapidStreamsAsync)),
        ("network engine: a user's pause survives loading and does not spread", Engine(PauseAcrossSourcesAsync)),
        ("network engine: stream to DVD host and back", Engine(DvdTransitionAsync)),
        ("network engine: secrets in addresses reach no log and no snapshot", Engine(SecretsAsync)),
        ("network engine: no external downloader is started", Engine(NoDownloaderAsync)),
        .. Environment.GetEnvironmentVariable("PARALLAX_TEST_FULL_DEADLINE") == "1"
            ? new (string, Func<Task>)[] { ("network engine: the full 45 second deadline", Engine(FullDeadlineAsync)) } : []
    ];

    private static readonly TimeSpan ResponseTarget = TimeSpan.FromSeconds(2);

    private static Func<Task> Engine(Func<EngineRig, Task> check) => async () =>
    {
        if (EngineRig.LibraryPath is null)
        {
            Console.WriteLine("SKIP: native/libmpv-2.dll is not present; run scripts/Get-NativeDependencies.ps1.");
            return;
        }

        await using var rig = new EngineRig();
        await rig.StartAsync();
        await check(rig);
    };

    private sealed class EngineRig : IAsyncDisposable
    {
        public static string? LibraryPath { get; } = FindLibrary();
        public LoopbackMediaServer Server { get; } = new();
        public TestLogger Log { get; } = new();
        public string Folder { get; } = Directory.CreateTempSubdirectory("parallax-network-").FullName;
        public MpvPlaybackService Service { get; private set; } = null!;
        public PlaybackSnapshot Now => Service.Snapshot;
        public List<PlaybackSnapshot> History { get; } = [];

        private static string? FindLibrary()
        {
            for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
                if (Path.Combine(folder.FullName, "native", "libmpv-2.dll") is var path && File.Exists(path)) return path;
            return null;
        }

        public async Task StartAsync(bool trustServer = true)
        {
            if (Service is not null) await Service.DisposeAsync();
            Environment.SetEnvironmentVariable("PARALLAX_STUDIO_LIBMPV", LibraryPath);
            var options = new Dictionary<string, string> { ["ao"] = "null" };
            // Set PARALLAX_TEST_REAL_VIDEO=1 to render into a hidden window: some pause and end
            // behaviour depends on a real video output.
            nint window = 1;
            if (Environment.GetEnvironmentVariable("PARALLAX_TEST_REAL_VIDEO") == "1") window = HiddenWindow.Create();
            else options["vo"] = "null";
            if (trustServer) options["tls-ca-file"] = Server.AuthorityFile;
            Service = new MpvPlaybackService(Log, logger => new DvdPlaybackHostClient(logger, StubPath, TestTimeouts)) { EngineOptionsForTesting = options };
            Service.StateChanged += (_, change) => { lock (History) History.Add(change.Snapshot); };
            await Service.InitializeAsync(window);
        }

        public string Write(string name, string text)
        {
            var path = Path.Combine(Folder, name);
            File.WriteAllText(path, text);
            return path;
        }

        public string WriteClip(string name = "local.mp4")
        {
            var path = Path.Combine(Folder, name);
            File.WriteAllBytes(path, LoopbackMediaServer.Clip);
            return path;
        }

        public Task OpenAsync(string address) => Service.OpenNetworkAsync(new Uri(address));

        public async Task UntilAsync(Func<PlaybackSnapshot, bool> condition, string what, double seconds = 10)
        {
            var watch = Stopwatch.StartNew();
            while (!condition(Now))
            {
                if (watch.Elapsed.TotalSeconds > seconds) throw new TimeoutException($"Timed out waiting for {what}: {Now}");
                await Task.Delay(20);
            }
        }

        public Task PlayingAsync(double past = 0.3) =>
            UntilAsync(now => now.State == PlaybackState.Playing && now.Position.TotalSeconds > past, "playback");

        public async Task PlayAsync(string address)
        {
            await OpenAsync(address);
            await PlayingAsync();
        }

        /// <summary>Opens and returns the outcome: playing, or how it failed.</summary>
        public async Task<PlaybackSnapshot> OutcomeAsync(string address)
        {
            await OpenAsync(address);
            await UntilAsync(now => now.State == PlaybackState.Faulted || (now.State == PlaybackState.Playing && now.Position.TotalSeconds > 0.2), $"an outcome of {address}");
            return Now;
        }

        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync();
            Server.Dispose();
            Directory.Delete(Folder, recursive: true);
        }
    }

    private static class HiddenWindow
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(int extended, string type, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
        [DllImport("user32.dll")]
        private static extern int GetMessageW(byte[] message, nint window, uint first, uint last);
        [DllImport("user32.dll")]
        private static extern nint DispatchMessageW(byte[] message);

        public static nint Create()
        {
            var created = new TaskCompletionSource<nint>();
            new Thread(() =>
            {
                created.SetResult(CreateWindowExW(0, "Static", "Parallax network checks", 0x80000000, 0, 0, 320, 180, 0, 0, 0, 0));
                var message = new byte[64];
                while (GetMessageW(message, 0, 0, 0) > 0) DispatchMessageW(message);
            }) { IsBackground = true }.Start();
            return created.Task.Result;
        }
    }

    private static async Task DirectFileAsync(EngineRig rig)
    {
        await rig.PlayAsync($"{rig.Server.Http}/clip/a.mp4");
        await rig.UntilAsync(now => now.Network is { CanSeek: true }, "a seekable timeline");
        Check(Math.Abs(rig.Now.Duration.TotalSeconds - 60) < 1, $"Length {rig.Now.Duration}");
        var tracks = await rig.Service.GetTracksAsync();
        Check(tracks.Count == 2, "Video and audio tracks must be offered");
        await rig.PlayAsync($"{rig.Server.Http}/wave/a.wav");
        await rig.UntilAsync(now => now.Network is { CanSeek: true }, "a seekable timeline");
        await rig.Service.SeekAbsoluteAsync(100);
        await rig.UntilAsync(now => now.Network is { IsSeeking: false, IsBuffering: false } && now.Position.TotalSeconds is > 100.2 and < 105, "arrival at the target");
        Check(rig.Server.Requests.Any(request => request.From > 15_000_000), "The seek must use a byte range");
        await rig.PlayAsync($"{rig.Server.Http}/mp3/a.mp3");
        await rig.UntilAsync(now => now.Network is { HasFixedDuration: true, CanSeek: true }, "a finished audio file length");
    }

    private static async Task NoRangesAsync(EngineRig rig)
    {
        await rig.PlayAsync($"{rig.Server.Http}/norange/a.mp4");
        await rig.UntilAsync(now => now.Network is { HasFixedDuration: true }, "the known length");
        Check(rig.Now.Network is { CanSeek: false } && rig.Now.Duration > TimeSpan.Zero, "Length without seeking");
        await CaptureAsync<InvalidOperationException>(() => rig.Service.SeekAbsoluteAsync(30));
        await rig.PlayingAsync(1);
        Check(rig.Now.Position.TotalSeconds < 20, "Playback must continue where it was");
    }

    private static async Task CertificatesAsync(EngineRig rig)
    {
        await rig.PlayAsync($"{rig.Server.Https}/clip/trusted.mp4");
        Check((await rig.OutcomeAsync($"{rig.Server.WrongHost}/clip/wronghost.mp4")).State == PlaybackState.Faulted, "A certificate for another host must be refused");
        await rig.StartAsync(trustServer: false);
        var outcome = await rig.OutcomeAsync($"{rig.Server.Https}/clip/untrusted.mp4");
        Check(outcome.State == PlaybackState.Faulted && outcome.FailureDetail?.Contains("certificate") == true, "An unknown authority must be refused");
        Check(rig.Server.Count("https", "wronghost") + rig.Server.Count("https", "untrusted") == 0, "The address must not be sent to an unverified server");
    }

    private static async Task HlsOnDemandAsync(EngineRig rig)
    {
        await rig.PlayAsync($"{rig.Server.Https}/vod/index.m3u8");
        await rig.UntilAsync(now => now.Network is { CanSeek: true }, "a seekable timeline");
        await rig.Service.SeekAbsoluteAsync(56);
        await rig.UntilAsync(now => now.Position.TotalSeconds > 56.2, "arrival at the target");
        await rig.UntilAsync(now => now.State == PlaybackState.Stopped, "the end", 15);
        Check(rig.Now.Network?.Ending == NetworkStreamEnding.Finished, $"{rig.Now.Network}");
        lock (rig.History) Check(rig.History.All(item => item.State != PlaybackState.Paused), "A finished stream is not a pause");
    }

    private static async Task LiveHlsAsync(EngineRig rig)
    {
        // 2 s parts, and 10 s parts whose reported length stays unchanged for 10 s at a time.
        foreach (var (perPart, watch) in new[] { (1, 7), (5, 14) })
        {
            lock (rig.History) rig.History.Clear();
            await rig.PlayAsync($"{rig.Server.Https}/live/{perPart}/index.m3u8");
            await Task.Delay(TimeSpan.FromSeconds(watch));
            Check(rig.Now.State == PlaybackState.Playing, $"Live playback with {2 * perPart} s parts: {rig.Now}");
            lock (rig.History)
                Check(rig.History.All(item => item.Network is null or { HasFixedDuration: false, CanSeek: false } && item.Duration == TimeSpan.Zero),
                    $"{2 * perPart} s parts: a live stream must never be shown with a length");
        }

        rig.Server.Outage = true;
        await rig.UntilAsync(now => now.State == PlaybackState.Stopped || now.Network is { IsBuffering: true }, "the lost server to show", 40);
        if (rig.Now.State != PlaybackState.Stopped)
            await rig.UntilAsync(now => now.State == PlaybackState.Stopped, "the end", 40);
        Check(rig.Now.Network?.Ending == NetworkStreamEnding.Ended && rig.Now.FailureDetail is null, $"No cause can be claimed: {rig.Now}");
    }

    private static async Task LiveAudioAsync(EngineRig rig)
    {
        foreach (var cut in new[] { false, true })
        {
            rig.Server.EndLive = rig.Server.Outage = false;
            await rig.PlayAsync($"{rig.Server.Http}/radio/{cut}");
            await rig.PlayingAsync(1.5);
            Check(rig.Now.Network is { CanSeek: false, HasFixedDuration: false } && rig.Now.Duration == TimeSpan.Zero, $"{rig.Now}");
            if (cut) rig.Server.Outage = true;
            else rig.Server.EndLive = true;
            await rig.UntilAsync(now => now.State == PlaybackState.Stopped, "the end", 40);
            Check(rig.Now.Network?.Ending == NetworkStreamEnding.Ended, $"{rig.Now.Network}");
        }

        await rig.Service.OpenFileAsync(rig.WriteClip());
        await rig.PlayingAsync();
    }

    private static async Task ContentDecidesAsync(EngineRig rig)
    {
        foreach (var name in new[] { "clip/none", "clip/video.txt", "clip/list.m3u", "clip/manifest.mpd", "mp3/song.mp4", "vod/plain" })
            Check((await rig.OutcomeAsync($"{rig.Server.Https}/{name}")).State == PlaybackState.Playing, $"Supported media named {name} must play");
        rig.Server.Documents["/doc/a.mp4"] = $"#EXTM3U\n{rig.Server.Https}/clip/target\n";
        rig.Server.Documents["/doc/none"] = Dash($"{rig.Server.Https}/clip/target");
        rig.Server.Documents["/doc/b.mp3"] = $"[playlist]\nFile1={rig.Server.Https}/clip/target\nNumberOfEntries=1\nVersion=2\n";
        foreach (var name in new[] { "a.mp4", "none", "b.mp3" })
        {
            var outcome = await rig.OutcomeAsync($"{rig.Server.Https}/doc/{name}");
            Check(outcome.State == PlaybackState.Faulted && outcome.FailureDetail == NetworkPolicy.UnsupportedFormat, $"{name}: {outcome}");
        }

        Check(rig.Server.Count("https", "target") == 0, "Unsupported documents must not be followed");
    }

    private static string Dash(string target) =>
        "<?xml version=\"1.0\"?><MPD xmlns=\"urn:mpeg:dash:schema:mpd:2011\" profiles=\"urn:mpeg:dash:profile:isoff-on-demand:2011\" type=\"static\" mediaPresentationDuration=\"PT60S\" minBufferTime=\"PT2S\">" +
        $"<Period><AdaptationSet contentType=\"video\"><Representation id=\"0\" mimeType=\"video/mp4\" codecs=\"avc1.64000a\" bandwidth=\"100000\" width=\"64\" height=\"48\"><BaseURL>{target}</BaseURL></Representation></AdaptationSet></Period></MPD>";

    private static async Task HostileSourcesAsync(EngineRig rig)
    {
        var (http, https) = (rig.Server.Http, rig.Server.Https);
        var local = rig.WriteClip("sentinel.mp4").Replace('\\', '/');
        var localSegment = Path.Combine(rig.Folder, "sentinel.ts").Replace('\\', '/');
        File.WriteAllBytes(localSegment, LoopbackMediaServer.Stream);
        var localManifest = rig.Write("sentinel.m3u8", LoopbackMediaServer.Hls(localSegment)).Replace('\\', '/');
        var localKey = Path.Combine(rig.Folder, "key.bin").Replace('\\', '/');
        File.WriteAllBytes(localKey, new byte[16]);
        const string variant = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=100000\n";
        var hls = LoopbackMediaServer.Hls;

        // Controls: the same shapes with an allowed target play, so a refusal below means the policy.
        rig.Server.Documents["/doc/ok-segment"] = hls("/vod/target.ts", "", https);
        rig.Server.Documents["/doc/ok-variant"] = $"{variant}{https}/vod/ok\n";
        foreach (var name in new[] { "ok-segment", "ok-variant" })
            Check((await rig.OutcomeAsync($"{https}/doc/{name}")).State == PlaybackState.Playing, $"Control {name} must play");
        rig.Server.Documents["/doc/ok-http"] = hls("/vod/httptarget.ts", "", http);
        Check((await rig.OutcomeAsync($"{http}/doc/ok-http")).State == PlaybackState.Playing, "An HTTP source may use HTTP");
        rig.Server.Requests.Clear();

        var hostile = new Dictionary<string, string>
        {
            ["segment-http"] = hls("/vod/target.ts", "", http),
            ["segment-redirect-http"] = hls($"/redirect/x?{http}/vod/target.ts", "", https),
            ["segment-redirect-https"] = hls($"/redirect/x?{https}/vod/target.ts", "", https),
            ["segment-ftp"] = hls("/target.ts", "", rig.Server.Ftp),
            ["segment-drive"] = hls(localSegment),
            ["segment-file"] = hls($"file:{localSegment}"),
            ["segment-file-uri"] = hls($"file:///{localSegment}"),
            ["key-http"] = hls("/vod/x.ts", $"#EXT-X-KEY:METHOD=AES-128,URI=\"{http}/vod/target.key\"\n", https),
            ["key-drive"] = hls("/vod/x.ts", $"#EXT-X-KEY:METHOD=AES-128,URI=\"{localKey}\"\n", https),
            ["map-drive"] = hls("/vod/x.ts", $"#EXT-X-MAP:URI=\"{localSegment}\"\n", https),
            ["variant-http"] = $"{variant}{http}/vod/target\n",
            ["variant-drive"] = $"{variant}{localManifest}\n",
            ["dash-http"] = Dash($"{http}/clip/target"),
            ["dash-drive"] = Dash(local),
            ["m3u-http"] = $"#EXTM3U\n{http}/clip/target\n",
            ["m3u-drive"] = $"#EXTM3U\n{local}\n",
            ["m3u-ftp"] = $"#EXTM3U\n{rig.Server.Ftp}/target\n",
            ["pls-drive"] = $"[playlist]\nFile1={local}\nNumberOfEntries=1\nVersion=2\n"
        };
        foreach (var (name, text) in hostile) rig.Server.Documents["/doc/" + name] = text;
        var addresses = hostile.Keys.Select(name => $"{https}/doc/{name}")
            // The same documents from an HTTP source: nothing local and no other protocol there either.
            .Concat(hostile.Keys.Where(name => name.Contains("drive") || name.Contains("file") || name.Contains("ftp")).Select(name => $"{http}/doc/{name}"))
            .Concat([$"{https}/redirect/a?{http}/clip/target", $"{https}/redirect/b?{https}/clip/target", $"{http}/redirect/c?{https}/clip/target",
                $"{https}/redirect/d?{https}/redirect/e?{http}/clip/target", $"{https}/redirect/f?{rig.Server.Ftp}/target", $"{https}/redirect/g?file:///{local}"]);
        var failures = new List<string>();
        foreach (var address in addresses)
        {
            var outcome = await rig.OutcomeAsync(address);
            if (outcome.State != PlaybackState.Faulted) failures.Add($"{address} played");
            if (outcome.FailureDetail != NetworkPolicy.UnsupportedFormat && outcome.FailureDetail != NetworkPolicy.OpenFailed) failures.Add($"{address}: {outcome.FailureDetail}");
        }

        failures.AddRange(rig.Server.Requests.Where(request => request.Path.Contains("target", StringComparison.Ordinal) || request.Scheme == "ftp").Select(request => $"reached {request}"));
        Check(failures.Count == 0, string.Join("\n", failures));
    }

    private static async Task LocalPlaylistsAsync(EngineRig rig)
    {
        var (http, https) = (rig.Server.Http, rig.Server.Https);
        async Task<PlaybackSnapshot> OpenAsync(string name, string text)
        {
            await rig.Service.OpenFileAsync(rig.Write(name, text));
            await rig.UntilAsync(now => now.State == PlaybackState.Faulted || (now.State == PlaybackState.Playing && now.Position.TotalSeconds > 0.2), $"an outcome of {name}");
            return rig.Now;
        }

        var good = await OpenAsync("good.m3u", $"#EXTM3U\n{https}/clip/good?token=QUERYSECRET\n");
        Check(good.State == PlaybackState.Playing && good.Network is not null && good.Source == $"Network stream • {https}", $"A network entry is a network stream: {good}");
        Check((await OpenAsync("local.m3u", $"#EXTM3U\n{rig.WriteClip()}\n")) is { State: PlaybackState.Playing, Network: null }, "A local entry stays local");

        rig.Server.Documents["/doc/hostile"] = LoopbackMediaServer.Hls("/vod/target.ts", "", http);
        rig.Server.Documents["/doc/list"] = $"#EXTM3U\n{https}/clip/target\n";
        rig.Server.Documents["/doc/dash"] = Dash($"{https}/clip/target");
        foreach (var (name, entry, detail) in new[]
                 {
                     ("redirect", $"{https}/redirect/x?{http}/clip/target", NetworkPolicy.OpenFailed),
                     ("manifest", $"{https}/doc/hostile", NetworkPolicy.UnsupportedFormat),
                     ("manifest-padded", $" {https}/doc/hostile ", NetworkPolicy.UnsupportedFormat),
                     ("remote-list", $"{https}/doc/list", NetworkPolicy.UnsupportedFormat),
                     ("dash", $"{https}/doc/dash", NetworkPolicy.UnsupportedFormat),
                     ("ftp", $"{rig.Server.Ftp}/target", NetworkPolicy.UnsupportedAddress),
                     ("credentials", $"{https.Replace("://", "://user:secret@")}/clip/target", NetworkPolicy.CredentialsRefused),
                     ("nested", $"edl://{https}/clip/target,0,5", NetworkPolicy.UnsupportedAddress)
                 })
        {
            var outcome = await OpenAsync(name + ".m3u", $"#EXTM3U\n{entry}\n");
            Check(outcome.State == PlaybackState.Faulted && outcome.FailureDetail == detail, $"{name}: {outcome}");
        }

        // A local HLS manifest: its network segments become entries of their own, under the policy.
        Check((await OpenAsync("manifest-redirect.m3u8", LoopbackMediaServer.Hls($"/redirect/x?{http}/vod/target.ts", "", https))).State == PlaybackState.Faulted, "A redirected segment must be refused");
        Check((await OpenAsync("manifest-good.m3u8", LoopbackMediaServer.Hls("/vod/good.ts", "", https))) is { State: PlaybackState.Playing, Network: not null }, "An allowed segment plays as a stream");
        File.WriteAllBytes(Path.Combine(rig.Folder, "local.ts"), LoopbackMediaServer.Stream);
        Check((await OpenAsync("manifest-local.m3u8", LoopbackMediaServer.Hls("local.ts"))) is { State: PlaybackState.Playing, Network: null }, "A completely local manifest plays as before");

        // One entry after the other: the policy and the presentation follow the entry.
        var clip = rig.WriteClip("short.mp4");
        await rig.Service.OpenFileAsync(rig.Write("mixed.m3u", $"#EXTM3U\n{https}/missing/first\n{https}/cut/second\n{clip}\n"));
        await rig.UntilAsync(now => now is { State: PlaybackState.Playing, Network: not null }, "the network entry");
        await rig.UntilAsync(now => now is { State: PlaybackState.Playing, Network: null } && now.Source == clip, "the local entry after it", 60);
        Check(rig.Server.Requests.All(request => !request.Path.Contains("target", StringComparison.Ordinal) && request.Scheme != "ftp"), "No forbidden target may be reached");
        Check(!rig.Log.All().Contains("QUERYSECRET") && !rig.Log.All().Contains("user:secret"), "Playlist addresses must be redacted");
    }

    private static async Task PlaylistCompletionAsync(EngineRig rig)
    {
        await rig.Service.OpenFileAsync(rig.Write("two.m3u", $"#EXTM3U\n{rig.Server.Http}/mp3/first\n{rig.Server.Https}/mp3/second\n"));
        var entries = new List<long>();
        foreach (var scheme in new[] { rig.Server.Http, rig.Server.Https })
        {
            await rig.UntilAsync(now => now.State == PlaybackState.Playing && now.Source == $"Network stream • {scheme}" && now.Network is { CanSeek: true }, $"the entry from {scheme}", 20);
            entries.Add(rig.Now.Network!.Entry);
            lock (rig.History) Check(rig.History.All(item => item.State != PlaybackState.Stopped), "The playlist must not stop between its entries");
            await rig.Service.SeekAbsoluteAsync(8);
        }

        await rig.UntilAsync(now => now.State == PlaybackState.Stopped, "the end of the playlist", 20);
        Check(entries.Distinct().Count() == 2 && rig.Now.Network is { Ending: NetworkStreamEnding.Finished } last && last.Entry == entries[1], $"{rig.Now}");
    }

    private static async Task OptionIsolationAsync(EngineRig rig)
    {
        var clip = rig.WriteClip();
        // A plain playlist cannot be opened by the demuxer that is forced for streams.
        var list = rig.Write("list.m3u", $"#EXTM3U\n{clip}\n");
        foreach (var address in new[] { $"{rig.Server.Https}/clip/a", $"{rig.Server.Https}/missing/a", $"{rig.Server.Http}/live/1/x.m3u8" })
        {
            await rig.OutcomeAsync(address);
            await rig.Service.OpenFileAsync(list);
            await rig.UntilAsync(now => now is { State: PlaybackState.Playing, Network: null } && now.Source == clip, $"the local playlist after {address}");
            await rig.Service.OpenFileAsync(clip);
            await rig.PlayingAsync();
            Check(rig.Now.Network is null && Math.Abs(rig.Now.Duration.TotalSeconds - 60) < 1, "Local presentation is unchanged");
            await rig.Service.SeekAbsoluteAsync(30);
            await rig.UntilAsync(now => now.Position.TotalSeconds > 30, "a local seek");
        }
    }

    private static async Task BufferingAsync(EngineRig rig)
    {
        await rig.PlayAsync($"{rig.Server.Http}/hiccup/a.mp4");
        await rig.UntilAsync(now => now.Network is { IsBuffering: true }, "buffering", 25);
        Check(rig.Now.State == PlaybackState.Playing, "Buffering is not a pause");
        var stalled = rig.Now.Position;
        await rig.UntilAsync(now => now.Network is { IsBuffering: false } && now.Position > stalled + TimeSpan.FromSeconds(1), "recovery", 25);
    }

    private static async Task InterruptedAsync(EngineRig rig)
    {
        await rig.PlayAsync($"{rig.Server.Http}/cut/a.mp4");
        await rig.UntilAsync(now => now.State is PlaybackState.Stopped or PlaybackState.Faulted, "the end", 60);
        Check(rig.Now is { State: PlaybackState.Stopped, Network.Ending: NetworkStreamEnding.EndedEarly }, $"{rig.Now}");
        lock (rig.History) Check(rig.History.All(item => item.State != PlaybackState.Paused), "A broken stream is not a pause");
        await rig.PlayAsync($"{rig.Server.Http}/clip/next.mp4");
    }

    private static async Task SilentServerAsync(EngineRig rig)
    {
        rig.Service.NetworkLoadLimit = TimeSpan.FromSeconds(3);
        var watch = Stopwatch.StartNew();
        await rig.OpenAsync($"{rig.Server.Http}/silent/a.mp4");
        await rig.UntilAsync(now => now.State == PlaybackState.Faulted, "the deadline");
        Check(watch.Elapsed.TotalSeconds is > 2.9 and < 4 && rig.Now.FailureDetail == NetworkPolicy.LoadTimedOut(rig.Service.NetworkLoadLimit), $"{watch.Elapsed}: {rig.Now.FailureDetail}");
        await rig.PlayAsync($"{rig.Server.Http}/clip/next.mp4");
    }

    private static async Task FullDeadlineAsync(EngineRig rig)
    {
        var watch = Stopwatch.StartNew();
        await rig.OpenAsync($"{rig.Server.Http}/silent/a.mp4");
        await rig.UntilAsync(now => now.State == PlaybackState.Faulted, "the production deadline", 60);
        Console.WriteLine($"TIMING: production loading deadline {watch.Elapsed.TotalSeconds:0.00} s");
        Check(watch.Elapsed.TotalSeconds is > 44.9 and < 46.5, $"{watch.Elapsed}");
    }

    private static async Task DeadlineReplacementAsync(EngineRig rig)
    {
        rig.Service.NetworkLoadLimit = TimeSpan.FromSeconds(3);
        await rig.OpenAsync($"{rig.Server.Http}/silent/a.mp4");
        await Task.Delay(2000);
        await rig.OpenAsync($"{rig.Server.Http}/delay/b.mp4?2"); // loads four seconds after the first request
        await rig.PlayingAsync();
        await Task.Delay(1500);
        Check(rig.Now.State == PlaybackState.Playing, $"{rig.Now}");
    }

    private static async Task ResponsivenessAsync(EngineRig rig)
    {
        var results = new List<string>();
        var worst = TimeSpan.Zero;
        void Record(string what, TimeSpan elapsed)
        {
            results.Add($"{what} {elapsed.TotalMilliseconds:0} ms");
            if (elapsed > worst) worst = elapsed;
        }

        foreach (var (name, path, playing) in new[]
                 {
                     ("silent server", "silent/a", false), ("silent manifest", "silent/a.m3u8", false), ("stalled file", "stall/a", true),
                     ("live HLS", "live/1/a.m3u8", true), ("live audio", "radio/a", true), ("paced file", "paced/a", true)
                 })
        {
            foreach (var action in new[] { "stop", "replace", "shutdown" })
            {
                await rig.OpenAsync($"{rig.Server.Http}/{path}");
                if (playing) await rig.PlayingAsync();
                else await Task.Delay(700);
                var watch = Stopwatch.StartNew();
                switch (action)
                {
                    case "stop":
                        await rig.Service.StopAsync();
                        Check(rig.Now.State == PlaybackState.Stopped, "Stop");
                        break;
                    case "replace":
                        await rig.OpenAsync($"{rig.Server.Http}/clip/replacement");
                        await rig.UntilAsync(now => now.State == PlaybackState.Playing, "the replacement");
                        break;
                    default:
                        await rig.Service.DisposeAsync();
                        break;
                }

                Record($"{name}/{action}", watch.Elapsed);
                if (action == "stop")
                {
                    // The engine itself must be free too, not only the presented state.
                    await rig.Service.OpenFileAsync(rig.WriteClip());
                    await rig.PlayingAsync(0);
                    Record($"{name}/stop then local file", watch.Elapsed);
                }
            }

            await rig.StartAsync();
        }

        Console.WriteLine($"TIMING: worst {worst.TotalMilliseconds:0} ms; {string.Join("; ", results)}");
        Check(worst < ResponseTarget, $"Slower than {ResponseTarget.TotalSeconds:0} s: {string.Join("; ", results)}");
    }

    private static async Task RapidStreamsAsync(EngineRig rig)
    {
        for (var i = 0; i < 6; i++) await rig.OpenAsync($"{rig.Server.Http}/{(i % 2 == 0 ? "silent" : "clip")}/rapid{i}");
        await rig.OpenAsync($"{rig.Server.Https}/vod/last");
        var request = rig.Now.RequestId;
        lock (rig.History) rig.History.Clear();
        await rig.PlayingAsync();
        await Task.Delay(1000);
        lock (rig.History) Check(rig.History.All(item => item.RequestId == request && item.State is PlaybackState.Loading or PlaybackState.Playing), "No earlier request may show");
        Check(rig.Now.Source == $"Network stream • {rig.Server.Https}", $"{rig.Now}");
    }

    private static async Task PauseAcrossSourcesAsync(EngineRig rig)
    {
        await rig.OpenAsync($"{rig.Server.Http}/delay/a.mp4?1.5");
        await Task.Delay(600);
        await rig.Service.TogglePauseAsync();
        await rig.UntilAsync(now => now.State == PlaybackState.Paused, "the pause requested while loading");
        await Task.Delay(700);
        Check(rig.Now.State == PlaybackState.Paused, "The pause must be kept");
        await rig.Service.OpenFileAsync(rig.WriteClip());
        await rig.PlayingAsync(); // a paused stream does not pause the next file
        await rig.Service.TogglePauseAsync();
        await rig.UntilAsync(now => now.State == PlaybackState.Paused, "a paused local file");
        await rig.PlayAsync($"{rig.Server.Http}/clip/b.mp4"); // and a paused file does not pause the next stream
        await rig.Service.TogglePauseAsync();
        await rig.PlayAsync($"{rig.Server.Http}/clip/c.mp4");
        await rig.Service.OpenFileAsync(rig.WriteClip());
        await rig.PlayingAsync();
        await rig.Service.SeekAbsoluteAsync(59.5);
        await rig.UntilAsync(now => now.State == PlaybackState.Paused, "a finished local file, which stays as before");
        await rig.PlayAsync($"{rig.Server.Http}/clip/d.mp4");
    }

    private static async Task DvdTransitionAsync(EngineRig rig)
    {
        UseStub("normal");
        await rig.PlayAsync($"{rig.Server.Http}/live/1/dvd.m3u8");
        await rig.Service.OpenDvdAsync(Disc);
        await rig.UntilAsync(now => now.State == PlaybackState.Playing && now.Title == "Stub DVD", "the DVD host");
        Check(rig.Now.Network is null, "The disc must not inherit the stream");
        await rig.Service.SeekRelativeAsync(5); // not refused: this is no stream
        await rig.PlayAsync($"{rig.Server.Http}/clip/afterdvd.mp4");
        Check(rig.Now.Network is not null, $"{rig.Now}");
        await WaitUntilAsync(() => !rig.Log.StubPids().Any(IsAlive), TimeSpan.FromSeconds(5), "the DVD host to exit");
    }

    private static async Task SecretsAsync(EngineRig rig)
    {
        const string query = "token=QUERYSECRET1&sig=QUERY%2BSECRET2";
        const string folder = "PATHSECRET-0123456789";
        rig.Server.Documents[$"/doc/{folder}/child"] = $"#EXTM3U\n#EXT-X-TARGETDURATION:60\n#EXTINF:60,\n/missing/{folder}/seg.ts?token=CHILDSECRET3\n#EXT-X-ENDLIST\n";
        rig.Server.Documents[$"/doc/{folder}/list"] = $"#EXTM3U\n{rig.Server.Https}/clip/x?token=CHILDSECRET4\n";
        foreach (var path in new[] { "clip", "missing", "redirect", "doc", "vod", "silent" })
        {
            rig.Service.NetworkLoadLimit = TimeSpan.FromSeconds(path == "silent" ? 1.5 : 45);
            foreach (var server in new[] { rig.Server.Https, rig.Server.WrongHost })
                foreach (var name in path == "doc" ? new[] { "child", "list" } : new[] { "a.mp4" })
                {
                    await rig.OutcomeAsync($"{server}/{path}/{folder}/{name}?{query}#FRAGMENTSECRET5");
                    await rig.Service.GetTracksAsync();
                }
        }

        await rig.Service.StopAsync();
        await Task.Delay(600);
        string[] snapshots;
        lock (rig.History) snapshots = rig.History.Select(item => item.ToString()).Distinct().ToArray();
        Check(rig.Server.Requests.Any(request => request.Query.Contains("QUERYSECRET1", StringComparison.Ordinal)), "Precondition: the query must reach the server");
        Check(rig.Log.Count("mpv[") > 5, "Precondition: engine messages must be logged");
        foreach (var secret in new[] { "QUERYSECRET1", "SECRET2", "CHILDSECRET", "FRAGMENTSECRET", "PATHSECRET" })
        {
            var lines = rig.Log.All().Split('\n').Concat(snapshots).Where(line => line.Contains(secret, StringComparison.OrdinalIgnoreCase)).ToArray();
            Check(lines.Length == 0, $"{secret} leaked: {lines.FirstOrDefault()}");
        }
    }

    private static async Task NoDownloaderAsync(EngineRig rig)
    {
        // libmpv searches PATH for yt-dlp when an address fails. Any process it starts would appear here.
        static HashSet<int> Children() => Process.GetProcesses().Where(process => process.ProcessName is "yt-dlp" or "youtube-dl" or "yt-dlp_x86").Select(process => process.Id).ToHashSet();
        var before = Children();
        await rig.OpenAsync($"{rig.Server.Https}/missing/a");
        while (rig.Now.State != PlaybackState.Faulted)
        {
            Check(!Children().Except(before).Any(), "An external downloader was started");
            await Task.Delay(10);
        }

        Check(!rig.Log.All().Contains("ytdl_hook"), "The downloader script must not be loaded");
    }
}
