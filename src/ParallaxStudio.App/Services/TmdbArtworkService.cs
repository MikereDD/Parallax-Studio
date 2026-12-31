using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ParallaxStudio.App.Services;

public sealed record TmdbArtworkQuery(string Title, int? Year, string CacheIdentity)
{
    private static readonly Regex BracketedYear = new(
        @"[\[\(\{](?<year>19\d{2}|20\d{2})[\]\)\}]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OpticalSuffix = new(
        @"\s+[—–-]\s+(?:Title\s+\d+|\d+\s+chapter\(s\).*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ReleaseSuffix = new(
        @"\s+\b(?:2160p|1080p|720p|480p|uhd|blu-?ray|bdrip|remux|web-?dl|webrip|hdtv|x264|x265|h\.?264|h\.?265|hevc|av1|hdr10\+?|hdr|dolby[ ._-]?vision|dv|truehd|dts(?:-hd)?|aac)\b.*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DvdTvBoxSet = new(
        @"^(?<title>.+?)\s+(?:COMPLETE\s+)?(?:SERIES|SEASON)\s+(?<year>19\d{2}|20\d{2})(?:\s+(?:(?:DISC|DISK)\s*\d+|D\s*\d+))?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Punctuation = new(@"[^\p{L}\p{Nd}]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string NormalizedTitle => Normalize(Title);

    public string CacheKey
    {
        get
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(CacheIdentity));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }

