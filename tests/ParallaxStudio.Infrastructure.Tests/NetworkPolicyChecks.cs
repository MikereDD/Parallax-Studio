using ParallaxStudio.Core;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>Address validation, redaction, policy decisions and service logic. No engine, no network.</summary>
internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] NetworkPolicyChecks =>
    [
        ("network policy: only complete HTTP and HTTPS addresses without credentials are accepted", Sync(AddressValidation)),
        ("network policy: diagnostics never contain more than scheme and server", Sync(AddressRedaction)),
        ("network policy: every kind of entry gets its complete treatment", Sync(EntryClassification)),
        ("network policy: length evidence, live growth and rare steps", Sync(TimelineEvidence)),
        ("network policy: options are set before the engine opens the entry", GuardAppliesOptionsAsync),
        ("network policy: the external downloader is disabled before the engine starts", DownloaderDisabledAsync),
        ("network service: loading, buffering, seeking and the end follow the engine", NetworkLifecycleAsync),
        ("network service: a deadline acts only on its own request", DeadlineOwnershipAsync),
        ("network service: late events of an earlier stream change nothing", StaleNetworkEventsAsync),
        ("network service: an unusable address leaves current playback alone", UnusableAddressAsync),
        ("network service: a refused load reports failure without the address", RefusedNetworkLoadAsync),
        ("network service: pause is cleared after the load and only when a stream was involved", PauseResetOrderAsync),
        ("network service: the end of one playlist entry is not the end of the playlist", PlaylistEntryEndAsync),
        ("network service: stream to Blu-ray and back keeps both sides apart", NetworkToBluRayAsync)
    ];

    private static void AddressValidation()
    {
        foreach (var good in new[] { "https://example.com/a.mp4", "http://127.0.0.1:8000/x?token=1", " HTTPS://Example.com ", "https://example.com/a%20b.mp3?u=user@host" })
            Check(NetworkMediaUrl.TryCreate(good, out var address, out var none) && address is not null && none is null, $"Must accept {good}");
        foreach (var bad in new[] { null, "", "  ", "example.com/a.mp4", "ftp://example.com/a", "file:///C:/a.mp4", @"C:\a.mp4", "rtsp://example.com", "https://", "https:///a", "http:example.com",
                     "https://user:secret@example.com/a", "https://user@example.com/", "https://@example.com/", @"https://user:secret@example.com\a", "https://exa mple.com/", "https://example.com/a\nb",
                     "edl://https://example.com/a", "https://" + new string('a', NetworkMediaUrl.MaximumLength) })
            Check(!NetworkMediaUrl.TryCreate(bad, out var address, out var problem) && address is null && problem?.Contains("secret") == false, $"Must refuse {bad?[..Math.Min(60, bad.Length)]}");
        var engine = NetworkMediaUrl.ToEngineAddress(new Uri("https://example.com/a%2Fb?sig=a%2Bb%3D&y=ü#part"));
        Check(engine == "https://example.com/a%2Fb?sig=a%2Bb%3D&y=%C3%BC", $"Escaping must survive and the fragment must not: {engine}");
    }

    private static void AddressRedaction()
    {
        const string address = "https://user:hunter2@media.example.com:8443/live/PATHTOKEN1234/index.m3u8?token=QUERYSECRET&u=1#FRAGMENTSECRET";
        Check(NetworkMediaUrl.SourceLabel(address) == "Network stream • https://media.example.com:8443", NetworkMediaUrl.SourceLabel(address));
        var redactor = new NetworkMessageRedactor();
        redactor.Remember(address);
        foreach (var line in new[]
                 {
                     $"Failed to open {address}.", $"Opening '{address}' for reading", $"a={address},b=\"{address}\"",
                     "Skipping seg00001.ts?token=QUERYSECRET (404)", "path live/PATHTOKEN1234/seg1.ts", "token QUERYSECRET rejected", "seg2.ts?sig=OTHERSECRET"
                 })
        {
            var text = redactor.Redact(line);
            Check(!new[] { "hunter2", "PATHTOKEN", "QUERYSECRET", "FRAGMENTSECRET", "OTHERSECRET" }.Any(text.Contains), $"Leaked: {text}");
        }

        Check(NetworkMediaUrl.Redact($"x {address} y") == "x https://media.example.com:8443/[redacted] y", NetworkMediaUrl.Redact($"x {address} y"));
        foreach (var local in new[] { "Opened media: C:\\Films\\a.mkv", "bd://longest", "file:///C:/a.mkv", "What? No address." })
            Check(NetworkMediaUrl.Redact(local) == local && new NetworkMessageRedactor().Redact(local) == local, $"Local text must stay readable: {local}");
    }

    private static void EntryClassification()
    {
        void Is(MediaEntryKind kind, params string[] names)
        {
            foreach (var name in names) Check(NetworkPolicy.Classify(name).Kind == kind, $"{name} must be {kind}, not {NetworkPolicy.Classify(name).Kind}");
        }

        Is(MediaEntryKind.Local, @"C:\a.mkv", @"\\server\share\a.mkv", "relative/a.mp3", "file:///C:/a.mkv", "archive://C:/a.zip|/b.mkv", "C:/odd%3A//name.mkv");
        Is(MediaEntryKind.Optical, "bd://longest", "bd://3", "dvd://1", "dvdnav://");
        Is(MediaEntryKind.Network, "http://example.com/a", "https://example.com/a", "HTTPS://example.com/a.m3u8",
            " https://example.com/a.m3u8", "\tHTTPS://Example.com/a.m3u8 ", "  http://example.com/a.mp4  ");
        Is(MediaEntryKind.Refused, "", "   ", "\t\n", "https://u:p@example.com/a", " https://u:p@example.com/a ", "ftp://example.com/a", "rtsp://example.com/a",
            "smb://example.com/a", "udp://239.0.0.1:1", "ytdl://abc", "lavf://http://example.com/a", "ffmpeg://https://example.com/a",
            "edl://https://example.com/a,0,5", "slice://0-9@https://example.com/a", "archive://https://example.com/a.zip|/b", "unknown://x",
            " ftp://example.com/a ", "https://exa mple.com/a");

        var secure = NetworkPolicy.OptionsFor(NetworkPolicy.Classify("https://example.com/a")).ToDictionary(o => o.Name, o => o.Value);
        Check(secure["demuxer"] == "lavf" && secure["curl-max-redirects"] == "0" && secure.Count == 3, "The profile is only safe as a whole");
        Check(secure["demuxer-lavf-o"] == "protocol_whitelist=[https,tls,tcp,crypto,data],format_whitelist=[hls,mpegts,mov,mp4,matroska,webm,mp3,aac,flac,ogg,wav]", "This is the qualified P1 profile");
        foreach (var paddedHttps in new[] { " https://example.com/a.m3u8", "\tHTTPS://Example.com/a.m3u8#frag " })
        {
            var entry = NetworkPolicy.Classify(paddedHttps);
            Check(entry.Kind == MediaEntryKind.Network && entry.Address == "https://example.com/a.m3u8", $"HTTPS address must normalize cleanly: '{entry.Address}'");
            var opts = NetworkPolicy.OptionsFor(entry).ToDictionary(o => o.Name, o => o.Value);
            Check(opts["demuxer-lavf-o"] == secure["demuxer-lavf-o"], $"Whitespace around HTTPS must never allow plain HTTP: {opts["demuxer-lavf-o"]}");
        }
        var plain = NetworkPolicy.OptionsFor(NetworkPolicy.Classify("http://example.com/a")).ToDictionary(o => o.Name, o => o.Value);
        Check(plain["demuxer-lavf-o"].StartsWith("protocol_whitelist=[http,https,tls,tcp,crypto,data],", StringComparison.Ordinal), "An HTTP source may use HTTP and nothing local");
        var paddedPlainEntry = NetworkPolicy.Classify("  HTTP://Example.com/a.mp4  ");
        Check(paddedPlainEntry.Address == "http://example.com/a.mp4", $"HTTP address must normalize cleanly: '{paddedPlainEntry.Address}'");
        var paddedPlain = NetworkPolicy.OptionsFor(paddedPlainEntry).ToDictionary(o => o.Name, o => o.Value);
        Check(paddedPlain["demuxer-lavf-o"] == plain["demuxer-lavf-o"], "Whitespace around HTTP must keep the HTTP profile");
        // Fail closed when protocol selection receives an untrimmed or uncertain address directly.
        foreach (var uncertain in new[] { " https://example.com/a.m3u8", "", "not-a-valid-url", "https://u:p@example.com/a" })
        {
            var opts = NetworkPolicy.OptionsFor(new MediaEntry(MediaEntryKind.Network, uncertain)).ToDictionary(o => o.Name, o => o.Value);
            Check(opts["demuxer-lavf-o"] == secure["demuxer-lavf-o"], $"Uncertain protocol selection must fail closed to HTTPS-only: '{uncertain}' -> {opts["demuxer-lavf-o"]}");
        }
        Check(NetworkPolicy.OptionsFor(NetworkPolicy.Classify("bd://longest")).Count == 0, "Optical loads stay untouched");
        Check(NetworkPolicy.OptionsFor(NetworkPolicy.Classify(@"C:\a.m3u8")).Single() == ("demuxer-lavf-o", "protocol_whitelist=[file,crypto,data]"), "A local manifest stays local");
    }

    private static void TimelineEvidence()
    {
        static NetworkTimeline Run(params (double Duration, double Buffered, bool AtEnd, bool Hls)[] samples)
        {
            var timeline = new NetworkTimeline();
            foreach (var s in samples) timeline.Observe(new NetworkSample(s.Duration, s.Buffered, s.AtEnd, s.Hls));
            return timeline;
        }

        Check(Run((180, 27, false, false)).IsFixed, "A length far beyond the received data is announced by the source");
        Check(Run((12, 1.8, false, true), (12.01, 11.9, true, true)).IsFixed, "The data advanced towards an unchanged length");
        Check(Run((12, 11.9, true, false)).IsFixed, "A completely received file has its final length");
        Check(Run((12, 11.9, true, true)).IsFixed, "A short HLS stream can be complete before the first look");
        Check(!Run((12, 11.9, false, true), (12, 11.9, true, true)).IsFixed, "A later end of HLS data proves nothing: a lost live server looks the same");
        // The live case: the "length" is the newest timestamp and stays put for a whole 30 s segment.
        Check(!Run(Enumerable.Repeat((60d, 59.9, false, true), 120).ToArray()).IsFixed, "A stable length is not evidence");
        var live = Run((60, 59.9, false, true), (90, 89.9, false, true), (90, 30, false, true));
        Check(!live.IsFixed, "Growth is final, whatever follows");
        // Data of one track behind the other can look like an announced length; the next segment corrects it.
        var corrected = Run((60, 52, false, true), (60, 58, false, true));
        Check(corrected.IsFixed, "Precondition");
        corrected.Observe(new NetworkSample(70, 69.9, false, true));
        Check(!corrected.IsFixed, "Growth must revert an earlier decision at once");
        var vod = Run((600, 20, false, true), (601.2, 601, true, true));
        Check(vod.IsFixed, "Segments may exceed the announced length slightly");
        Check(!Run((0, 0, false, false)).IsFixed, "No length is not a fixed length");
        Check(vod.ReachedEnd(598, 601.2) && !vod.ReachedEnd(300, 601.2), "End position");
    }

    private static async Task GuardAppliesOptionsAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        async Task<string[]> OpeningAsync(string name)
        {
            rig.Mpv.Calls.Clear();
            await rig.Mpv.OpeningAsync(name, 9);
            return rig.Mpv.Calls.Where(call => call.Contains("file-local-options/") || call.Contains("stream-open-filename")).ToArray();
        }

        var network = await OpeningAsync("https://example.com/a.mp4");
        Check(network.Length == 3 && network.All(call => call.StartsWith("set file-local-options/", StringComparison.Ordinal)), string.Join("; ", network));
        Check((await OpeningAsync(@"C:\a.mkv")).SequenceEqual(["set file-local-options/demuxer-lavf-o=protocol_whitelist=[file,crypto,data]"]), "Local entry");
        Check((await OpeningAsync("bd://longest")).Length == 0, "Optical entry");
        foreach (var refused in new[] { "ftp://example.com/a", "https://u:p@example.com/a", "" })
            Check((await OpeningAsync(refused)).SequenceEqual(["set stream-open-filename=memory://"]), $"'{refused}' must be replaced by an empty entry");
    }

    private static async Task DownloaderDisabledAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        Check(rig.Mpv.Calls.Contains("option ytdl=no"), "ytdl must be set as an option before the engine is initialized");
    }

    private static readonly Uri StreamAddress = new("https://media.example.com/live/a.mp4?token=QUERYSECRET");

    private static async Task<long> OpenStreamAsync(WiringRig rig, bool load = true, string length = "600", string buffered = "20")
    {
        rig.Mpv.Properties["duration"] = length;
        rig.Mpv.Properties["demuxer-cache-time"] = buffered;
        rig.Mpv.Properties["seekable"] = "yes";
        rig.Mpv.Properties["eof-reached"] = "no";
        await rig.Service.OpenNetworkAsync(StreamAddress);
        var entry = rig.Mpv.LastEntry;
        rig.Mpv.Start(entry);
        if (!load) return entry;
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Playing, "the stream to play");
        return entry;
    }

    private static async Task NetworkLifecycleAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var service = rig.Service;
        var entry = await OpenStreamAsync(rig, load: false);
        await rig.Mpv.DrainedAsync();
        Check(service.Snapshot is { State: PlaybackState.Loading, Network: { CanSeek: false, HasFixedDuration: false }, Source: "Network stream • https://media.example.com", Title: "media.example.com" }, $"Loading: {service.Snapshot}");
        Check(service.Snapshot.Duration == TimeSpan.Zero, "No length may be shown before it is known");
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => service.Snapshot.Network is { CanSeek: true }, "seeking to become available");
        Check(service.Snapshot.Duration == TimeSpan.FromSeconds(600), "An announced length is shown");

        rig.Mpv.Properties["paused-for-cache"] = "yes";
        await rig.UntilAsync(() => service.Snapshot.Network is { IsBuffering: true }, "buffering");
        Check(service.Snapshot.State == PlaybackState.Playing, "Buffering is not a pause");
        rig.Mpv.Properties["paused-for-cache"] = "no";
        await rig.UntilAsync(() => service.Snapshot.Network is { IsBuffering: false }, "recovery");

        rig.Mpv.Properties["seekable"] = "no";
        await rig.UntilAsync(() => service.Snapshot.Network is { CanSeek: false, HasFixedDuration: true }, "seeking to be withdrawn");
        await CaptureAsync<InvalidOperationException>(() => service.SeekAbsoluteAsync(5));
        await CaptureAsync<InvalidOperationException>(() => service.SeekRelativeAsync(5));
        await CaptureAsync<InvalidOperationException>(() => service.SelectChapterAsync(1));
        Check(!rig.Mpv.Calls.Contains("command seek") && service.Snapshot.State == PlaybackState.Playing, "An impossible seek must not reach the engine or end playback");

        foreach (var (position, length, buffered, ending) in new[]
                 {
                     ("599", "600", "20", NetworkStreamEnding.Finished), ("100", "600", "20", NetworkStreamEnding.EndedEarly), ("20", "20", "20", NetworkStreamEnding.Ended)
                 })
        {
            await OpenStreamAsync(rig, length: length, buffered: buffered);
            var request = service.Snapshot.RequestId;
            await rig.Mpv.DrainedAsync();
            rig.Mpv.Calls.Clear();
            rig.Mpv.Properties["time-pos"] = position;
            rig.Mpv.Properties["pause"] = "yes"; // what keep-open does at the end
            rig.Mpv.Properties["eof-reached"] = "yes";
            await rig.UntilAsync(() => service.Snapshot.State == PlaybackState.Stopped, "the end");
            Check(service.Snapshot.Network?.Ending == ending && service.Snapshot.RequestId == request && service.Snapshot.FailureDetail is null, $"{position}/{length}: {service.Snapshot.Network}");
            Check(rig.Mpv.Calls.SequenceEqual(["command stop", "set pause=no"]), string.Join("; ", rig.Mpv.Calls));
            await rig.Mpv.DrainedAsync(3);
            Check(service.Snapshot is { State: PlaybackState.Stopped } && service.Snapshot.Network?.Ending == ending, "The end must stay presented");
            rig.Mpv.Properties.Clear();
        }

        await OpenStreamAsync(rig);
        await service.StopAsync();
        await rig.Mpv.DrainedAsync(3);
        Check(service.Snapshot is { State: PlaybackState.Stopped, Network: null }, "Stop leaves no stream behind");
        Check(!rig.Log.All().Contains("QUERYSECRET") && !rig.Log.All().Contains("a.mp4"), "The log must not contain the address");
    }

    private static async Task DeadlineOwnershipAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var service = rig.Service;
        Check(service.NetworkLoadLimit == TimeSpan.FromSeconds(45), "The production limit is 45 seconds");
        service.NetworkLoadLimit = TimeSpan.FromSeconds(1.5);

        await OpenStreamAsync(rig, load: false);
        var request = service.Snapshot.RequestId;
        await rig.UntilAsync(() => service.Snapshot.State == PlaybackState.Faulted, "the deadline");
        Check(service.Snapshot.RequestId == request && service.Snapshot.FailureDetail?.Contains("did not start the stream within 2 seconds") == true, $"{service.Snapshot.FailureDetail}");
        rig.Mpv.Loaded(); // too late
        await rig.Mpv.DrainedAsync(3);
        Check(service.Snapshot.State == PlaybackState.Faulted, "A late load must not revive an expired request");

        // Replaced one second in: the newer request gets its own full time.
        await OpenStreamAsync(rig, load: false);
        await Task.Delay(1000);
        await OpenStreamAsync(rig, load: false);
        await Task.Delay(1000);
        Check(service.Snapshot.State == PlaybackState.Loading, "The earlier deadline must not end the newer request");
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => service.Snapshot.State == PlaybackState.Playing, "the newer request");
        await Task.Delay(2000);
        Check(service.Snapshot.State == PlaybackState.Playing, "A completed load has no deadline");

        await OpenStreamAsync(rig, load: false);
        await service.StopAsync();
        await Task.Delay(2000);
        Check(service.Snapshot is { State: PlaybackState.Stopped, FailureDetail: null }, "Stop cancels the deadline");

        await OpenStreamAsync(rig, load: false);
        await service.OpenFileAsync(typeof(Program).Assembly.Location);
        await Task.Delay(2000);
        Check(service.Snapshot is { State: PlaybackState.Loading, Network: null }, "A local file has no network deadline");
    }

    private static async Task StaleNetworkEventsAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.Hold = true;
        await rig.Service.OpenNetworkAsync(StreamAddress);
        var first = rig.Mpv.LastEntry;
        rig.Mpv.Start(first);
        rig.Mpv.FailWith(first, -13);
        rig.Mpv.Hold = false;
        await OpenStreamAsync(rig);
        rig.Mpv.EndStopped(first);
        await rig.Mpv.DrainedAsync(3);
        Check(rig.Service.Snapshot is { State: PlaybackState.Playing, FailureDetail: null }, "Only the newest stream counts");

        var current = rig.Mpv.LastEntry;
        foreach (var (error, text) in new[] { (-13, "Redirects are not followed"), (-17, "MPEG-DASH and remote playlists are not supported"), (-2, "could not be played") })
        {
            if (error != -13) current = await OpenStreamAsync(rig, load: false);
            rig.Mpv.FailWith(current, error);
            await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Faulted, "the stream's own failure");
            Check(rig.Service.Snapshot.FailureDetail?.Contains(text) == true, $"{error}: {rig.Service.Snapshot.FailureDetail}");
        }
    }

    private static async Task UnusableAddressAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var file = typeof(Program).Assembly.Location;
        await rig.Service.OpenFileAsync(file);
        rig.Mpv.Start(rig.Mpv.LastEntry);
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Playing, "the file");
        var before = rig.Service.Snapshot.RequestId;
        foreach (var bad in new[] { "ftp://example.com/a", "https://u:secret@example.com/a", "file:///C:/a.mp4" })
        {
            var error = await CaptureAsync<ArgumentException>(() => rig.Service.OpenNetworkAsync(new Uri(bad)));
            Check(!error.Message.Contains("secret"), "The refusal must not repeat the address");
        }

        await rig.Mpv.DrainedAsync();
        Check(rig.Service.Snapshot is { State: PlaybackState.Playing, Network: null } && rig.Service.Snapshot.RequestId == before && rig.Service.Snapshot.Source == file, "Current playback must continue");
    }

    private static async Task RefusedNetworkLoadAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        rig.Mpv.RefuseLoads = true;
        var error = await CaptureAsync<InvalidOperationException>(() => rig.Service.OpenNetworkAsync(StreamAddress));
        Check(!error.Message.Contains("QUERYSECRET") && !rig.Log.All().Contains("QUERYSECRET"), error.Message);
        Check(rig.Service.Snapshot.State == PlaybackState.Faulted, "A refused load is a failure");
    }

    private static async Task PauseResetOrderAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        string[] Loads() => rig.Mpv.Calls.Where(call => call is "command loadfile" or "command stop" or "set pause=no").ToArray();
        var file = typeof(Program).Assembly.Location;
        await rig.Service.OpenFileAsync(file);
        await rig.Service.OpenFileAsync(file);
        Check(Loads().SequenceEqual(["command loadfile", "command loadfile"]), "Local playback keeps its existing commands");
        rig.Mpv.Calls.Clear();
        await rig.Service.OpenNetworkAsync(StreamAddress);
        await rig.Service.OpenFileAsync(file);
        await rig.Service.OpenFileAsync(file);
        Check(Loads().SequenceEqual(["command loadfile", "set pause=no", "command loadfile", "set pause=no", "command loadfile"]), string.Join("; ", Loads()));
        rig.Mpv.Calls.Clear();
        await rig.Service.OpenNetworkAsync(StreamAddress);
        await rig.Service.StopAsync();
        await rig.Service.OpenFileAsync(file);
        Check(Loads().SequenceEqual(["command loadfile", "set pause=no", "command stop", "set pause=no", "command loadfile"]), string.Join("; ", Loads()));

        // A pause the user asks for while the stream still loads is kept.
        rig.Mpv.Calls.Clear();
        await OpenStreamAsync(rig, load: false);
        await rig.Service.TogglePauseAsync();
        rig.Mpv.Properties["pause"] = "yes";
        rig.Mpv.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Paused, "the user's pause");
        Check(rig.Mpv.Calls.Last(call => call.StartsWith("set pause", StringComparison.Ordinal)) == "set pause=yes", "Nothing may undo the user's pause");
    }

    private static async Task PlaylistEntryEndAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        var m = rig.Mpv;
        m.Properties["duration"] = "600";
        m.Properties["demuxer-cache-time"] = "20";
        m.Properties["seekable"] = "yes";
        await rig.Service.OpenFileAsync(typeof(Program).Assembly.Location);
        var request = rig.Service.Snapshot.RequestId;
        var root = m.LastEntry;
        m.Start(root);
        m.Redirect(root, 41, 79);
        m.CurrentPath = "https://first.example.com/a.mp4";
        m.Properties["playlist-playing-pos"] = "0";
        m.Start(41);
        m.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot is { State: PlaybackState.Playing, Network: { Entry: 41, HasFixedDuration: true } }, "the first entry");

        // The engine reports the end of the first entry before it starts the second one.
        m.Calls.Clear();
        m.Properties["time-pos"] = "600";
        m.Properties["eof-reached"] = "yes";
        await m.DrainedAsync(4);
        Check(!m.Calls.Contains("command stop") && rig.Service.Snapshot is { State: PlaybackState.Playing, Network.Ending: NetworkStreamEnding.None },
            $"A finished entry must not stop the playlist: {rig.Service.Snapshot}");

        m.EndStopped(41);
        m.CurrentPath = "https://second.example.com/b.mp4";
        m.Properties["playlist-playing-pos"] = "1";
        m.Properties["time-pos"] = "1";
        m.Properties["eof-reached"] = "no";
        m.Start(79);
        m.Loaded();
        await rig.UntilAsync(() => rig.Service.Snapshot is { State: PlaybackState.Playing, Network.Entry: 79 }, "the second entry");
        Check(rig.Service.Snapshot.Title == "second.example.com" && rig.Service.Snapshot.RequestId == request, "The next entry belongs to the same request");

        m.Properties["time-pos"] = "600";
        m.Properties["eof-reached"] = "yes";
        await rig.UntilAsync(() => rig.Service.Snapshot.State == PlaybackState.Stopped, "the end of the playlist");
        Check(rig.Service.Snapshot.Network is { Entry: 79, Ending: NetworkStreamEnding.Finished } && m.Calls.Count(call => call == "command stop") == 1, "The last entry ends the playlist once");
    }

    private static async Task NetworkToBluRayAsync()
    {
        await using var rig = await WiringRig.CreateAsync();
        await OpenStreamAsync(rig);
        rig.Mpv.Properties.Clear();
        await rig.LoadAsync();
        Check(rig.Service.Snapshot.Network is null && rig.Service.Snapshot.Source?.StartsWith("Blu-ray disc", StringComparison.Ordinal) == true, "The disc must not inherit the stream");
        rig.Expect(BluRayRuntimeState.ProviderLoaded, rig.KeyA, "The disc is observed as before");
        await OpenStreamAsync(rig);
        Check(rig.Runtime.DiscKey is null && rig.Service.Snapshot.Network is not null, "The stream must not inherit the disc");
    }
}
