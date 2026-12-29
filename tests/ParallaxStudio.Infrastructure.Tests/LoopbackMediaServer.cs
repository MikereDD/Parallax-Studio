using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ParallaxStudio.Infrastructure.Tests;

internal sealed record MediaRequest(string Scheme, string Path, string Query, long? From);

/// <summary>
/// Scripted HTTP and HTTPS server on the loopback interface. It serves the synthetic fixtures with
/// delays, stalls, resets and hostile manifests, and records every request it receives. The test
/// certificate authority exists only in memory and in a temporary file; no certificate store is used.
/// </summary>
internal sealed class LoopbackMediaServer : IDisposable
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "network");
    public static readonly byte[] Clip = File.ReadAllBytes(Path.Combine(Fixtures, "clip.mp4"));
    public static readonly byte[] Stream = File.ReadAllBytes(Path.Combine(Fixtures, "stream.ts"));
    public static readonly byte[] Audio = File.ReadAllBytes(Path.Combine(Fixtures, "audio.mp3"));
    private static readonly string Vod = File.ReadAllText(Path.Combine(Fixtures, "vod.m3u8"));
    private static readonly (int Length, int Offset)[] Segments = Vod.Split('\n')
        .Where(line => line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.Ordinal))
        .Select(line => line.Trim()["#EXT-X-BYTERANGE:".Length..].Split('@'))
        .Select(part => (int.Parse(part[0], CultureInfo.InvariantCulture), int.Parse(part[1], CultureInfo.InvariantCulture))).ToArray();

    private static readonly byte[] Wave = CreateWave(120);

    private static byte[] CreateWave(int seconds)
    {
        const int rate = 44100;
        var length = rate * 4 * seconds;
        var data = new byte[44 + length];
        using var writer = new BinaryWriter(new MemoryStream(data));
        writer.Write("RIFF"u8); writer.Write(36 + length); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)2); writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(length);
        return data;
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpListener> _listeners = [];
    private readonly X509Certificate2 _trusted;
    private readonly X509Certificate2 _wrongHost;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public LoopbackMediaServer()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Parallax test authority", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        AuthorityFile = Path.Combine(Path.GetTempPath(), $"parallax-test-ca-{Guid.NewGuid():N}.pem");
        File.WriteAllText(AuthorityFile, authority.ExportCertificatePem());
        _trusted = Issue(authority, names => names.AddIpAddress(IPAddress.Loopback));
        _wrongHost = Issue(authority, names => names.AddDnsName("wrong.invalid"));

        Http = Listen("http", null);
        Https = Listen("https", _trusted);
        WrongHost = Listen("https", _wrongHost);
        Ftp = Listen("ftp", null).Replace("http:", "ftp:", StringComparison.Ordinal);
    }

    public string AuthorityFile { get; }
    public string Http { get; }
    public string Https { get; }
    public string WrongHost { get; }
    /// <summary>Records any connection. Nothing may ever reach it.</summary>
    public string Ftp { get; }
    public ConcurrentQueue<MediaRequest> Requests { get; } = new();
    /// <summary>Text documents by path, for example a hostile manifest.</summary>
    public ConcurrentDictionary<string, string> Documents { get; } = new();
    /// <summary>Ends or cuts live streams that are running.</summary>
    public volatile bool Outage;
    public volatile bool EndLive;

    public int Count(string scheme, string pathPart) =>
        Requests.Count(request => request.Scheme == scheme && request.Path.Contains(pathPart, StringComparison.Ordinal));

    private static X509Certificate2 Issue(X509Certificate2 authority, Action<SubjectAlternativeNameBuilder> names)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Parallax test server", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var alternative = new SubjectAlternativeNameBuilder();
        names(alternative);
        request.CertificateExtensions.Add(alternative.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var issued = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(8));
        using var withKey = issued.CopyWithPrivateKey(key);
        // Windows TLS servers cannot use an ephemeral key; the temporary key goes with the certificate.
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }

    private string Listen(string scheme, X509Certificate2? certificate)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(_stop.Token); }
                catch (Exception) when (_stop.IsCancellationRequested) { return; }
                _ = Task.Run(() => ServeAsync(client, scheme, certificate));
            }
        });
        return $"{(scheme == "ftp" ? "http" : scheme)}://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
    }

    private async Task ServeAsync(TcpClient client, string scheme, X509Certificate2? certificate)
    {
        using var _ = client;
        client.NoDelay = true;
        try
        {
            if (scheme == "ftp")
            {
                Requests.Enqueue(new("ftp", "connection", string.Empty, null));
                return;
            }

            System.IO.Stream stream = client.GetStream();
            if (certificate is not null)
            {
                var secure = new SslStream(stream);
                await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, _stop.Token);
                stream = secure;
            }

            await using (stream)
            {
                var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                var target = (await reader.ReadLineAsync(_stop.Token))?.Split(' ').ElementAtOrDefault(1);
                if (target is null) return;
                long? from = null;
                while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 } header)
                    if (header.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                        from = long.Parse(header["Range: bytes=".Length..].Split('-')[0], CultureInfo.InvariantCulture);
                var parts = target.Split('?', 2);
                var request = new MediaRequest(scheme, parts[0], parts.ElementAtOrDefault(1) ?? string.Empty, from);
                Requests.Enqueue(request);
                await RouteAsync(request, new Reply(client, stream, _stop.Token));
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
        {
            // The engine closed the connection, refused the certificate, or the server is stopping.
        }
    }

    // The first path segment selects the behaviour. The rest is free, so a test can choose any name.
    private async Task RouteAsync(MediaRequest request, Reply reply)
    {
        var kind = request.Path.Split('/')[1];
        switch (kind)
        {
            case "clip": await reply.FileAsync(Clip, request.From); return;
            case "paced": await reply.FileAsync(Clip, request.From, bytesPerSecond: 12_000); return;
            case "norange": await reply.FileAsync(Clip, null, ranges: false); return;
            case "mp3": await reply.FileAsync(Audio, request.From); return;
            case "delay":
                await reply.DelayAsync(double.Parse(request.Query.Split('&')[0], CultureInfo.InvariantCulture));
                await reply.FileAsync(Clip, request.From);
                return;
            case "silent": await reply.DelayAsync(600); return;
            case "missing": await reply.StatusAsync(404); return;
            case "redirect": await reply.StatusAsync(302, Uri.UnescapeDataString(request.Query)); return;
            case "doc": await reply.TextAsync(Documents[request.Path]); return;
            // Delivers a part, waits, then continues: buffering and recovery.
            case "hiccup": await reply.FileAsync(Clip, request.From, stopAt: 30_000, pauseSeconds: 14); return;
            // Large enough that a seek must request another range instead of reading on.
            case "wave": await reply.FileAsync(Wave, request.From, bytesPerSecond: 400_000); return;
            case "stall": await reply.FileAsync(Clip, request.From, stopAt: 45_000, pauseSeconds: 600); return;
            // Cuts the connection part-way and refuses to continue.
            case "cut": await reply.FileAsync(Clip, null, ranges: false, stopAt: 45_000); return;
            case "vod":
                if (request.Path.EndsWith(".ts", StringComparison.Ordinal)) await reply.FileAsync(Stream, request.From);
                else await reply.TextAsync(Vod);
                return;
            // live/<segments per part>/...: a sliding window over the segments, in parts of 2 s each.
            case "live": await LiveAsync(request, reply); return;
            case "radio": await RadioAsync(reply); return;
            default: await reply.StatusAsync(404); return;
        }
    }

    private readonly ConcurrentDictionary<string, double> _liveStart = new();

    private async Task LiveAsync(MediaRequest request, Reply reply)
    {
        var parts = request.Path.Split('/');
        var perPart = int.Parse(parts[2], CultureInfo.InvariantCulture);
        if (Outage) { reply.Reset(); return; }
        if (parts[^1].StartsWith("part", StringComparison.Ordinal))
        {
            var index = int.Parse(parts[^1][4..^3], CultureInfo.InvariantCulture) * perPart;
            var first = Segments[index];
            var last = Segments[index + perPart - 1];
            await reply.FileAsync(Stream[first.Offset..(last.Offset + last.Length)], null, ranges: false);
            return;
        }

        var started = _liveStart.GetOrAdd(request.Path, _ => _clock.Elapsed.TotalSeconds);
        var total = Segments.Length / perPart;
        var window = Math.Min(3, total - 1);
        var end = Math.Min(total, window + (int)((_clock.Elapsed.TotalSeconds - started) / (2 * perPart)));
        var text = new StringBuilder($"#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:{2 * perPart}\n#EXT-X-MEDIA-SEQUENCE:{end - window}\n");
        for (var part = end - window; part < end; part++) text.Append($"#EXTINF:{2 * perPart}.0,\npart{part}.ts\n");
        if (EndLive) text.Append("#EXT-X-ENDLIST\n");
        await reply.TextAsync(text.ToString());
    }

    private async Task RadioAsync(Reply reply)
    {
        await reply.HeadAsync("200 OK", null);
        var watch = Stopwatch.StartNew();
        for (long sent = 0; ;)
        {
            if (Outage) { reply.Reset(); return; }
            if (EndLive) return;
            var due = (long)((watch.Elapsed.TotalSeconds + 2) * 2000); // 16 kbit/s, 2 s ahead
            while (sent < due)
            {
                var offset = (int)(sent % Audio.Length);
                var length = (int)Math.Min(due - sent, Audio.Length - offset);
                await reply.WriteAsync(Audio.AsMemory(offset, length));
                sent += length;
            }
            await reply.DelayAsync(0.1);
        }
    }

    public static string Hls(string segment, string extra = "", string server = "") =>
        $"#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:60\n{extra}#EXTINF:60.0,\n{server}{segment}\n#EXT-X-ENDLIST\n";

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var listener in _listeners) listener.Stop();
        _trusted.Dispose();
        _wrongHost.Dispose();
        File.Delete(AuthorityFile);
    }

    private sealed class Reply(TcpClient client, System.IO.Stream stream, CancellationToken stop)
    {
        public Task DelayAsync(double seconds) => Task.Delay(TimeSpan.FromSeconds(seconds), stop);

        public async Task WriteAsync(ReadOnlyMemory<byte> data)
        {
            await stream.WriteAsync(data, stop);
            await stream.FlushAsync(stop);
        }

        // Media is sent without a content type: the engine must decide by content.
        public Task HeadAsync(string status, long? length, string extra = "") =>
            WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\n{(length is null ? "" : $"Content-Length: {length}\r\n")}{extra}\r\n"));

        public Task StatusAsync(int code, string? location = null) =>
            HeadAsync($"{code} Status", 0, location is null ? "" : $"Location: {location}\r\n");

        public async Task TextAsync(string text)
        {
            var data = Encoding.UTF8.GetBytes(text);
            // FFmpeg accepts HLS only by this type or the .m3u8 extension.
            await HeadAsync("200 OK", data.Length, text.StartsWith("#EXTM3U", StringComparison.Ordinal) ? "Content-Type: application/vnd.apple.mpegurl\r\n" : "");
            await WriteAsync(data);
        }

        public async Task FileAsync(byte[] data, long? from, bool ranges = true, int bytesPerSecond = 0, int? stopAt = null, double pauseSeconds = 0)
        {
            var position = (int)(from ?? 0);
            if (from is null) await HeadAsync("200 OK", data.Length, ranges ? "Accept-Ranges: bytes\r\n" : "");
            else await HeadAsync("206 Partial Content", data.Length - position, $"Accept-Ranges: bytes\r\nContent-Range: bytes {from}-{data.Length - 1}/{data.Length}\r\n");
            if (stopAt is int limit && position < limit)
            {
                await WriteAsync(data.AsMemory(position, limit - position));
                if (pauseSeconds <= 0) { await DelayAsync(0.3); Reset(); return; }
                await DelayAsync(pauseSeconds);
                position = limit;
            }

            if (bytesPerSecond == 0) { await WriteAsync(data.AsMemory(position)); return; }
            for (; position < data.Length; position += bytesPerSecond / 10)
            {
                await WriteAsync(data.AsMemory(position, Math.Min(bytesPerSecond / 10, data.Length - position)));
                await DelayAsync(0.1);
            }
        }

        public void Reset()
        {
            client.LingerState = new LingerOption(true, 0);
            client.Client.Close();
        }
    }
}