    public static TmdbArtworkQuery? Create(string? source, string? playbackTitle)
    {
        var isOptical = IsOptical(source);
        var raw = playbackTitle?.Trim();

        if (string.IsNullOrWhiteSpace(raw) && !isOptical && IsLocalFile(source))
        {
            try { raw = Path.GetFileNameWithoutExtension(source); }
            catch (ArgumentException) { raw = null; }
        }

        if (string.IsNullOrWhiteSpace(raw)) return null;

        raw = raw.Replace('_', ' ').Replace('.', ' ');
        raw = OpticalSuffix.Replace(raw, string.Empty);

        int? year = null;
        var yearMatch = BracketedYear.Match(raw);
        if (yearMatch.Success && int.TryParse(yearMatch.Groups["year"].Value, out var parsedYear))
        {
            year = parsedYear;
            raw = BracketedYear.Replace(raw, " ");
        }

        raw = ReleaseSuffix.Replace(raw, string.Empty);
        raw = Whitespace.Replace(raw, " ").Trim(' ', '-', '–', '—', '.', '_');

        if (raw.Length < 2) return null;

        var normalized = Normalize(raw);
        if (normalized.Length < 2) return null;

        string identity;
        if (isOptical)
        {
            var kind = source?.StartsWith("Blu-ray disc", StringComparison.OrdinalIgnoreCase) == true ? "bluray" : "dvd";
            // Do not include D:\ / E:\ in optical identity. The poster belongs to the
            // disc/title, not the physical drive that happened to read it.
            identity = $"{kind}|{normalized}|{year?.ToString() ?? string.Empty}";
        }
        else
        {
            var pathIdentity = string.Empty;
            if (IsLocalFile(source))
            {
                try { pathIdentity = Path.GetFullPath(source!).ToUpperInvariant(); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
            identity = $"file|{pathIdentity}|{normalized}|{year?.ToString() ?? string.Empty}";
        }

        return new TmdbArtworkQuery(raw, year, identity);
    }

    public static TmdbTvBoxSetHint? CreateDvdTvBoxSetHint(
        string? source,
        string? playbackTitle)
    {
        if (source?.StartsWith(
                "DVD disc",
                StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        var raw = playbackTitle?.Trim();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        raw = raw.Replace('_', ' ').Replace('.', ' ');
        raw = OpticalSuffix.Replace(raw, string.Empty);
        raw = Whitespace.Replace(raw, " ")
            .Trim(' ', '-', '–', '—', '.', '_');

        var match = DvdTvBoxSet.Match(raw);
        if (!match.Success)
            return null;

        var title = Whitespace.Replace(
            match.Groups["title"].Value,
            " ").Trim();

        if (Normalize(title).Length < 2)
            return null;

        if (!int.TryParse(
                match.Groups["year"].Value,
                out var seasonYear))
        {
            return null;
        }

        return new TmdbTvBoxSetHint(
            title,
            seasonYear);
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var normalized = Punctuation.Replace(value.Trim().ToLowerInvariant(), " ");
        return Whitespace.Replace(normalized, " ").Trim();
    }

    private static bool IsOptical(string? source) =>
        source?.StartsWith("Blu-ray disc", StringComparison.OrdinalIgnoreCase) == true ||
        source?.StartsWith("DVD disc", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsLocalFile(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || IsOptical(source)) return false;
        try { return Path.IsPathFullyQualified(source); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
    }
}

public sealed record TmdbTvBoxSetHint(string SearchTitle, int SeasonYear);

public sealed record TmdbArtworkCandidate(
    int Id,
    string MediaType,
    string Title,
    string? OriginalTitle,
    int? Year,
    string? PosterPath,
    string? Overview);

/// <summary>
/// One accepted TMDB match. The poster and the overview always come from the same
/// candidate; refused or ambiguous lookups produce no result at all.
/// </summary>
public sealed record TmdbMediaResult(
    ImageSource Poster,
    int? TmdbId,
    string MediaType,
    string Title,
    int? Year,
    string? Overview);

/// <summary>What a deletion of the TMDB data did. Files that are left are deleted later and not used until then.</summary>
public readonly record struct TmdbDeletion(int Deleted, int Failed)
{
    public bool IsComplete => Failed == 0;
}

/// <summary>
/// Optional TMDB poster resolver. It never touches the playback backend or optical media.
/// Local artwork remains the first resolver in MainViewModel; this service only handles
/// Parallax-owned cache and online TMDB lookup.
/// </summary>
public sealed class TmdbArtworkService
{
    public const string TokenEnvironmentVariable = "PARALLAX_TMDB_TOKEN";
    private const long MaximumPosterBytes = 16 * 1024 * 1024;
    private const long MaximumMetadataBytes = 64 * 1024;
    private const int MaximumOverviewLength = 4000;
    private const double RuntimeToleranceMinutes = 3.0;
    private const int MaximumDecodeDimension = 480;
    private const int MaximumSourceDimension = 32768;

    private static readonly HttpClient SharedHttpClient = CreateSharedClient();

    /// <summary>
    /// TMDB allows at most six months. 180 days is shorter than any six calendar months.
    /// </summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(180);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromDays(1);
    private const string PendingDeletionName = "delete.pending";

    // Only files this service writes. Anything else in the folder belongs to someone else.
    private static readonly Regex OwnedFile = new(
        @"^[0-9a-f]{64}\.(?:image|json)(?:\.[0-9a-f]{32}\.tmp)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly string? _token;
    private readonly string? _cacheRoot;
    // Guards every change to the cache folder, so that a deletion and a write cannot overlap.
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    // Raised by a deletion. Work that began under an earlier value may not write or return anything.
    private int _generation;
    private CancellationTokenSource _requests = new();
    private long _lastSweepTicks;
    private volatile string? _refusal;
    private TmdbImageConfiguration? _imageConfiguration;

    /// <summary>Knows no token and no folder: it neither looks anything up nor touches a cache. For
    /// callers that do not supply a service, so that tests can never reach the user's own cache.</summary>
    public static TmdbArtworkService CreateInert() => new(SharedHttpClient, null, null);

    /// <summary>Raised once TMDB has said that the account behind the token is suspended or disabled.
    /// The cached data is deleted by then, or marked for deletion.</summary>
    public event Action<TmdbDeletion>? AccessEnded;

    /// <summary>Test seam for the cache age.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public TmdbArtworkService()
        : this(
            SharedHttpClient,
            Environment.GetEnvironmentVariable(TokenEnvironmentVariable),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ParallaxStudio", "cache", "artwork", "tmdb"))
    {
    }

    public TmdbArtworkService(HttpClient httpClient, string? token, string? cacheRoot)
    {
        _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _cacheRoot = cacheRoot is not null && string.IsNullOrWhiteSpace(cacheRoot)
            ? throw new ArgumentException("The cache root must not be blank.", nameof(cacheRoot))
            : cacheRoot;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_token);

    public string ConfigurationStatus => _refusal ?? (IsConfigured
        ? $"TMDB ready via {TokenEnvironmentVariable}. Local artwork remains preferred."
        : $"TMDB is not configured. Set {TokenEnvironmentVariable}; cached posters can still be used.");

    /// <summary>Lets lookups run again after TMDB refused them, when the user turns them on again.</summary>
    public void RetryAccess() => _refusal = null;

    public string GetCachePath(TmdbArtworkQuery query) =>
        Path.Combine(_cacheRoot ?? string.Empty, $"{query.CacheKey}.image");

    private string? GetRuntimeCachePath(
        TmdbArtworkQuery query,
        TimeSpan? playbackDuration)
    {
        if (playbackDuration is not { } duration || duration <= TimeSpan.Zero)
            return null;

        var runtimeMinutes = (int)Math.Round(
            duration.TotalMinutes,
            MidpointRounding.AwayFromZero);

        var identity = $"{query.CacheIdentity}|runtime:{runtimeMinutes}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));

        return Path.Combine(
            _cacheRoot ?? string.Empty,
            $"{Convert.ToHexString(hash).ToLowerInvariant()}.image");
    }

    // Cache-hit publication is awaited before online backfill starts. Callers can
    // show valid artwork immediately, then await the final accepted metadata result.
    public async Task<TmdbMediaResult?> LoadAsync(
        string? source,
        string? playbackTitle,
        bool onlineEnabled,
        bool cacheEnabled,
        CancellationToken cancellationToken = default,
        TimeSpan? playbackDuration = null,
        Func<string, Task>? log = null,
        Func<TmdbMediaResult, Task>? cachedPosterAvailable = null)
    {
        // The generation is read first: a deletion between the two lines cancels nothing here,
        // but the older generation still keeps this request from writing or returning anything.
        var generation = Volatile.Read(ref _generation);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Volatile.Read(ref _requests).Token);
        try
        {
            if (Volatile.Read(ref _lastSweepTicks) is var last && UtcNow().Ticks - last > SweepInterval.Ticks)
                await SweepAsync(linked.Token).ConfigureAwait(false);
            // Data that could not be deleted yet must neither be shown nor added to.
            var useCache = cacheEnabled && _cacheRoot is not null && !File.Exists(PendingDeletionPath);
            var result = await LoadCoreAsync(source, playbackTitle, onlineEnabled && _refusal is null, useCache, generation, linked.Token, playbackDuration, log,
                cachedPosterAvailable is null ? null : cached => generation == Volatile.Read(ref _generation) ? cachedPosterAvailable(cached) : Task.CompletedTask).ConfigureAwait(false);
            return generation == Volatile.Read(ref _generation) ? result : null;
        }
        catch (TmdbAccessException ex) when (ex.HasEnded)
        {
            if (generation != Volatile.Read(ref _generation)) return null;
            _refusal = "TMDB ended access."; // No other request may start while the data is deleted.
            var deletion = await DeleteDataAsync().ConfigureAwait(false);
            _refusal = $"TMDB reported that the account of this token is no longer active (code {ex.Code}). " +
                (deletion.IsComplete ? "The TMDB data on this computer was deleted." : "Some TMDB data could not be deleted yet; Parallax Studio tries again at the next start.");
            await LogAsync(log, $"Artwork: TMDB ended access (HTTP {(int)ex.Status}, code {ex.Code}). Cached TMDB files deleted: {deletion.Deleted}, not deleted: {deletion.Failed}.").ConfigureAwait(false);
            AccessEnded?.Invoke(deletion);
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && linked.IsCancellationRequested)
        {
            return null; // A deletion stopped this request; for the caller nothing was found.
        }
    }

    private async Task<TmdbMediaResult?> LoadCoreAsync(
        string? source,
        string? playbackTitle,
        bool onlineEnabled,
        bool cacheEnabled,
        int generation,
        CancellationToken cancellationToken,
        TimeSpan? playbackDuration,
        Func<string, Task>? log,
        Func<TmdbMediaResult, Task>? cachedPosterAvailable)
    {
        var query = TmdbArtworkQuery.Create(source, playbackTitle);
        if (query is null) return null;

        var genericCachePath = GetCachePath(query);
        var runtimeCachePath = GetRuntimeCachePath(query, playbackDuration);

        CachedPoster? cachedPoster = null;
        string? cachedPosterPath = null;
        TmdbMediaResult? cachedResult = null;
        if (cacheEnabled)
        {
            foreach (var path in new[] { runtimeCachePath, genericCachePath }.OfType<string>())
            {
                if (HasExpired(path))
                {
                    await SweepAsync(cancellationToken).ConfigureAwait(false);
                    continue; // Not shown, even if it could not be deleted.
                }

                cachedPoster = await LoadCachedAsync(path, cancellationToken).ConfigureAwait(false);
                if (cachedPoster is null) continue;
                cachedPosterPath = path;
                var metadata = await LoadCachedMetadataAsync(
                    GetMetadataPath(path), cachedPoster.Sha256, cancellationToken).ConfigureAwait(false);
                cachedResult = FromCache(cachedPoster, query, metadata);
                await LogAsync(log, $"Artwork: TMDB cache hit for '{query.Title}'{(path == runtimeCachePath ? " (runtime-disambiguated)" : string.Empty)}.").ConfigureAwait(false);
                if (metadata is not null || !onlineEnabled || !IsConfigured) return cachedResult;

                // A legacy poster is already usable. Publish it before awaiting the
                // same conservative resolver used by a fresh lookup below.
                if (cachedPosterAvailable is not null)
                    await cachedPosterAvailable(cachedResult).ConfigureAwait(false);
                break;
            }
        }

        if (!onlineEnabled) return cachedResult;
        if (!IsConfigured)
        {
            await LogAsync(log, $"Artwork: TMDB lookup unavailable for '{query.Title}'; continuing without online artwork.").ConfigureAwait(false);
            return cachedResult;
        }

        try
        {
            var movieCandidates = await SearchAsync("movie", query, cancellationToken).ConfigureAwait(false);
            var movieMatches = EligibleExactCandidates(query, movieCandidates);
            var match = SelectBestCandidate(query, movieCandidates);
            var resolvedByRuntime = false;
            var resolvedByBoxSet = false;

            if (match is null && movieMatches.Length > 0)
            {
                match = await ResolveMovieByRuntimeAsync(
                    movieMatches,
                    playbackDuration,
                    cancellationToken).ConfigureAwait(false);

                resolvedByRuntime = match is not null;
            }


            // Movie candidates existed but could not be resolved uniquely.
            // Do not turn a movie ambiguity into an unrelated TV match.
            if (match is null && movieMatches.Length > 0)
            {
                await LogAsync(log, $"Artwork: TMDB lookup for '{query.Title}' refused: {movieMatches.Length} eligible movie candidates could not be resolved uniquely.").ConfigureAwait(false);
                return cachedResult;
            }

            if (match is null)
            {
                var tvCandidates = await SearchAsync("tv", query, cancellationToken).ConfigureAwait(false);
                var tvMatches = EligibleExactCandidates(query, tvCandidates);
                match = SelectBestCandidate(query, tvCandidates);
                if (match is null && tvMatches.Length == 0)
                {
                    match = await ResolveDvdTvBoxSetAsync(
                        source,
                        playbackTitle,
                        cancellationToken).ConfigureAwait(false);
                    resolvedByBoxSet = match is not null;
                }

                if (match is null)
                {
                    await LogAsync(log, $"Artwork: TMDB lookup for '{query.Title}' found no eligible match; no poster applied.").ConfigureAwait(false);
                    return cachedResult;
                }
            }

            var image = cachedPoster?.Image;
            var bytes = cachedPoster?.Bytes;
            if (image is null)
            {
                if (string.IsNullOrWhiteSpace(match.PosterPath)) return cachedResult;
                var configuration = await GetImageConfigurationAsync(cancellationToken).ConfigureAwait(false);
                if (configuration is null) return cachedResult;
                var imageUrl = configuration.BuildPosterUrl(match.PosterPath);
                bytes = await DownloadPosterAsync(imageUrl, cancellationToken).ConfigureAwait(false);
                if (bytes is null) return cachedResult;
                image = await DecodeBytesAsync(bytes, cancellationToken).ConfigureAwait(false);
                if (image is null) return cachedResult;
            }

            if (cacheEnabled)
            {
                var selectedCachePath =
                    resolvedByRuntime && runtimeCachePath is not null
                        ? runtimeCachePath
                        : cachedPosterPath ?? genericCachePath;

                // Preserve existing artwork. A generic legacy poster may be copied
                // to a runtime-specific entry, but its generic sidecar stays absent.
                // Copied or enriched artwork keeps the date on which TMDB supplied it.
                var retrieved = cachedPosterPath is null ? UtcNow() : RetrievedUtc(cachedPosterPath);
                if (selectedCachePath != cachedPosterPath)
                    await SaveCacheAsync(selectedCachePath, bytes!, retrieved, generation, cancellationToken).ConfigureAwait(false);

                await SaveMetadataCacheAsync(
                    GetMetadataPath(selectedCachePath),
                    new TmdbCachedMetadata(
                        match.Id,
                        match.MediaType,
                        match.Title,
                        match.Year,
                        TruncateOverview(match.Overview),
                        Convert.ToHexString(SHA256.HashData(bytes!)),
                        retrieved),
                    generation,
                    cancellationToken).ConfigureAwait(false);
            }

            var resolution = resolvedByRuntime
                ? "runtime-disambiguated"
                : resolvedByBoxSet
                    ? "TV box-set match"
                    : "direct match";
            var overviewNote = string.IsNullOrWhiteSpace(match.Overview) ? string.Empty : ", overview available";
            // The log is kept without limit, so it must not hold what TMDB returned.
            await LogAsync(log, $"Artwork: TMDB match accepted ({resolution}{overviewNote}) for '{query.Title}'.").ConfigureAwait(false);
            return new TmdbMediaResult(
                image,
                match.Id,
                match.MediaType,
                match.Title,
                match.Year,
                TruncateOverview(match.Overview));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TmdbAccessException ex) when (!ex.HasEnded)
        {
            // Also the answer to a mistyped or replaced token, so nothing is deleted.
            _refusal = $"TMDB did not accept the token in {TokenEnvironmentVariable}{(ex.Code is { } code ? $" (code {code})" : string.Empty)}. Online posters are paused. Turn them off and on to try again.";
            await LogAsync(log, $"Artwork: TMDB refused access (HTTP {(int)ex.Status}, code {ex.Code?.ToString(CultureInfo.InvariantCulture) ?? "none"}); online artwork is paused. Cached data is kept.").ConfigureAwait(false);
            return cachedResult;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or
                                   InvalidDataException or UnauthorizedAccessException or
                                   NotSupportedException or ArgumentException)
        {
            // Online artwork is optional. Failure must not affect playback.
            await LogAsync(log, $"Artwork: TMDB lookup for '{query.Title}' failed gracefully ({ex.GetType().Name}); continuing without online artwork.").ConfigureAwait(false);
            return cachedResult;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && cachedResult is not null)
        {
            // An HTTP timeout during optional backfill must not discard valid art.
            return cachedResult;
        }
    }

    // Kept as a plain delegate so the isolated TMDB test project, which compiles this
    // file without a ParallaxStudio.Core reference, stays dependency-free.
    private static Task LogAsync(Func<string, Task>? log, string message) =>
        log?.Invoke(message) ?? Task.CompletedTask;

    public static TmdbArtworkCandidate? SelectBestCandidate(
        TmdbArtworkQuery query,
        IReadOnlyList<TmdbArtworkCandidate> candidates)
    {
        var exact = EligibleExactCandidates(query, candidates);

        if (exact.Length == 0) return null;
        if (exact.Length == 1) return exact[0];

        // A localized TMDB title can collide with another movie's real title.
        // Prefer a unique exact match against original_title before declaring
        // the result ambiguous. Example:
        //
        //   They Live (1988) -> original_title = "They Live"
        //   Oni žive  (2018) -> localized title = "They Live"
        //
        // If more than one candidate still matches the original title, remain
        // conservative and return null rather than selecting the wrong poster.
        var originalTitleMatches = exact
            .Where(candidate =>
                !string.IsNullOrWhiteSpace(candidate.OriginalTitle) &&
                string.Equals(
                    TmdbArtworkQuery.Normalize(candidate.OriginalTitle),
                    query.NormalizedTitle,
                    StringComparison.Ordinal))
            .ToArray();

        return originalTitleMatches.Length == 1
            ? originalTitleMatches[0]
            : null;
    }

    private static TmdbArtworkCandidate[] EligibleExactCandidates(
        TmdbArtworkQuery query,
        IReadOnlyList<TmdbArtworkCandidate> candidates)
    {
        var exact = candidates
            .Where(candidate =>
                !string.IsNullOrWhiteSpace(candidate.PosterPath) &&
                CandidateTitles(candidate).Any(title =>
                    string.Equals(TmdbArtworkQuery.Normalize(title), query.NormalizedTitle, StringComparison.Ordinal)));

        if (query.Year is int requestedYear)
            exact = exact.Where(candidate => candidate.Year == requestedYear);

        return exact.ToArray();
    }

    private async Task<TmdbArtworkCandidate?> ResolveMovieByRuntimeAsync(
        IReadOnlyList<TmdbArtworkCandidate> candidates,
        TimeSpan? playbackDuration,
        CancellationToken cancellationToken)
    {
        if (playbackDuration is not { } duration || duration <= TimeSpan.Zero)
            return null;

        // Keep detail lookup bounded. Extremely broad title collisions remain
        // unresolved rather than producing a large set of HTTP requests.
        if (candidates.Count is 0 or > 8)
            return null;

        var matches = new List<TmdbArtworkCandidate>();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var runtimeMinutes = await GetMovieRuntimeMinutesAsync(
                candidate.Id,
                cancellationToken).ConfigureAwait(false);

            if (runtimeMinutes is not int minutes || minutes <= 0)
                continue;

            if (Math.Abs(minutes - duration.TotalMinutes) <= RuntimeToleranceMinutes)
                matches.Add(candidate);
        }

        return matches.Count == 1
            ? matches[0]
            : null;
    }

    private async Task<int?> GetMovieRuntimeMinutesAsync(
        int movieId,
        CancellationToken cancellationToken)
    {
        var url =
            $"https://api.themoviedb.org/3/movie/{movieId}?language=en-US";

        using var response = await SendApiAsync(
            url,
            cancellationToken).ConfigureAwait(false);

        if (response is null || !response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        using var document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return TryGetInt(document.RootElement, "runtime");
    }

    private async Task<TmdbArtworkCandidate?> ResolveDvdTvBoxSetAsync(
        string? source,
        string? playbackTitle,
        CancellationToken cancellationToken)
    {
        var hint = TmdbArtworkQuery.CreateDvdTvBoxSetHint(
            source,
            playbackTitle);

        if (hint is null)
            return null;

        // Do not pass the packaging year as first_air_date_year.
        // For box sets such as "COMPLETE SERIES 2018", it describes
        // season/content context rather than the show's premiere year.
        var hintQuery = new TmdbArtworkQuery(
            hint.SearchTitle,
            null,
            $"dvd-tv-hint|{TmdbArtworkQuery.Normalize(hint.SearchTitle)}|{hint.SeasonYear}");

        var candidates = await SearchAsync(
            "tv",
            hintQuery,
            cancellationToken).ConfigureAwait(false);

        var normalizedHint = NormalizeTvBoxTitle(
            hint.SearchTitle);

        if (string.IsNullOrWhiteSpace(normalizedHint))
            return null;

        // Alias normalization is deliberately narrow. "Dr." -> "Doctor"
        // is token-level language normalization, not a Doctor Who special case.
        var exactTitleCandidates = candidates
            .Where(candidate =>
                !string.IsNullOrWhiteSpace(candidate.PosterPath) &&
                CandidateTitles(candidate).Any(title =>
                    string.Equals(
                        NormalizeTvBoxTitle(title),
                        normalizedHint,
                        StringComparison.Ordinal)))
            .Take(9)
            .ToArray();

        if (exactTitleCandidates.Length is 0 or > 8)
            return null;

        var seasonMatches = new List<TmdbArtworkCandidate>();

        foreach (var candidate in exactTitleCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await TvCandidateHasSeasonYearAsync(
                    candidate.Id,
                    hint.SeasonYear,
                    cancellationToken).ConfigureAwait(false))
            {
                seasonMatches.Add(candidate);
            }
        }

        return seasonMatches.Count == 1
            ? seasonMatches[0]
            : null;
    }

    private static string NormalizeTvBoxTitle(string? value)
    {
        var normalized = TmdbArtworkQuery.Normalize(value);
        if (string.IsNullOrWhiteSpace(normalized))
            return string.Empty;

        var tokens = normalized.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries);

        for (var index = 0; index < tokens.Length; index++)
        {
            if (string.Equals(
                    tokens[index],
                    "dr",
                    StringComparison.Ordinal))
            {
                tokens[index] = "doctor";
            }
        }

        return string.Join(' ', tokens);
    }

    private async Task<bool> TvCandidateHasSeasonYearAsync(
        int tvId,
        int seasonYear,
        CancellationToken cancellationToken)
    {
        var url =
            $"https://api.themoviedb.org/3/tv/{tvId}?language=en-US";

        using var response = await SendApiAsync(
            url,
            cancellationToken).ConfigureAwait(false);

        if (response is null || !response.IsSuccessStatusCode)
            return false;

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        using var document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty(
                "seasons",
                out var seasons) ||
            seasons.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var season in seasons.EnumerateArray())
        {
            var airDate = TryGetString(
                season,
                "air_date");

            if (ParseYear(airDate) == seasonYear)
                return true;
        }

        return false;
    }

    private async Task<IReadOnlyList<TmdbArtworkCandidate>> SearchAsync(
        string mediaType,
        TmdbArtworkQuery query,
        CancellationToken cancellationToken)
    {
        var encodedTitle = Uri.EscapeDataString(query.Title);
        var yearParameter = query.Year is int year
            ? mediaType == "movie" ? $"&year={year}" : $"&first_air_date_year={year}"
            : string.Empty;
        var url = $"https://api.themoviedb.org/3/search/{mediaType}?query={encodedTitle}&include_adult=false&language=en-US{yearParameter}";

        using var response = await SendApiAsync(url, cancellationToken).ConfigureAwait(false);
        if (response is null || !response.IsSuccessStatusCode) return [];

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return [];

        var candidates = new List<TmdbArtworkCandidate>();
        foreach (var item in results.EnumerateArray().Take(20))
        {
            var id = TryGetInt(item, "id");
            if (id is null) continue;

            var title = mediaType == "movie"
                ? TryGetString(item, "title")
                : TryGetString(item, "name");
            if (string.IsNullOrWhiteSpace(title)) continue;

            var original = mediaType == "movie"
                ? TryGetString(item, "original_title")
                : TryGetString(item, "original_name");
            var date = mediaType == "movie"
                ? TryGetString(item, "release_date")
                : TryGetString(item, "first_air_date");

            candidates.Add(new TmdbArtworkCandidate(
                id.Value,
                mediaType,
                title,
                original,
                ParseYear(date),
                TryGetString(item, "poster_path"),
                TryGetString(item, "overview")));
        }

        return candidates;
    }

    private async Task<TmdbImageConfiguration?> GetImageConfigurationAsync(CancellationToken cancellationToken)
    {
        if (_imageConfiguration is not null) return _imageConfiguration;

        using var response = await SendApiAsync("https://api.themoviedb.org/3/configuration", cancellationToken)
            .ConfigureAwait(false);
        if (response is null || !response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("images", out var images)) return null;
        var baseUrl = TryGetString(images, "secure_base_url");
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;

        var sizes = new List<string>();
        if (images.TryGetProperty("poster_sizes", out var posterSizes) && posterSizes.ValueKind == JsonValueKind.Array)
        {
            foreach (var size in posterSizes.EnumerateArray())
                if (size.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(size.GetString()))
                    sizes.Add(size.GetString()!);
        }

        var preferred = sizes.Contains("w500", StringComparer.OrdinalIgnoreCase)
            ? "w500"
            : sizes
                .Select(size => new { Size = size, Width = ParseWidth(size) })
                .Where(item => item.Width is > 0 and <= 500)
                .OrderByDescending(item => item.Width)
                .Select(item => item.Size)
                .FirstOrDefault()
              ?? sizes.FirstOrDefault(size => size.StartsWith("w", StringComparison.OrdinalIgnoreCase))
              ?? "original";

        _imageConfiguration = new TmdbImageConfiguration(baseUrl, preferred);
        return _imageConfiguration;
    }

    private async Task<HttpResponseMessage?> SendApiAsync(string url, CancellationToken cancellationToken)
    {
        if (!IsConfigured) return null;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) return response;

        using (response)
        {
            var fromTmdb = response.RequestMessage?.RequestUri is not { } answered ||
                (answered.Scheme == Uri.UriSchemeHttps && answered.Host == "api.themoviedb.org");
            var code = fromTmdb ? await ReadStatusCodeAsync(response, cancellationToken).ConfigureAwait(false) : null;
            throw new TmdbAccessException(response.StatusCode, code);
        }
    }

    // TMDB explains a refusal in a small JSON object. Anything else, such as a proxy's page, has no code.
    private static async Task<int?> ReadStatusCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[4096];
            var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            return document.RootElement.ValueKind == JsonValueKind.Object ? TryGetInt(document.RootElement, "status_code") : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException)
        {
            return null;
        }
    }

