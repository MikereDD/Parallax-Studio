using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ParallaxStudio.App.Services;

namespace ParallaxStudio.TmdbArtwork.Tests;

// How long data from TMDB is kept, and how it is deleted (PX-514).
internal static partial class Program
{
    private const string Film = @"C:\Movies\Arrival.mkv";
    private static readonly DateTime Today = new(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly (string Name, Func<Task> Run)[] RetentionChecks =
    [
        ("180 days is shorter than any six months", LifetimeIsWithinSixMonthsAsync),
        ("an entry is used until its 180th day and replaced after it", ExpiryBoundaryAsync),
        ("an expired entry is not shown without a lookup", ExpiredOfflineAsync),
        ("reading an entry does not renew it", ReadingDoesNotRenewAsync),
        ("the recorded date outlives a copy with a new file date", CopiedProfileAsync),
        ("a copied poster and later metadata keep the original date", DerivedEntriesKeepDateAsync),
        ("the sweep runs with cache and lookups off and touches only its own files", SweepAsync),
        ("a date in the future counts as expired", FutureDateAsync),
        ("deleting removes every TMDB file and nothing else", DeleteOnlyOwnFilesAsync),
        ("a deletion stops running requests at every stage", DeleteDuringRequestAsync),
        ("a deletion wins against a write that is about to finish", DeleteDuringWritesAsync),
        ("a file in use is not shown and is deleted later", DeleteLockedFileAsync),
        ("a folder that cannot be read does not count as deleted", UnreadableFolderAsync),
        ("an interrupted deletion is finished", InterruptedDeletionAsync),
        ("only a suspended or disabled account deletes the data", AccessEndedAsync),
        ("an unclear refusal keeps the data and pauses lookups", AccessRefusedAsync),
        ("a refusal by the picture server decides nothing", PictureServerRefusalAsync),
        ("the log does not repeat what TMDB returned", LogKeepsNothingAsync),
        ("a service without a folder touches nothing", InertAsync)
    ];

    private static TmdbArtworkService At(DateTime now, HttpClient http, string? token, string? root) => new(http, token, root) { UtcNow = () => now };

    private static HttpClient Offline() => new(new FakeHandler(_ => throw new InvalidOperationException("No request may be sent.")));

    private static string Poster(TmdbArtworkService service, string title = "Arrival") => service.GetCachePath(TmdbArtworkQuery.Create(Film, title)!);

    private static string Sidecar(string poster) => Path.ChangeExtension(poster, ".json");

    // An entry as versions up to 1.0-dev.5.13 wrote it: no date inside, only the file dates.
    private static async Task<string> SeedAsync(TmdbArtworkService service, DateTime retrieved, bool metadata = true, DateTime? recorded = null, string title = "Arrival")
    {
        var poster = Poster(service, title);
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        await File.WriteAllBytesAsync(poster, TinyPng);
        File.SetLastWriteTimeUtc(poster, retrieved);
        if (!metadata) return poster;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(TinyPng));
        var fields = new Dictionary<string, object?> { ["TmdbId"] = 329865, ["MediaType"] = "movie", ["Title"] = "Arrival", ["Year"] = 2016, ["Overview"] = "Seeded plot.", ["PosterSha256"] = hash };
        if (recorded is { } date) fields["RetrievedUtc"] = date;
        await File.WriteAllTextAsync(Sidecar(poster), JsonSerializer.Serialize(fields));
        File.SetLastWriteTimeUtc(Sidecar(poster), retrieved);
        return poster;
    }

    private static string[] Names(string folder) => [.. Directory.GetFiles(folder).Select(file => Path.GetFileName(file)!).Order()];

    private static Task LifetimeIsWithinSixMonthsAsync()
    {
        for (var day = new DateTime(2023, 1, 1); day.Year < 2029; day = day.AddDays(1))
            Expect(day + TmdbArtworkService.CacheLifetime < day.AddMonths(6), $"{day:yyyy-MM-dd}: the limit must end before six months do");
        return Task.CompletedTask;
    }