    private async Task<byte[]?> DownloadPosterAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        if (response.Content.Headers.ContentLength is long declaredLength &&
            (declaredLength <= 0 || declaredLength > MaximumPosterBytes))
            return null;

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > MaximumPosterBytes) return null;
            output.Write(buffer, 0, read);
        }

        return total > 0 ? output.ToArray() : null;
    }

    private static async Task<CachedPoster?> LoadCachedAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > MaximumPosterBytes)
            {
                TryDelete(path);
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var image = await DecodeBytesAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (image is null) TryDelete(path);
            // Associate metadata with the exact byte snapshot decoded, not a later
            // read of a path that another cache writer could already have replaced.
            return image is null ? null : new CachedPoster(image, Convert.ToHexString(SHA256.HashData(bytes)), bytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static Task<ImageSource?> DecodeBytesAsync(byte[] bytes, CancellationToken cancellationToken) =>
        Task.Run<ImageSource?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0) return null;

                var frame = decoder.Frames[0];
                var width = frame.PixelWidth;
                var height = frame.PixelHeight;
                if (width <= 0 || height <= 0 ||
                    width > MaximumSourceDimension || height > MaximumSourceDimension ||
                    (long)width * height > 100_000_000)
                    return null;

                stream.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                if (width >= height) image.DecodePixelWidth = Math.Min(width, MaximumDecodeDimension);
                else image.DecodePixelHeight = Math.Min(height, MaximumDecodeDimension);
                image.EndInit();
                image.Freeze();
                cancellationToken.ThrowIfCancellationRequested();
                return image;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
            {
                return null;
            }
        }, cancellationToken);

    private Task SaveCacheAsync(string path, byte[] bytes, DateTime retrievedUtc, int generation, CancellationToken cancellationToken) =>
        WriteCacheFileAsync(path, bytes, retrievedUtc, generation, cancellationToken);

    // The generation is checked under the gate a deletion also takes: a write either finishes before
    // the deletion lists the folder, or does not happen.
    private async Task WriteCacheFileAsync(string path, byte[] bytes, DateTime retrievedUtc, int generation, CancellationToken cancellationToken)
    {
        await _cacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (generation != Volatile.Read(ref _generation)) return;
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(directory)) return;
            Directory.CreateDirectory(directory);

            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
                File.SetLastWriteTimeUtc(temporary, retrievedUtc);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                TryDelete(temporary);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Cache failure is non-fatal; the resolved poster and overview can still be shown.
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private string PendingDeletionPath => Path.Combine(_cacheRoot!, PendingDeletionName);

    /// <summary>
    /// Deletes cached data older than <see cref="CacheLifetime"/>, and finishes a deletion that was
    /// interrupted. It runs whatever the settings say, because turning the cache off keeps its files.
    /// </summary>
    /// <returns>The number of files deleted.</returns>
    public async Task<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        if (_cacheRoot is null) return 0;
        await _cacheGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _lastSweepTicks, UtcNow().Ticks);
            if (File.Exists(PendingDeletionPath)) return DeleteOwnedFiles().Deleted;
            var deleted = 0;
            foreach (var path in (OwnedFiles() ?? []).Where(HasExpired).ToArray())
                if (TryDelete(path)) deleted++;
            return deleted;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    /// <summary>
    /// Deletes everything obtained from TMDB and stops requests that are still running. The files of
    /// this cache are the only ones touched. If some cannot be deleted, a marker keeps the cache unused
    /// until a later sweep has finished the job.
    /// </summary>
    public async Task<TmdbDeletion> DeleteDataAsync()
    {
        Interlocked.Increment(ref _generation);
        var requests = Interlocked.Exchange(ref _requests, new CancellationTokenSource());
        await requests.CancelAsync().ConfigureAwait(false);
        _imageConfiguration = null;
        if (_cacheRoot is null) return default;

        await _cacheGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Only here: a first write that is just creating the folder holds the gate.
            return Directory.Exists(_cacheRoot) ? DeleteOwnedFiles() : default;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    // Runs under _cacheGate. The marker is written first, so that an interruption is not forgotten.
    private TmdbDeletion DeleteOwnedFiles()
    {
        try { File.WriteAllBytes(PendingDeletionPath, []); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        // A folder that cannot be read is not an empty one.
        if (OwnedFiles() is not { } files) return new TmdbDeletion(0, 1);
        var (deleted, failed) = (0, 0);
        foreach (var path in files)
        {
            if (TryDelete(path)) deleted++;
            else failed++;
        }

        if (failed == 0) TryDelete(PendingDeletionPath);
        return new TmdbDeletion(deleted, failed);
    }

    /// <returns>Null when the folder cannot be read.</returns>
    private string[]? OwnedFiles()
    {
        try
        {
            return Directory.Exists(_cacheRoot)
                ? [.. Directory.GetFiles(_cacheRoot).Where(path => OwnedFile.IsMatch(Path.GetFileName(path)))]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A date in the future says nothing about the age, so the file counts as expired.
    private bool HasExpired(string path)
    {
        var retrieved = RetrievedUtc(path);
        if (retrieved == DateTime.MaxValue) return false; // No such file.
        var now = UtcNow();
        return now - retrieved >= CacheLifetime || retrieved - now > SweepInterval;
    }

    /// <summary>
    /// When TMDB supplied an entry: the earliest date known for the picture or its metadata. Reading a
    /// file does not change it, and the date inside the metadata survives a copy of the profile.
    /// </summary>
    private static DateTime RetrievedUtc(string path)
    {
        var name = path.EndsWith(".tmp", StringComparison.Ordinal) ? path : Path.ChangeExtension(path, ".image");
        var metadata = GetMetadataPath(name);
        var earliest = DateTime.MaxValue;
        foreach (var file in new[] { path, name, metadata })
        {
            try
            {
                if (File.Exists(file) && File.GetLastWriteTimeUtc(file) is var written && written < earliest) earliest = written;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        try
        {
            if (File.Exists(metadata) && new FileInfo(metadata).Length <= MaximumMetadataBytes &&
                JsonSerializer.Deserialize<TmdbCachedMetadata>(File.ReadAllText(metadata))?.RetrievedUtc is { } recorded &&
                recorded.ToUniversalTime() is var utc && utc < earliest) earliest = utc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return earliest;
    }

    private static IEnumerable<string> CandidateTitles(TmdbArtworkCandidate candidate)
    {
        yield return candidate.Title;
        if (!string.IsNullOrWhiteSpace(candidate.OriginalTitle) &&
            !string.Equals(candidate.OriginalTitle, candidate.Title, StringComparison.OrdinalIgnoreCase))
            yield return candidate.OriginalTitle;
    }

    private static int? ParseYear(string? date)
    {
        if (string.IsNullOrWhiteSpace(date) || date.Length < 4) return null;
        return int.TryParse(date.AsSpan(0, 4), out var year) ? year : null;
    }

    private static int ParseWidth(string size) =>
        size.Length > 1 && (size[0] == 'w' || size[0] == 'W') &&
        int.TryParse(size.AsSpan(1), out var width)
            ? width
            : 0;

    private static string? TryGetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? TryGetInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static string GetMetadataPath(string posterCachePath) =>
        Path.ChangeExtension(posterCachePath, ".json");

    private static TmdbMediaResult FromCache(
        CachedPoster poster,
        TmdbArtworkQuery query,
        TmdbCachedMetadata? metadata) =>
        new(
            poster.Image,
            metadata?.TmdbId,
            metadata?.MediaType ?? string.Empty,
            metadata?.Title ?? query.Title,
            metadata?.Year ?? query.Year,
            metadata?.Overview);

    private static string? TruncateOverview(string? overview)
    {
        if (string.IsNullOrWhiteSpace(overview)) return null;
        var trimmed = overview.Trim();
        return trimmed.Length <= MaximumOverviewLength
            ? trimmed
            : trimmed[..MaximumOverviewLength];
    }

    private static async Task<TmdbCachedMetadata?> LoadCachedMetadataAsync(
        string path,
        string posterSha256,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > MaximumMetadataBytes)
            {
                TryDelete(path);
                return null;
            }

            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var metadata = JsonSerializer.Deserialize<TmdbCachedMetadata>(json);
            if (metadata is null || metadata.TmdbId <= 0 || string.IsNullOrWhiteSpace(metadata.Title) ||
                metadata.MediaType is not ("movie" or "tv") ||
                !string.Equals(metadata.PosterSha256, posterSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(path);
                return null;
            }

            return metadata with { Overview = TruncateOverview(metadata.Overview) };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   NotSupportedException or JsonException)
        {
            // Corrupt metadata never invalidates a valid cached poster.
            return null;
        }
    }

    private Task SaveMetadataCacheAsync(
        string path,
        TmdbCachedMetadata metadata,
        int generation,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(metadata);
        // Bound the serialized bytes, not just the overview: titles and JSON
        // escaping can also enlarge an otherwise small metadata record.
        return json.Length > MaximumMetadataBytes
            ? Task.CompletedTask
            : WriteCacheFileAsync(path, json, metadata.RetrievedUtc ?? UtcNow(), generation, cancellationToken);
    }

    /// <returns>True when the file is gone.</returns>
    private static bool TryDelete(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static HttpClient CreateSharedClient() => new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private sealed record TmdbImageConfiguration(string BaseUrl, string PosterSize)
    {
        public string BuildPosterUrl(string posterPath) =>
            $"{BaseUrl.TrimEnd('/')}/{PosterSize}/{posterPath.TrimStart('/')}";
    }

    private sealed record CachedPoster(ImageSource Image, string Sha256, byte[] Bytes);

    private sealed record TmdbCachedMetadata(
        int TmdbId,
        string MediaType,
        string Title,
        int? Year,
        string? Overview,
        string? PosterSha256,
        // Absent in files written up to 1.0-dev.5.13; their file date counts instead.
        DateTime? RetrievedUtc = null);

    /// <summary>TMDB answered 401 or 403 to a request that carried the token.</summary>
    private sealed class TmdbAccessException(HttpStatusCode status, int? code) : Exception($"TMDB refused access (HTTP {(int)status}).")
    {
        public HttpStatusCode Status { get; } = status;
        public int? Code { get; } = code;

        // Only the two codes that TMDB documents as the end of the caller's own account: 10 "Suspended API
        // key: Access to your account has been suspended" and 31 "Account disabled: Your account is no
        // longer active". 7 "Invalid API key" also means a typing error, and 45 "This user has been
        // suspended" does not say whose account is meant.
        public bool HasEnded => Status == HttpStatusCode.Unauthorized && Code is 10 or 31;
    }
}