    private static async Task ExpiryBoundaryAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var before = At(Today, offline, null, temp.Path);
        var poster = await SeedAsync(before, Today - TmdbArtworkService.CacheLifetime + TimeSpan.FromMinutes(1));
        Expect((await before.LoadAsync(Film, "Arrival", true, true))?.Overview == "Seeded plot.", "one minute before the limit the entry is used");

        var handler = HappySearchHandler(TinyPng);
        using var http = new HttpClient(handler);
        var now = Today + TimeSpan.FromMinutes(1);
        var after = At(now, http, "test-token", temp.Path);
        var result = await after.LoadAsync(Film, "Arrival", true, true);
        Expect(result is { TmdbId: 329865, Overview: null } && handler.Calls > 0, "at the limit the entry is looked up again");
        Expect(File.GetLastWriteTimeUtc(poster) == now && (await File.ReadAllTextAsync(Sidecar(poster))).Contains("2027-03-01T12:01:00", StringComparison.Ordinal), "the new entry starts a new period");
    }

    private static async Task ExpiredOfflineAsync()
    {
        foreach (var metadata in new[] { true, false })
        {
            using var temp = new TempDirectory();
            using var offline = Offline();
            var service = At(Today, offline, null, temp.Path);
            await SeedAsync(service, Today - TmdbArtworkService.CacheLifetime, metadata);
            var published = 0;
            Expect(await service.LoadAsync(Film, "Arrival", false, true, cachedPosterAvailable: _ => { published++; return Task.CompletedTask; }) is null && published == 0, "an expired entry must not be shown");
            Expect(Names(temp.Path).Length == 0, "an expired entry must be deleted");
        }

        // The same service long after its sweep: the limit is reached while the application is open.
        using var folder = new TempDirectory();
        using var none = Offline();
        var clock = Today;
        var open = new TmdbArtworkService(none, null, folder.Path) { UtcNow = () => clock };
        var poster = await SeedAsync(open, Today - TmdbArtworkService.CacheLifetime + TimeSpan.FromHours(2));
        Expect(await open.LoadAsync(Film, "Arrival", false, true) is not null, "precondition: still valid");
        clock += TimeSpan.FromHours(3);
        Expect(await open.LoadAsync(Film, "Arrival", false, true) is null && !File.Exists(poster), "the limit also holds within one session");
    }

    private static async Task ReadingDoesNotRenewAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var retrieved = Today - TimeSpan.FromDays(100);
        var service = At(Today, offline, null, temp.Path);
        var poster = await SeedAsync(service, retrieved);
        for (var i = 0; i < 3; i++) Expect(await service.LoadAsync(Film, "Arrival", true, true) is not null, "precondition: cache hit");
        File.SetLastAccessTimeUtc(poster, Today);
        File.SetCreationTimeUtc(poster, Today);
        Expect(File.GetLastWriteTimeUtc(poster) == retrieved, "a cache hit must not change the date");
        Expect(await At(retrieved + TmdbArtworkService.CacheLifetime, offline, null, temp.Path).LoadAsync(Film, "Arrival", true, true) is null, "access and creation dates must not count");
    }

    private static async Task CopiedProfileAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var service = At(Today, offline, null, temp.Path);
        await SeedAsync(service, Today, recorded: Today - TmdbArtworkService.CacheLifetime);
        Expect(await service.LoadAsync(Film, "Arrival", true, true) is null && Names(temp.Path).Length == 0, "the date inside the metadata counts when the files were copied later");
    }

    private static async Task DerivedEntriesKeepDateAsync()
    {
        var retrieved = Today - TimeSpan.FromDays(170);
        // Metadata added to an old poster.
        using (var temp = new TempDirectory())
        {
            using var http = new HttpClient(HappySearchHandler(TinyPng));
            var service = At(Today, http, "test-token", temp.Path);
            var poster = await SeedAsync(service, retrieved, metadata: false);
            Expect((await service.LoadAsync(Film, "Arrival", true, true))?.TmdbId == 329865 && File.Exists(Sidecar(poster)), "precondition: metadata was added");
            Expect(File.GetLastWriteTimeUtc(poster) == retrieved && File.GetLastWriteTimeUtc(Sidecar(poster)) == retrieved, "added metadata must not start a new period");
            using var offline = Offline();
            Expect(await At(Today + TimeSpan.FromDays(10), offline, null, temp.Path).LoadAsync(Film, "Arrival", true, true) is null, "poster and metadata expire together");
        }

        // A poster copied to a runtime-specific entry.
        using (var temp = new TempDirectory())
        {
            const string disc = @"Blu-ray disc • D:\";
            using var http = new HttpClient(new FakeHandler(request =>
            {
                var url = request.RequestUri!.AbsoluteUri;
                if (url.Contains("/search/movie", StringComparison.Ordinal))
                    return Json("""{"results":[{"id":1,"title":"The Road","release_date":"2009-01-01","poster_path":"/a.jpg"},{"id":2,"title":"The Road","release_date":"1987-01-01","poster_path":"/b.jpg"}]}""");
                return url.Contains("/3/movie/1?", StringComparison.Ordinal) ? Json("""{"runtime":111}""") : url.Contains("/3/movie/2?", StringComparison.Ordinal) ? Json("""{"runtime":85}""") : new(HttpStatusCode.NotFound);
            }));
            var service = At(Today, http, "test-token", temp.Path);
            var generic = service.GetCachePath(TmdbArtworkQuery.Create(disc, "The Road")!);
            await File.WriteAllBytesAsync(generic, TinyPng);
            File.SetLastWriteTimeUtc(generic, retrieved);
            Expect((await service.LoadAsync(disc, "The Road", true, true, playbackDuration: TimeSpan.FromMinutes(111)))?.TmdbId == 1, "precondition: resolved by running time");
            var copies = Directory.GetFiles(temp.Path).Where(file => file != generic).ToArray();
            Expect(copies.Length == 2 && copies.All(file => File.GetLastWriteTimeUtc(file) == retrieved), "the copy must keep the date of the original poster");
            Expect((await File.ReadAllTextAsync(copies.Single(file => file.EndsWith(".json", StringComparison.Ordinal)))).Contains($"{retrieved:yyyy-MM-dd}", StringComparison.Ordinal), "the recorded date is the original one");
        }
    }

    private static async Task SweepAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var service = At(Today, offline, null, temp.Path);
        var expired = Today - TimeSpan.FromDays(400);
        var old = await SeedAsync(service, expired);
        var kept = await SeedAsync(service, Today - TimeSpan.FromDays(20), title: "Dune");
        await File.WriteAllBytesAsync(old + "." + Guid.NewGuid().ToString("N") + ".tmp", TinyPng);
        foreach (var leftover in Directory.GetFiles(temp.Path, "*.tmp")) File.SetLastWriteTimeUtc(leftover, expired);
        string[] foreign = ["poster.jpg", "notes.json", "settings.json", new string('a', 64) + ".jpg", new string('g', 64) + ".image", new string('a', 63) + ".image"];
        foreach (var name in foreign)
        {
            await File.WriteAllTextAsync(Path.Combine(temp.Path, name), name);
            File.SetLastWriteTimeUtc(Path.Combine(temp.Path, name), expired);
        }
        var nested = Path.Combine(Directory.CreateDirectory(Path.Combine(temp.Path, "sub")).FullName, Path.GetFileName(old));
        await File.WriteAllBytesAsync(nested, TinyPng);
        File.SetLastWriteTimeUtc(nested, expired);

        // Both settings off: a load still triggers the sweep, but returns nothing.
        Expect(await service.LoadAsync(Film, "Something else", false, false) is null, "nothing is loaded with both settings off");
        Expect(Names(temp.Path).SequenceEqual(foreign.Append(Path.GetFileName(kept)).Append(Path.GetFileName(Sidecar(kept))).Order()), $"left: {string.Join(", ", Names(temp.Path))}");
        Expect(File.Exists(nested), "other folders are not searched");
        Expect(await service.SweepAsync() == 0, "nothing else has expired");
    }

    private static async Task FutureDateAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var service = At(Today, offline, null, temp.Path);
        await SeedAsync(service, Today + TimeSpan.FromHours(2));
        Expect(await service.LoadAsync(Film, "Arrival", true, true) is not null, "a small clock correction must not delete anything");
        await SeedAsync(service, Today + TimeSpan.FromDays(2));
        Expect(await At(Today, offline, null, temp.Path).LoadAsync(Film, "Arrival", true, true) is null, "an entry must not outlive the limit because of a wrong clock");
    }

    private static async Task DeleteOnlyOwnFilesAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var root = Path.Combine(temp.Path, "cache", "artwork", "tmdb");
        var service = At(Today, offline, null, root);
        await SeedAsync(service, Today);
        await SeedAsync(service, Today, title: "Dune");
        string[] others = [@"settings.json", @"resume.json", @"services.json", @"preserved-services.json", @"services\one\Cookies", @"cache\other.bin", @"cache\artwork\poster.jpg", @"cache\artwork\tmdb\folder.jpg", @"logs\parallax-studio.log"];
        foreach (var other in others)
        {
            var path = Path.Combine(temp.Path, other);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, other);
        }

        Expect(await service.DeleteDataAsync() is { Deleted: 4, Failed: 0, IsComplete: true }, "four TMDB files are deleted");
        var left = Directory.GetFiles(temp.Path, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(temp.Path, file)).Order().ToArray();
        Expect(left.SequenceEqual(others.Order()), $"left: {string.Join(", ", left)}");
        foreach (var other in others) Expect(await File.ReadAllTextAsync(Path.Combine(temp.Path, other)) == other, $"{other} must be unchanged");
        Expect(await service.DeleteDataAsync() is { Deleted: 0, IsComplete: true }, "deleting again does nothing");
        Expect(await service.LoadAsync(Film, "Arrival", false, true) is null, "nothing is left to show");
    }

    private static async Task DeleteDuringRequestAsync()
    {
        foreach (var stage in new[] { "/search/movie", "/3/configuration", "image.tmdb.org" })
        foreach (var honorsCancellation in new[] { true, false })
        foreach (var legacyPoster in new[] { true, false })
        {
            if (legacyPoster && stage != "/search/movie") continue; // An existing poster is not downloaded again.
            using var temp = new TempDirectory();
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var answers = HappySearchHandler(TinyPng);
            using var happy = new HttpClient(answers);
            using var http = new HttpClient(new FakeHandler(async (request, cancellation) =>
            {
                if (request.RequestUri!.AbsoluteUri.Contains(stage, StringComparison.Ordinal))
                {
                    reached.TrySetResult();
                    // The answer may already be on its way when the request is cancelled.
                    await (honorsCancellation ? release.Task.WaitAsync(cancellation) : release.Task);
                }
                return await happy.GetAsync(request.RequestUri, CancellationToken.None);
            }));
            var service = At(Today, http, "test-token", temp.Path);
            if (legacyPoster) await SeedAsync(service, Today, metadata: false);
            var load = service.LoadAsync(Film, "Arrival", true, true);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var deletion = await service.DeleteDataAsync().WaitAsync(TimeSpan.FromSeconds(5));
            release.TrySetResult();
            var name = $"{stage}, {(honorsCancellation ? "cancelled" : "answered late")}{(legacyPoster ? ", old poster" : string.Empty)}";
            Expect(await load.WaitAsync(TimeSpan.FromSeconds(5)) is null, $"{name}: the request must return nothing");
            Expect(deletion.IsComplete && Names(temp.Path).Length == 0, $"{name}: nothing may be written after the deletion, found {string.Join(", ", Names(temp.Path))}");
            // Only an explicit new lookup may fill the cache again.
            Expect(await service.LoadAsync(Film, "Arrival", true, true).WaitAsync(TimeSpan.FromSeconds(5)) is not null && Names(temp.Path).Length == 2, $"{name}: a later lookup works normally");
        }
    }

    private static async Task DeleteDuringWritesAsync()
    {
        // Many lookups against many deletions. A lookup that finished first has a result, and its files are gone
        // again. One that began afterwards has a result and files. One that was interrupted must have neither.
        using var temp = new TempDirectory();
        var interrupted = 0;
        for (var round = 0; round < 200; round++)
        {
            using var http = new HttpClient(HappySearchHandler(TinyPng));
            // Every second round starts without the folder, which the first write then creates.
            var folder = round % 2 == 0 ? temp.Path : Path.Combine(temp.Path, $"new-{round}");
            var service = At(Today, http, "test-token", folder);
            string Source(int i) => $@"C:\Movies\{i}\Arrival.mkv";
            var loads = Enumerable.Range(0, 8).Select(i => Task.Run(() => service.LoadAsync(Source(i), "Arrival", true, true))).ToArray();
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed.TotalMilliseconds < round % 20 * 0.2;) Thread.SpinWait(20);
            Expect((await service.DeleteDataAsync()).IsComplete, "the deletion must be complete");
            var results = await Task.WhenAll(loads);
            for (var i = 0; i < loads.Length; i++)
            {
                if (results[i] is not null) continue;
                interrupted++;
                var poster = service.GetCachePath(TmdbArtworkQuery.Create(Source(i), "Arrival")!);
                Expect(!File.Exists(poster) && !File.Exists(Sidecar(poster)), $"round {round}: an interrupted lookup wrote its files after the deletion");
            }
            Expect(!Directory.Exists(folder) || !Names(folder).Any(name => name.EndsWith(".tmp", StringComparison.Ordinal) || name.EndsWith(".pending", StringComparison.Ordinal)), "no temporary file or marker is left");
            await service.DeleteDataAsync();
        }
        Expect(interrupted > 20, $"the check must meet running lookups, but it interrupted only {interrupted}");
    }

    private static async Task DeleteLockedFileAsync()
    {
        using var temp = new TempDirectory();
        var handler = HappySearchHandler(TinyPng);
        using var http = new HttpClient(handler);
        var service = At(Today, http, "test-token", temp.Path);
        var poster = await SeedAsync(service, Today);
        using (File.Open(poster, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Expect(await service.DeleteDataAsync() is { Deleted: 1, Failed: 1, IsComplete: false }, "a file in use is reported");
            Expect(await service.LoadAsync(Film, "Arrival", false, true) is null, "a file that should be gone must not be shown");
            Expect(await service.LoadAsync(Film, "Arrival", true, true) is not null && File.Exists(poster) && !File.Exists(Sidecar(poster)), "nothing is added while the deletion is unfinished");
            Expect(await At(Today, http, null, temp.Path).LoadAsync(Film, "Arrival", false, true) is null, "nor after a restart, while the file is still in use");
        }

        var restarted = At(Today, http, null, temp.Path);
        Expect(await restarted.SweepAsync() == 1 && Names(temp.Path).Length == 0, $"the next start finishes the deletion: {string.Join(", ", Names(temp.Path))}");
    }

    private static async Task UnreadableFolderAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var root = Path.Combine(temp.Path, "tmdb");
        var service = At(Today, offline, null, root);
        await SeedAsync(service, Today);
        var folder = new DirectoryInfo(root);
        var denied = folder.GetAccessControl();
        denied.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny));
        folder.SetAccessControl(denied);
        try
        {
            Expect(await service.DeleteDataAsync() is { IsComplete: false }, "an unreadable folder must be reported");
            Expect(await service.LoadAsync(Film, "Arrival", false, true) is null, "its content must not be shown");
        }
        finally
        {
            denied.RemoveAccessRuleAll(new(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny));
            folder.SetAccessControl(denied);
        }

        Expect(await At(Today, offline, null, root).SweepAsync() == 2 && Names(root).Length == 0, "the next start deletes it");
    }

    private static async Task InterruptedDeletionAsync()
    {
        using var temp = new TempDirectory();
        using var offline = Offline();
        var service = At(Today, offline, null, temp.Path);
        await SeedAsync(service, Today);
        await File.WriteAllBytesAsync(Path.Combine(temp.Path, "delete.pending"), []);
        Expect(await service.LoadAsync(Film, "Arrival", false, true) is null && Names(temp.Path).Length == 0, "a deletion that was cut short is finished before anything is shown");
    }

    private static HttpResponseMessage Refusal(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task AccessEndedAsync()
    {
        foreach (var code in new[] { 10, 31 })
        foreach (var stage in new[] { "/search/movie", "/search/tv", "/3/configuration" })
        {
            using var temp = new TempDirectory();
            var happy = HappySearchHandler(TinyPng);
            using var answers = new HttpClient(happy);
            var handler = new FakeHandler(async (request, _) =>
                request.RequestUri!.AbsoluteUri.Contains(stage, StringComparison.Ordinal) ? Refusal(HttpStatusCode.Unauthorized, $$"""{"success":false,"status_code":{{code}},"status_message":"..."}""")
                : stage == "/search/tv" ? Json("""{"results":[]}""") : await answers.GetAsync(request.RequestUri));
            using var http = new HttpClient(handler);
            var service = At(Today, http, "test-token", temp.Path);
            await SeedAsync(service, Today, title: "Dune");
            var foreign = Path.Combine(temp.Path, "folder.jpg");
            await File.WriteAllTextAsync(foreign, "own artwork");
            var ended = new List<TmdbDeletion>();
            service.AccessEnded += ended.Add;

            Expect(await service.LoadAsync(Film, "Arrival", true, true) is null, $"{code} at {stage}: nothing is shown");
            Expect(ended is [{ Deleted: 2, Failed: 0 }] && Names(temp.Path).SequenceEqual(["folder.jpg"]), $"{code} at {stage}: the TMDB data must be deleted, left: {string.Join(", ", Names(temp.Path))}");
            Expect(service.ConfigurationStatus.Contains($"code {code}", StringComparison.Ordinal) && service.ConfigurationStatus.Contains("deleted", StringComparison.Ordinal), service.ConfigurationStatus);
            var calls = handler.Calls;
            Expect(await service.LoadAsync(Film, "Arrival", true, true) is null && handler.Calls == calls && ended.Count == 1, $"{code} at {stage}: no further request is sent");
        }
    }

    private static async Task AccessRefusedAsync()
    {
        (HttpStatusCode Status, string Body)[] unclear =
        [
            (HttpStatusCode.Unauthorized, """{"success":false,"status_code":7,"status_message":"Invalid API key: You must be granted a valid key."}"""),
            (HttpStatusCode.Unauthorized, """{"status_code":3}"""), (HttpStatusCode.Unauthorized, """{"status_code":14}"""),
            (HttpStatusCode.Unauthorized, """{"status_code":35}"""), (HttpStatusCode.Forbidden, """{"status_code":45,"status_message":"This user has been suspended."}"""),
            (HttpStatusCode.Forbidden, """{"status_code":10}"""), (HttpStatusCode.Forbidden, "<html>blocked by a proxy, status_code 10</html>"),
            (HttpStatusCode.Unauthorized, ""), (HttpStatusCode.Unauthorized, "[10]"), (HttpStatusCode.Unauthorized, """{"status_code":"10"}"""),
            (HttpStatusCode.Unauthorized, """{"status_code":10,"padding":" """ + new string('x', 8000) + "\"}")
        ];
        (HttpStatusCode Status, string Body)[] temporary =
        [
            (HttpStatusCode.TooManyRequests, """{"status_code":25}"""), (HttpStatusCode.InternalServerError, """{"status_code":10}"""),
            (HttpStatusCode.ServiceUnavailable, """{"status_code":9}"""), (HttpStatusCode.NotFound, """{"status_code":31}"""), (HttpStatusCode.OK, """{"status_code":10}""")
        ];
        foreach (var (status, body) in unclear.Concat(temporary))
        {
            var pauses = unclear.Contains((status, body));
            var name = $"{(int)status} {body[..Math.Min(40, body.Length)]}";
            using var temp = new TempDirectory();
            var handler = new FakeHandler(_ => Refusal(status, body));
            using var http = new HttpClient(handler);
            var service = At(Today, http, "test-token", temp.Path);
            var poster = await SeedAsync(service, Today, metadata: false);
            await SeedAsync(service, Today, title: "Dune");
            service.AccessEnded += _ => throw new InvalidOperationException($"{name}: must not count as the end of access");
            var before = Names(temp.Path);
            Expect(await service.LoadAsync(Film, "Arrival", true, true) is { Poster: not null }, $"{name}: cached artwork stays usable");
            Expect(Names(temp.Path).SequenceEqual(before) && (await File.ReadAllBytesAsync(poster)).SequenceEqual(TinyPng), $"{name}: nothing may be deleted");
            var calls = handler.Calls;
            await service.LoadAsync(@"C:\Movies\Other.mkv", "Other", true, true);
            Expect((handler.Calls == calls) == pauses, $"{name}: {(pauses ? "a refused token must not be sent again" : "a temporary failure must not pause lookups")}");
            Expect(service.ConfigurationStatus.Contains("did not accept", StringComparison.Ordinal) == pauses, $"{name}: {service.ConfigurationStatus}");
            if (!pauses) continue;
            service.RetryAccess();
            await service.LoadAsync(@"C:\Movies\Other.mkv", "Other", true, true);
            Expect(handler.Calls > calls, $"{name}: turning lookups on again tries again");
        }
    }

    private static async Task PictureServerRefusalAsync()
    {
        using var temp = new TempDirectory();
        using var answers = new HttpClient(HappySearchHandler(TinyPng));
        using var http = new HttpClient(new FakeHandler(async (request, _) => request.RequestUri!.Host == "image.tmdb.org"
            ? Refusal(HttpStatusCode.Unauthorized, """{"status_code":10}""") : await answers.GetAsync(request.RequestUri)));
        var service = At(Today, http, "test-token", temp.Path);
        await SeedAsync(service, Today, title: "Dune");
        service.AccessEnded += _ => throw new InvalidOperationException("The picture server receives no token");
        Expect(await service.LoadAsync(Film, "Arrival", true, true) is null && Names(temp.Path).Length == 2, "the cache stays");

        // An answer that does not come from TMDB's API, for example after a redirect.
        using var redirected = new HttpClient(new FakeHandler(_ =>
        {
            var answer = Refusal(HttpStatusCode.Unauthorized, """{"status_code":10}""");
            answer.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://portal.example/login");
            return answer;
        }));
        var other = At(Today, redirected, "test-token", temp.Path);
        other.AccessEnded += _ => throw new InvalidOperationException("Another server cannot speak for TMDB");
        Expect(await other.LoadAsync(Film, "Arrival", true, true) is null && Names(temp.Path).Length == 2, "the cache stays after a redirect");
    }

    private static async Task LogKeepsNothingAsync()
    {
        using var temp = new TempDirectory();
        using var http = new HttpClient(new FakeHandler(request => request.RequestUri!.AbsoluteUri switch
        {
            var url when url.Contains("/search/movie", StringComparison.Ordinal) => Json("""{"results":[{"id":5,"title":"RETURNED LOCAL TITLE","original_title":"Arrival","release_date":"1983-11-10","overview":"RETURNED PLOT","poster_path":"/RETURNEDPATH.jpg"}]}"""),
            var url when url.EndsWith("/3/configuration", StringComparison.Ordinal) => Json("""{"images":{"secure_base_url":"https://image.tmdb.org/t/p/","poster_sizes":["w500"]}}"""),
            _ => Bytes(TinyPng)
        }));
        var lines = new List<string>();
        var service = At(Today, http, "test-token", temp.Path);
        for (var i = 0; i < 2; i++)
            Expect((await service.LoadAsync(Film, "Arrival", true, true, log: line => { lines.Add(line); return Task.CompletedTask; }))?.Title == "RETURNED LOCAL TITLE", "precondition: matched, then cached");
        Expect(lines.Count == 2 && !lines.Any(line => line.Contains("RETURNED", StringComparison.Ordinal) || line.Contains("1983", StringComparison.Ordinal)), string.Join(" | ", lines));
    }

    private static async Task InertAsync()
    {
        var service = TmdbArtworkService.CreateInert();
        Expect(!service.IsConfigured && await service.LoadAsync(Film, "Arrival", true, true) is null, "nothing is looked up or read");
        Expect(await service.SweepAsync() == 0 && await service.DeleteDataAsync() is { Deleted: 0, Failed: 0 }, "nothing is deleted");
    }
}
