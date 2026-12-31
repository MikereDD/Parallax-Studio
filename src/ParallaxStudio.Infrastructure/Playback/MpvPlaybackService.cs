using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ParallaxStudio.Core;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Events;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;
using ParallaxStudio.Infrastructure.Discs;

namespace ParallaxStudio.Infrastructure.Playback;

public sealed class MpvPlaybackService(IAppLogger logger) : IPlaybackService
{
    private string? _activeBluRayDevice;
    private int _activeBluRayTitleIndex = -1;
    private string? _loadedBluRayCacheKey;
    private readonly Dictionary<string, IReadOnlyList<BluRayTitle>> _bluRayTitleCache = new(StringComparer.OrdinalIgnoreCase);
    // libbluray edition list per disc (session-scoped), probed headlessly the first time
    // an indexed Blu-ray title is requested; the basis for evidence-based title mapping.
    private readonly Dictionary<string, IReadOnlyList<BluRayEditionInfo>> _bluRayEditionCache = new(StringComparer.OrdinalIgnoreCase);
    // Post-load verification state for indexed Blu-ray playback (refusal-over-guess).
    private BluRayTitle? _requestedBluRayTitle;
    private int _activeBluRayEditionSelector = -1;
    private bool _bluRayVerificationPending;
    private string? _bluRayVerificationSource;
    private string? _activeDvdDevice;
    private int _activeDvdTitleIndex = -1;
    private string? _loadedDvdCacheKey;
    private readonly Dictionary<string, IReadOnlyList<BluRayTitle>> _dvdTitleCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dvdFullMapCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<int, int>> _dvdPlaybackTitleByMetadataIndex = new(StringComparer.OrdinalIgnoreCase);
    // Per-disc outcome of the last full title map (unique, ambiguous, unmatched per title),
    // kept so a refused title can say why. Guarded by _dvdMappingSync.
    private readonly Dictionary<string, DvdTitleMapResult> _dvdTitleMapResults = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _dvdMappingSync = new();
    // Optical identities logged once per session; insufficient identities are made unique
    // per establishment so stale caches can never be reused across an indistinguishable
    // media transition.
    private readonly HashSet<string> _establishedOpticalIdentities = new(StringComparer.OrdinalIgnoreCase);
    private int _insufficientIdentitySequence;
    private DvdPlaybackHostClient? _dvdHost;
    private bool _usingDvdHost;
    // Ownership of DVD host routing. Every claim of (or release from) the DVD host path
    // advances the generation under _dvdHostSync; the poll loop may fault playback only
    // for the generation and host session it observed, so a superseded host's failure
    // can never disown a newly started one.
    private readonly object _dvdHostSync = new();
    private long _dvdHostGeneration;
    // Host session ids are monotonic per client. A generation claimed for a new start only
    // accepts sessions created after the claim, so the session being replaced cannot
    // publish state into, or fault, the new generation while the replacement is pending.
    private long _minimumDvdSessionId;
    private Func<IAppLogger, DvdPlaybackHostClient> _dvdHostFactory = static log => new DvdPlaybackHostClient(log);
    private bool _dvdHostReconciliationPending;
    private int _requestedDvdMetadataIndex = -1;
    private int _activeDvdPlaybackTitleNumber = -1;
    private string _activeDvdDisplayName = "DVD";
    private nint _videoWindowHandle;

    private readonly LibMpvLibrary _library = new();
    private readonly Func<LoadedProviderModule> _loadedProvider = LoadedProviderProbe.Inspect;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _discDiscoveryGate = new(1, 1);
    private readonly CancellationTokenSource _pollCancellation = new();
    private nint _context;
    // Set by ConfigureEngineAsync and read under _gate, except by the DVD paths, which only pass them on.
    private string? _enginePath;
    private bool _hardwareDecoding = true;
    private string? _engineError;
    private int _decodingReport; // polls left until the decoder of the current file is logged
    private Task? _pollTask;
    private bool _disposed;
    private bool _paused;
    private string? _discDecryptionProvider;
    // Attributes libmpv events to playback requests, and collects runtime evidence for the
    // current Blu-ray load. Both are used only while holding _gate.
    private readonly PlaybackRequestTracker _requests = new();
    private long _outcomeId;
    private long _endedRequests; // changes whenever a request ends; read by the poll loop while logging
    private readonly BluRayRuntimeObserver _bluRayObserver = new();
    private BluRayRuntimeObservation _loggedBluRayRuntime = BluRayRuntimeObservation.None;

    // ----- Network streams. All of this is used only while holding _gate. -----
    private sealed class NetworkLoad(long entry)
    {
        public long Started { get; } = Stopwatch.GetTimestamp();
        public NetworkTimeline Timeline { get; } = new();
        public string? Refusal { get; init; }
        public NetworkStreamState State { get; set; } = new(entry);
    }

    private NetworkPolicyGuard? _networkGuard;
    private readonly NetworkMessageRedactor _networkRedactor = new();
    // The current stream belongs to one request (or one playlist entry) and is dropped with it, so
    // its loading deadline can never act on a newer request.
    private NetworkLoad? _network;
    // libmpv keeps "pause" across files. A stream that ended or was paused must not start the next source paused.
    private bool _clearPause;

    /// <summary>The time a stream may take until it is loaded. Only tests shorten it.</summary>
    internal TimeSpan NetworkLoadLimit { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>Test seam: extra engine options, for example null outputs or a fixture's certificate authority.</summary>
    internal IReadOnlyDictionary<string, string> EngineOptionsForTesting { get; init; } = new Dictionary<string, string>();

    /// <summary>Test seam: supplies the DVD host client (for example one pointing at a stub host).</summary>
    internal MpvPlaybackService(IAppLogger logger, Func<IAppLogger, DvdPlaybackHostClient> dvdHostFactory)
        : this(logger)
    {
        _dvdHostFactory = dvdHostFactory ?? throw new ArgumentNullException(nameof(dvdHostFactory));
    }

    /// <summary>Test seam: runs the real service, poll loop and event translation against
    /// synthetic libmpv exports and a synthetic loaded-provider result.</summary>
    internal MpvPlaybackService(IAppLogger logger, LibMpvLibrary library, Func<LoadedProviderModule> loadedProvider)
        : this(logger)
    {
        _library = library;
        _loadedProvider = loadedProvider;
    }

    public event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;

    public PlaybackSnapshot Snapshot { get; private set; } = PlaybackSnapshot.Disconnected();
    public bool IsInitialized => _context != nint.Zero;
    public string BackendDescription { get; private set; } = "libmpv not checked";
    /// <summary>Cause of the current request's failure, or null when none is proven. Errors that
    /// belong to an earlier request, or cannot be attributed, are only logged.</summary>
    public string? LastPlaybackError { get; private set; }

    public async Task ConfigureEngineAsync(string? libraryPath, bool hardwareDecoding, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _enginePath = libraryPath;
            var changed = _hardwareDecoding != hardwareDecoding;
            _hardwareDecoding = hardwareDecoding;
            if (!changed || !IsInitialized) return;
            _library.SetProperty(_context, "hwdec", HardwareDecodingMode(hardwareDecoding));
            _decodingReport = DecodingReportDelay;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<string?> CheckEngineAsync(string libraryPath, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            using var file = MpvEngineFile.OpenVerified(libraryPath, out _, out var message);
            return message;
        }, cancellationToken);

    /// <summary>"auto-safe" uses the hardware methods mpv trusts and falls back to software by itself.</summary>
    internal static string HardwareDecodingMode(bool enabled) => enabled ? "auto-safe" : "no";

    // About one second: before the first frames mpv does not know the decoder yet.
    private const int DecodingReportDelay = 4;

    // Runs under _gate.
    private bool TryLoadEngine(out string? error)
    {
        var loaded = _library.TryLoad(_enginePath, out error);
        _engineError = error;
        return loaded;
    }

    public async Task<PlaybackBackendStatus> ProbeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Reading and checking the file takes a moment, so the caller's thread stays free.
            var (loaded, error) = await Task.Run(() => (TryLoadEngine(out var reason), reason), CancellationToken.None).ConfigureAwait(false);
            if (!loaded)
            {
                BackendDescription = "libmpv unavailable";
                return new PlaybackBackendStatus(false, BackendDescription, Error: error, IsEngineSelected: _library.Problem != MpvEngineProblem.NotSelected);
            }

            BackendDescription = _library.GetClientApiVersion();
            return new PlaybackBackendStatus(true, BackendDescription, _library.LoadedPath);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task InitializeAsync(nint windowHandle, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (windowHandle == nint.Zero) throw new ArgumentException("A valid video window handle is required.", nameof(windowHandle));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _videoWindowHandle = windowHandle;
            _dvdHost ??= _dvdHostFactory(logger);
            if (IsInitialized) return;
            ConfigureDiscDecryptionProvider();
            if (!TryLoadEngine(out var loadError))
            {
                throw new FileNotFoundException(loadError, "libmpv-2.dll");
            }

            _context = _library.Create();
            try
            {
                _library.SetOption(_context, "wid", windowHandle.ToInt64().ToString(CultureInfo.InvariantCulture));
                _library.SetOption(_context, "terminal", "no");
                _library.SetOption(_context, "osc", "no");
                _library.SetOption(_context, "idle", "yes");
                _library.SetOption(_context, "keep-open", "yes");
                _library.SetOption(_context, "force-window", "no");
                _library.SetOption(_context, "input-default-bindings", "no");
                _library.SetOption(_context, "input-vo-keyboard", "no");
                // By default libmpv runs an external downloader when an address fails to load.
                _library.SetOption(_context, "ytdl", "no");
                _library.SetOption(_context, "hwdec", HardwareDecodingMode(_hardwareDecoding));
                foreach (var option in EngineOptionsForTesting) _library.SetOption(_context, option.Key, option.Value);
                _library.Initialize(_context);
                _networkGuard = new NetworkPolicyGuard(_library, _context, _networkRedactor);
                _library.RequestLogMessages(_context, "info");
                _library.SetProperty(_context, "volume", Snapshot.Volume.ToString("0.##", CultureInfo.InvariantCulture));

                BackendDescription = _library.GetClientApiVersion();
                SetSnapshot(Snapshot with { State = PlaybackState.Idle });
                _pollTask = PollPlaybackAsync(_pollCancellation.Token);
                await logger.InfoAsync($"Initialized {BackendDescription} from {_library.LoadedPath}.", cancellationToken)
                    .ConfigureAwait(false);
                await logger.InfoAsync($"Disc decryption provider: {_discDecryptionProvider ?? "plain libaacs/libbdplus fallback"}.", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                DestroyEngine();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task OpenFileAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A media path is required.", nameof(path));
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Media file not found.", fullPath);

        await StopDvdHostIfActiveAsync(cancellationToken).ConfigureAwait(false);
        await WithInitializedContextAsync(context =>
        {
            EndPlaybackRequest();
            SetSnapshot(Snapshot with
            {
                State = PlaybackState.Loading,
                Source = fullPath,
                Title = Path.GetFileNameWithoutExtension(fullPath),
                Position = TimeSpan.Zero,
                Duration = TimeSpan.Zero,
                BluRayRuntime = _bluRayObserver.Reset()
            });

            _requests.BeginFileRequest(LoadSource(context, fullPath));
            _paused = false;
        }, cancellationToken).ConfigureAwait(false);

        await logger.InfoAsync($"Opened media: {fullPath}", cancellationToken).ConfigureAwait(false);
    }

    public async Task OpenNetworkAsync(Uri address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        // Checked again here, before current playback is touched. The policy guard repeats it for the engine.
        if (!NetworkMediaUrl.TryCreate(address.OriginalString, out var valid, out var problem))
            throw new ArgumentException(problem, nameof(address));
        var target = NetworkMediaUrl.ToEngineAddress(valid!);
        var label = NetworkMediaUrl.SourceLabel(target);

        await StopDvdHostIfActiveAsync(cancellationToken).ConfigureAwait(false);
        await WithInitializedContextAsync(context =>
        {
            EndPlaybackRequest();
            _networkRedactor.Remember(target);
            _network = new NetworkLoad(0);
            _clearPause = true;
            SetSnapshot(Snapshot with
            {
                State = PlaybackState.Loading,
                Source = label,
                Title = NetworkMediaUrl.Host(target),
                Position = TimeSpan.Zero,
                Duration = TimeSpan.Zero,
                BluRayRuntime = _bluRayObserver.Reset()
            });

            var entry = LoadSource(context, target);
            // A stream is one entry. It must not become a playlist.
            _requests.BeginRequest(entry);
            _network = new NetworkLoad(entry ?? 0);
            _paused = false;
        }, cancellationToken).ConfigureAwait(false);

        await logger.InfoAsync($"Opened {label}", cancellationToken).ConfigureAwait(false);
    }

    // The pause is cleared after the load command: keep-open pauses a finished file again, so
    // clearing it before the load is unreliable.
    private long? LoadSource(nint context, string source)
    {
        var entry = _library.LoadFile(context, source);
        ClearNetworkPause(context);
        return entry;
    }

    private void ClearNetworkPause(nint context)
    {
        if (!_clearPause) return;
        _clearPause = false;
        _library.SetProperty(context, "pause", "no");
    }

    public async Task OpenBluRayAsync(DiscSource disc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (disc.Kind != DiscKind.BluRay)
            throw new InvalidOperationException("The selected optical source is not a Blu-ray disc.");
        if (!disc.IsReady)
            throw new InvalidOperationException("The Blu-ray drive is not ready.");

        await StopDvdHostIfActiveAsync(cancellationToken).ConfigureAwait(false);
        await _discDiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RefreshDiscDecryptionProvider();
            var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
            _activeBluRayDevice = device;
            _loadedBluRayCacheKey = EstablishDiscIdentity(disc);
            _activeBluRayTitleIndex = _bluRayTitleCache.TryGetValue(_loadedBluRayCacheKey, out var cachedBluRayTitles) && cachedBluRayTitles.Count > 0
                ? cachedBluRayTitles.OrderByDescending(title => title.Duration).First().Index
                : -1;
            await logger.InfoAsync($"Blu-ray request: source=bd://longest, device={device}, label={disc.DisplayName}.", cancellationToken).ConfigureAwait(false);
            await LogNativeDiscLibrariesAsync(cancellationToken).ConfigureAwait(false);
            await WithInitializedContextAsync(context =>
            {
                EndPlaybackRequest();
                SetSnapshot(Snapshot with
                {
                    State = PlaybackState.Loading,
                    Source = $"Blu-ray disc • {device}",
                    Title = CleanDiscTitle(disc.DisplayName, device),
                    Position = TimeSpan.Zero,
                    Duration = TimeSpan.Zero,
                    BluRayRuntime = _bluRayObserver.BeginLoad(_loadedBluRayCacheKey)
                });

                _library.SetProperty(context, "bluray-device", device);
                _requests.BeginRequest(LoadSource(context, "bd://longest"));
                _paused = false;
            }, cancellationToken).ConfigureAwait(false);

            await logger.InfoAsync($"Submitted Blu-ray main-feature request for {device}.", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _discDiscoveryGate.Release();
        }
    }

    public async Task OpenBluRayTitleAsync(DiscSource disc, int titleIndex, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (disc.Kind != DiscKind.BluRay)
            throw new InvalidOperationException("The selected optical source is not a Blu-ray disc.");
        if (!disc.IsReady)
            throw new InvalidOperationException("The Blu-ray drive is not ready.");
        if (titleIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(titleIndex));

        await StopDvdHostIfActiveAsync(cancellationToken).ConfigureAwait(false);
        await _discDiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
            var cacheKey = EstablishDiscIdentity(disc);

            if (!_bluRayTitleCache.TryGetValue(cacheKey, out var titles))
            {
                titles = await DiscoverTitlesWithMakeMkvAsync(disc, cancellationToken).ConfigureAwait(false);
                if (titles.Count > 0)
                    _bluRayTitleCache[cacheKey] = titles;
            }

            var requested = titles.FirstOrDefault(title => title.Index == titleIndex)
                ?? throw new InvalidOperationException($"Blu-ray title {titleIndex + 1} is not present in the current disc metadata.");

            var editions = await EnsureBluRayEditionMapAsync(disc, cacheKey, cancellationToken).ConfigureAwait(false);
            var resolution = BluRayEditionResolver.Resolve(requested, editions);
            if (!resolution.IsResolved)
            {
                await logger.InfoAsync(
                    $"Blu-ray title {titleIndex + 1} refused for {device}: {resolution.Detail}.",
                    cancellationToken).ConfigureAwait(false);
                throw new OpticalTitleUnavailableException(
                    $"Parallax could not confidently match Blu-ray title {titleIndex + 1} " +
                    $"({DescribeBluRayTitle(requested)}) to a libbluray edition: {resolution.Detail}. " +
                    "The title was not started rather than risking playback of the wrong program.");
            }

            _activeBluRayDevice = device;
            _loadedBluRayCacheKey = cacheKey;
            _activeBluRayTitleIndex = titleIndex;
            _requestedBluRayTitle = requested;
            _activeBluRayEditionSelector = resolution.Selector;
            _bluRayVerificationPending = true;
            _bluRayVerificationSource = $"Blu-ray disc • {device} • title {titleIndex + 1}";

            await logger.InfoAsync(
                $"Blu-ray title resolved: MakeMKV title {requested.DisplayNumber} ({DescribeBluRayTitle(requested)}) -> " +
                $"libbluray edition {resolution.Selector} (title {resolution.Selector + 1}) by {resolution.Detail}; playing bd://{resolution.Selector}.",
                cancellationToken).ConfigureAwait(false);

            await WithInitializedContextAsync(context =>
            {
                EndPlaybackRequest();
                SetSnapshot(Snapshot with
                {
                    State = PlaybackState.Loading,
                    Source = _bluRayVerificationSource,
                    Title = $"{CleanDiscTitle(disc.DisplayName, device)} — Title {titleIndex + 1}",
                    Position = TimeSpan.Zero,
                    Duration = TimeSpan.Zero,
                    BluRayRuntime = _bluRayObserver.BeginLoad(cacheKey)
                });

                _library.SetProperty(context, "bluray-device", device);
                _requests.BeginRequest(LoadSource(context, $"bd://{resolution.Selector}"));
                _paused = false;
            }, cancellationToken).ConfigureAwait(false);

            await logger.InfoAsync($"Submitted Blu-ray title {titleIndex + 1} request for {device}.", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _discDiscoveryGate.Release();
        }
    }

    /// <summary>
    /// Returns the libbluray edition list for the disc, probing it headlessly on first
    /// use. The probe is the only trustworthy source of libbluray title indices; without
    /// it, indexed playback cannot be verified and the caller must refuse.
    /// </summary>
    private async Task<IReadOnlyList<BluRayEditionInfo>> EnsureBluRayEditionMapAsync(
        DiscSource disc,
        string cacheKey,
        CancellationToken cancellationToken)
    {
        if (_bluRayEditionCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
        var editions = await Task.Run(
                () => ProbeBluRayEditions(device, cancellationToken),
                cancellationToken)
            .ConfigureAwait(false);

        if (editions.Count == 0)
        {
            throw new OpticalTitleUnavailableException(
                "Parallax could not enumerate the disc's libbluray editions, so no Blu-ray title can be " +
                "verified against the disc. The title was not started rather than risking playback of the wrong program.");
        }

        _bluRayEditionCache[cacheKey] = editions;
        return editions;
    }

    /// <summary>
    /// Headless equivalent of the DVD runtime probe: opens the disc on a scratch libmpv
    /// context with no audio/video output and reads <c>edition-list</c> once the default
    /// title has loaded. Runs on a thread-pool thread; returns an empty list on any
    /// failure so the caller refuses instead of guessing.
    /// </summary>
    private IReadOnlyList<BluRayEditionInfo> ProbeBluRayEditions(string device, CancellationToken cancellationToken)
    {
        nint probe = nint.Zero;
        try
        {
            ConfigureDiscDecryptionProvider();
            if (!_library.TryLoad(_enginePath, out var loadError))
            {
                throw new InvalidOperationException(loadError ?? "libmpv could not be loaded.");
            }

            probe = _library.Create();
            _library.SetOption(probe, "terminal", "no");
            _library.SetOption(probe, "osc", "no");
            _library.SetOption(probe, "idle", "yes");
            _library.SetOption(probe, "keep-open", "no");
            _library.SetOption(probe, "force-window", "no");
            _library.SetOption(probe, "vo", "null");
            _library.SetOption(probe, "ao", "null");
            _library.SetOption(probe, "pause", "yes");
            _library.Initialize(probe);
            _library.SetProperty(probe, "bluray-device", device);
            _library.Command(probe, "loadfile", "bd://", "replace");

            var loaded = false;
            string? failure = null;
            var timeout = Stopwatch.StartNew();
            while (!loaded && failure is null && timeout.Elapsed < TimeSpan.FromSeconds(90))
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var item in _library.DrainEvents(probe))
                {
                    if (item.Kind == "file-loaded")
                        loaded = true;
                    else if (item.Kind == "end-file" && item.Level == "error")
                        failure = item.Message;
                }

                if (!loaded && failure is null)
                    Thread.Sleep(100);
            }

            if (!loaded)
            {
                logger.WarningAsync(
                        $"Blu-ray edition probe for {device} did not load the disc " +
                        (failure is not null ? $"({failure})" : $"(timeout after {timeout.Elapsed.TotalSeconds:0} s)") +
                        "; indexed titles will be refused.",
                        CancellationToken.None)
                    .GetAwaiter().GetResult();
                return [];
            }

            var count = ParseInt(_library.GetProperty(probe, "edition-list/count"));
            var editions = new List<BluRayEditionInfo>(count);
            for (var index = 0; index < count; index++)
            {
                var prefix = $"edition-list/{index}/";
                var selector = ParseInt(_library.GetProperty(probe, prefix + "id"), index);
                var title = _library.GetProperty(probe, prefix + "title") ?? string.Empty;
                var (duration, playlist) = BluRayEditionResolver.ParseEditionTitle(title);
                editions.Add(new BluRayEditionInfo(selector, duration, playlist, title));
            }

            var withPlaylist = editions.Count(edition => !string.IsNullOrWhiteSpace(edition.Playlist));
            logger.InfoAsync(
                    $"Blu-ray edition map for {device}: {editions.Count} libbluray editions " +
                    $"({withPlaylist} with playlist identity).",
                    CancellationToken.None)
                .GetAwaiter().GetResult();
            return editions;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.WarningAsync(
                    $"Blu-ray edition probe for {device} failed: {ex.Message}. Indexed titles will be refused.",
                    CancellationToken.None)
                .GetAwaiter().GetResult();
            return [];
        }
        finally
        {
            if (probe != nint.Zero)
            {
                try { _library.TerminateDestroy(probe); }
                catch { }
            }
        }
    }

    /// <summary>
    /// Post-load refusal-over-guess check for indexed Blu-ray playback: the content that
    /// actually loaded must agree with the requested MakeMKV title on runtime (within
    /// tolerance) and chapter count (exact, when known). A contradiction stops playback
    /// rather than letting an unrelated title play silently.
    /// </summary>
    private async Task VerifyLoadedBluRayTitleAsync(nint context, CancellationToken cancellationToken)
    {
        var requested = _requestedBluRayTitle;
        if (requested is null)
            return;

        var selector = _activeBluRayEditionSelector;
        var actualDuration = ParseSeconds(_library.GetProperty(context, "duration"));
        var actualChapterCount = ParseInt(_library.GetProperty(context, "chapter-list/count"), -1);

        var durationOk = requested.Duration <= TimeSpan.Zero || actualDuration <= TimeSpan.Zero ||
            (actualDuration - requested.Duration).Duration() <= BluRayEditionResolver.DurationTolerance;
        var chaptersOk = requested.ChapterCount <= 0 || actualChapterCount < 0 ||
            actualChapterCount == requested.ChapterCount;

        if (durationOk && chaptersOk)
        {
            await logger.InfoAsync(
                $"Blu-ray title reconciled: requested MakeMKV title {requested.DisplayNumber} ({DescribeBluRayTitle(requested)}), " +
                $"libbluray edition {selector} (title {selector + 1}), actual runtime={FormatDuration(actualDuration)}, " +
                $"chapters={actualChapterCount} — verified.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var detail =
            $"requested MakeMKV title {requested.DisplayNumber} ({DescribeBluRayTitle(requested)}), but libbluray edition " +
            $"{selector} (title {selector + 1}) loaded runtime={FormatDuration(actualDuration)}, chapters={actualChapterCount}";
        await logger.ErrorAsync(
            $"Blu-ray title verification failed: {detail}. Playback was stopped rather than risk playing the wrong title.",
            cancellationToken: cancellationToken).ConfigureAwait(false);

        try { _library.Command(context, "stop"); }
        catch (Exception ex)
        {
            await logger.WarningAsync($"Could not stop the mismatched Blu-ray title: {ex.Message}", cancellationToken).ConfigureAwait(false);
        }

        EndPlaybackRequest(preserveOutcome: true);
        LastPlaybackError = "The loaded Blu-ray content does not match the selected title. Playback was stopped.";

        SetSnapshot(Snapshot with
        {
            State = PlaybackState.Stopped,
            Position = TimeSpan.Zero,
            Duration = TimeSpan.Zero,
            BluRayRuntime = _bluRayObserver.Reset()
        });
    }

    private static string DescribeBluRayTitle(BluRayTitle title)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(title.Playlist)) parts.Add(title.Playlist!);
        if (title.Duration > TimeSpan.Zero) parts.Add(FormatDuration(title.Duration));
        if (title.ChapterCount > 0) parts.Add($"{title.ChapterCount} chapters");
        return parts.Count > 0 ? string.Join(", ", parts) : "no identifying metadata";
    }

    // A discovered title may only be reported as actively playing while playback is
    // genuinely live. StopAsync keeps the previous Source on the stopped snapshot, so
    // the state check is what prevents a stale PLAYING badge after stop or fault.
    internal static bool HasLiveOpticalPlayback(PlaybackSnapshot snapshot, string sourcePrefix) =>
        snapshot.State is PlaybackState.Loading or PlaybackState.Playing or PlaybackState.Paused &&
        snapshot.Source?.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase) == true;

    public async Task<IReadOnlyList<BluRayTitle>> GetBluRayTitlesAsync(DiscSource disc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (disc.Kind != DiscKind.BluRay || !disc.IsReady)
            return [];

        var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
        var cacheKey = EstablishDiscIdentity(disc);
        var wasCurrentDisc = string.Equals(_loadedBluRayCacheKey, cacheKey, StringComparison.OrdinalIgnoreCase);
        _activeBluRayDevice = device;

        var hasLiveDiscPlayback = wasCurrentDisc && HasLiveOpticalPlayback(Snapshot, "Blu-ray disc");
        var active = hasLiveDiscPlayback ? _activeBluRayTitleIndex : -1;
        var count = 0;

        IReadOnlyList<BluRayTitle> discovered;
        await _discDiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_bluRayTitleCache.TryGetValue(cacheKey, out var cached))
            {
                discovered = cached;
                await logger.InfoAsync($"Using cached Blu-ray title metadata for {disc.DisplayName} ({cached.Count} titles).", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                discovered = await DiscoverTitlesWithMakeMkvAsync(disc, cancellationToken).ConfigureAwait(false);
                if (discovered.Count > 0)
                    _bluRayTitleCache[cacheKey] = discovered;
            }
        }
        finally
        {
            _discDiscoveryGate.Release();
        }

        if (discovered.Count == 0)
        {
            return Enumerable.Range(0, count)
                .Select(index => new BluRayTitle(index, index == active, TimeSpan.Zero))
                .ToArray();
        }

        if (active < 0 && hasLiveDiscPlayback)
        {
            active = discovered.OrderByDescending(title => title.Duration).First().Index;
            _activeBluRayTitleIndex = active;
        }

        var longest = discovered.Max(title => title.Duration);
        var durationGroups = discovered
            .Where(title => title.Duration > TimeSpan.Zero)
            .GroupBy(title => Math.Round(title.Duration.TotalSeconds / 2d))
            .ToDictionary(group => group.Key, group => group.Count());

        return discovered
            .Select(title => title with
            {
                IsActive = title.Index == active,
                IsLikelyMainFeature = longest > TimeSpan.Zero && title.Duration >= longest - TimeSpan.FromSeconds(2),
                IsLikelyDuplicate = title.Duration > TimeSpan.Zero &&
                    durationGroups.TryGetValue(Math.Round(title.Duration.TotalSeconds / 2d), out var matches) && matches > 1
            })
            .OrderByDescending(title => title.IsLikelyMainFeature)
            .ThenByDescending(title => title.Duration)
            .ThenBy(title => title.Index)
            .ToArray();
    }

    public async Task OpenDvdAsync(DiscSource disc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (disc.Kind != DiscKind.Dvd)
            throw new InvalidOperationException("The selected optical source is not a DVD.");
        if (!disc.IsReady)
            throw new InvalidOperationException("The DVD drive is not ready.");
        RequireEngineForDvd();

        await _discDiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        long generation = -1;
        try
        {
            var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
            _activeDvdDevice = device;
            _activeDvdDisplayName = CleanDiscTitle(disc.DisplayName, device, "DVD Disc");
            _loadedDvdCacheKey = EstablishDiscIdentity(disc);
            _activeDvdTitleIndex = _dvdTitleCache.TryGetValue(_loadedDvdCacheKey, out var cachedDvdTitles) && cachedDvdTitles.Count > 0
                ? cachedDvdTitles.OrderByDescending(title => title.Duration).First().Index
                : -1;
            _requestedDvdMetadataIndex = _activeDvdTitleIndex;
            _activeDvdPlaybackTitleNumber = -1;
            _dvdHostReconciliationPending = true;

            await StopInternalPlaybackAsync(cancellationToken).ConfigureAwait(false);
            generation = BeginDvdHostGeneration();
            SetSnapshot(Snapshot with
            {
                State = PlaybackState.Loading,
                Source = $"DVD disc • {device}",
                Title = CleanDiscTitle(disc.DisplayName, device, "DVD Disc"),
                Position = TimeSpan.Zero,
                Duration = TimeSpan.Zero,
                BluRayRuntime = BluRayRuntimeObservation.None
            });

            _dvdHost ??= _dvdHostFactory(logger);
            _dvdHost.Engine = new DvdHostEngine(SharedEnginePath, _hardwareDecoding);
            await _dvdHost.StartAsync(
                _videoWindowHandle,
                disc,
                titleNumber: null,
                Snapshot.Volume,
                Snapshot.IsMuted,
                cancellationToken).ConfigureAwait(false);
            await logger.InfoAsync($"Started isolated DVD playback host for the longest title on {device}.", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await AbandonDvdHostGenerationAsync(generation, ex).ConfigureAwait(false);
            await ThrowIfEngineChangedAsync(ex).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _discDiscoveryGate.Release();
        }
    }

    public async Task OpenDvdTitleAsync(DiscSource disc, int titleIndex, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (disc.Kind != DiscKind.Dvd)
            throw new InvalidOperationException("The selected optical source is not a DVD.");
        if (!disc.IsReady)
            throw new InvalidOperationException("The DVD drive is not ready.");
        if (titleIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(titleIndex));
        RequireEngineForDvd();

        await _discDiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        long generation = -1;
        try
        {
            var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
            _activeDvdDevice = device;
            _activeDvdDisplayName = CleanDiscTitle(disc.DisplayName, device, "DVD Disc");
            _loadedDvdCacheKey = EstablishDiscIdentity(disc);

            if (_dvdTitleCache.TryGetValue(_loadedDvdCacheKey, out var cachedTitles))
            {
                var selected = cachedTitles.FirstOrDefault(item => item.Index == titleIndex)
                    ?? throw new InvalidOperationException($"DVD title {titleIndex + 1} is not present in the current disc metadata.");
                if (selected.Duration > TimeSpan.FromHours(12))
                    throw new InvalidOperationException("This DVD entry appears to be an aggregate navigation title and is not safe for direct playback.");

                if (!HasDvdPlaybackMapping(_loadedDvdCacheKey, titleIndex))
                    await EnsureDvdFullTitleMapAsync(disc, cachedTitles, cancellationToken).ConfigureAwait(false);

                if (!HasDvdPlaybackMapping(_loadedDvdCacheKey, titleIndex))
                {
                    throw new OpticalTitleUnavailableException(
                        $"Parallax could not confidently match DVD metadata title {titleIndex + 1} to a playable DVD title" +
                        $"{DescribeDvdMapOutcome(_loadedDvdCacheKey, titleIndex)}. " +
                        "The title was not started rather than risking playback of the wrong program.");
                }
            }

            var dvdTitleNumber = ResolveDvdPlaybackTitleNumber(_loadedDvdCacheKey, titleIndex);
            _requestedDvdMetadataIndex = titleIndex;
            _activeDvdPlaybackTitleNumber = dvdTitleNumber;
            _dvdHostReconciliationPending = true;
            _activeDvdTitleIndex = titleIndex;

            await StopInternalPlaybackAsync(cancellationToken).ConfigureAwait(false);
            generation = BeginDvdHostGeneration();
            SetSnapshot(Snapshot with
            {
                State = PlaybackState.Loading,
                Source = $"DVD disc • {device} • title {dvdTitleNumber + 1}",
                Title = $"{CleanDiscTitle(disc.DisplayName, device, "DVD Disc")} — Title {dvdTitleNumber + 1}",
                Position = TimeSpan.Zero,
                Duration = TimeSpan.Zero,
                BluRayRuntime = BluRayRuntimeObservation.None
            });

            _dvdHost ??= _dvdHostFactory(logger);
            _dvdHost.Engine = new DvdHostEngine(SharedEnginePath, _hardwareDecoding);
            await _dvdHost.StartAsync(
                _videoWindowHandle,
                disc,
                dvdTitleNumber,
                Snapshot.Volume,
                Snapshot.IsMuted,
                cancellationToken).ConfigureAwait(false);
            var mappingKnown = HasDvdPlaybackMapping(_loadedDvdCacheKey, titleIndex);
            await logger.InfoAsync(
                $"Started isolated DVD playback host for DVD selector {dvdTitleNumber} (title {dvdTitleNumber + 1}) on {device} for metadata title {titleIndex + 1}{(mappingKnown ? " using the verified full-disc map" : " using a provisional fallback")}.",
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await AbandonDvdHostGenerationAsync(generation, ex).ConfigureAwait(false);
            await ThrowIfEngineChangedAsync(ex).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _discDiscoveryGate.Release();
        }
    }

    public async Task<IReadOnlyList<BluRayTitle>> GetDvdTitlesAsync(DiscSource disc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (disc.Kind != DiscKind.Dvd || !disc.IsReady)
            return [];

        var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
        var cacheKey = EstablishDiscIdentity(disc);
        var wasCurrentDisc = string.Equals(_loadedDvdCacheKey, cacheKey, StringComparison.OrdinalIgnoreCase);
        _activeDvdDevice = device;

        var hasLiveDiscPlayback = wasCurrentDisc && HasLiveOpticalPlayback(Snapshot, "DVD disc");
        var active = hasLiveDiscPlayback ? _activeDvdTitleIndex : -1;
        var count = 0;

        IReadOnlyList<BluRayTitle> discovered;
        await _discDiscoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_dvdTitleCache.TryGetValue(cacheKey, out var cached))
            {
                discovered = cached;
                await logger.InfoAsync($"Using cached DVD title metadata for {disc.DisplayName} ({cached.Count} titles).", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                discovered = await DiscoverDvdTitlesWithMakeMkvAsync(disc, cancellationToken).ConfigureAwait(false);
                if (discovered.Count > 0)
                    _dvdTitleCache[cacheKey] = discovered;
            }
        }
        finally
        {
            _discDiscoveryGate.Release();
        }

        var aggregateCount = discovered.Count(title => title.Duration > TimeSpan.FromHours(12));
        if (aggregateCount > 0)
        {
            discovered = discovered
                .Where(title => title.Duration <= TimeSpan.FromHours(12))
                .ToArray();
            await logger.InfoAsync($"Hidden {aggregateCount} aggregate DVD navigation title{(aggregateCount == 1 ? string.Empty : "s")} longer than 12 hours.", cancellationToken)
                .ConfigureAwait(false);
        }

        if (discovered.Count == 0)
        {
            return Enumerable.Range(0, count)
                .Select(index => new BluRayTitle(index, index == active, TimeSpan.Zero, SourceKind: DiscKind.Dvd))
                .ToArray();
        }

        if (active < 0 && hasLiveDiscPlayback)
        {
            active = discovered.OrderByDescending(title => title.Duration).First().Index;
            _activeDvdTitleIndex = active;
        }

        var episodeRange = discovered
            .Where(title => title.Duration >= TimeSpan.FromMinutes(18) && title.Duration <= TimeSpan.FromMinutes(75))
            .ToArray();
        var hasEpisodeSet = episodeRange.Length >= 2;
        var longest = discovered.Max(title => title.Duration);
        var durationGroups = discovered
            .Where(title => title.Duration > TimeSpan.Zero)
            .GroupBy(title => Math.Round(title.Duration.TotalSeconds / 2d))
            .ToDictionary(group => group.Key, group => group.Count());
        Dictionary<int, int>? verifiedMappings = null;
        lock (_dvdMappingSync)
        {
            if (_dvdPlaybackTitleByMetadataIndex.TryGetValue(cacheKey, out var currentMappings))
                verifiedMappings = new Dictionary<int, int>(currentMappings);
        }

        return discovered
            .Select(title =>
            {
                var playbackTitleNumber = -1;
                var hasVerifiedMapping = verifiedMappings is not null &&
                    verifiedMappings.TryGetValue(title.Index, out playbackTitleNumber);
                return title with
                {
                    IsActive = title.Index == active,
                    IsLikelyEpisode = hasEpisodeSet && title.Duration >= TimeSpan.FromMinutes(18) && title.Duration <= TimeSpan.FromMinutes(75),
                    IsLikelyMainFeature = !hasEpisodeSet && longest > TimeSpan.Zero && title.Duration >= longest - TimeSpan.FromSeconds(2),
                    IsLikelyDuplicate = title.Duration > TimeSpan.Zero &&
                        durationGroups.TryGetValue(Math.Round(title.Duration.TotalSeconds / 2d), out var matches) && matches > 1,
                    SourceKind = DiscKind.Dvd,
                    DvdPlaybackTitleNumber = hasVerifiedMapping ? playbackTitleNumber : (int?)null,
                    IsDvdMappingVerified = hasVerifiedMapping
                };
            })
            .OrderByDescending(title => title.IsActive)
            .ThenByDescending(title => title.IsLikelyEpisode)
            .ThenByDescending(title => title.IsLikelyMainFeature)
            .ThenByDescending(title => title.Duration)
            .ThenBy(title => title.Index)
            .ToArray();
    }

    private async Task<IReadOnlyList<BluRayTitle>> DiscoverTitlesWithMakeMkvAsync(DiscSource disc, CancellationToken cancellationToken)
    {
        var executable = new[]
        {
            @"C:\Program Files (x86)\MakeMKV\makemkvcon64.exe",
            @"C:\Program Files\MakeMKV\makemkvcon64.exe",
            @"C:\Program Files (x86)\MakeMKV\makemkvcon.exe",
            @"C:\Program Files\MakeMKV\makemkvcon.exe"
        }.FirstOrDefault(File.Exists);
        if (executable is null) return [];

        var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = $"-r --minlength=0 info dev:{QuoteArgument(device)}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(startInfo);
            if (process is null) return [];
            using var cancellationRegistration = cancellationToken.Register(() => TryKillProcess(process));
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                await logger.WarningAsync($"MakeMKV title discovery exited with code {process.ExitCode}: {error}", cancellationToken).ConfigureAwait(false);
                return [];
            }

            var builders = new Dictionary<int, TitleInfoBuilder>();
            foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var match = Regex.Match(rawLine, "^TINFO:(\\d+),(\\d+),\\d+,\"(.*)\"$");
                if (!match.Success) continue;
                var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var code = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var value = match.Groups[3].Value.Replace("\"\"", "\"");
                if (!builders.TryGetValue(index, out var builder)) builders[index] = builder = new TitleInfoBuilder(index);
                switch (code)
                {
                    case 2: builder.Name = value; break;
                    case 8: builder.ChapterCount = ParseInt(value); break;
                    case 9: if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var duration)) builder.Duration = duration; break;
                    case 16: builder.Playlist = value; break;
                    case 30: if (string.IsNullOrWhiteSpace(builder.Name)) builder.Name = value; break;
                    case 49: if (string.IsNullOrWhiteSpace(builder.Name)) builder.Name = value; break;
                }
            }

            var result = builders.Values
                .Where(builder => builder.Duration > TimeSpan.Zero || builder.ChapterCount > 0 || !string.IsNullOrWhiteSpace(builder.Playlist))
                .Select(builder => new BluRayTitle(builder.Index, false, builder.Duration, builder.ChapterCount, builder.Playlist, builder.Name))
                .ToArray();
            await logger.InfoAsync($"MakeMKV reported {result.Length} Blu-ray titles for {device}.", cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await logger.InfoAsync($"MakeMKV title discovery cancelled for {disc.DisplayName}.", CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await logger.WarningAsync($"MakeMKV title discovery failed: {ex.Message}", cancellationToken).ConfigureAwait(false);
            return [];
        }
    }

    private async Task<IReadOnlyList<BluRayTitle>> DiscoverDvdTitlesWithMakeMkvAsync(DiscSource disc, CancellationToken cancellationToken)
    {
        var executable = new[]
        {
            @"C:\Program Files (x86)\MakeMKV\makemkvcon64.exe",
            @"C:\Program Files\MakeMKV\makemkvcon64.exe",
            @"C:\Program Files (x86)\MakeMKV\makemkvcon.exe",
            @"C:\Program Files\MakeMKV\makemkvcon.exe"
        }.FirstOrDefault(File.Exists);
        if (executable is null) return [];

        var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = $"-r --minlength=0 info dev:{QuoteArgument(device)}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var process = Process.Start(startInfo);
            if (process is null) return [];
            using var cancellationRegistration = cancellationToken.Register(() => TryKillProcess(process));
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                await logger.WarningAsync($"MakeMKV DVD title discovery exited with code {process.ExitCode}: {error}", cancellationToken).ConfigureAwait(false);
                return [];
            }

            var builders = new Dictionary<int, TitleInfoBuilder>();
            foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var match = Regex.Match(rawLine, "^TINFO:(\\d+),(\\d+),\\d+,\"(.*)\"$");
                if (!match.Success) continue;
                var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var code = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var value = match.Groups[3].Value.Replace("\"\"", "\"");
                if (!builders.TryGetValue(index, out var builder)) builders[index] = builder = new TitleInfoBuilder(index);
                switch (code)
                {
                    case 2: builder.Name = value; break;
                    case 8: builder.ChapterCount = ParseInt(value); break;
                    case 9: if (TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var duration)) builder.Duration = duration; break;
                    case 16: builder.Playlist = value; break;
                    case 30: if (string.IsNullOrWhiteSpace(builder.Name)) builder.Name = value; break;
                    case 49: if (string.IsNullOrWhiteSpace(builder.Name)) builder.Name = value; break;
                }
            }

            var result = builders.Values
                .Where(builder => builder.Duration > TimeSpan.Zero || builder.ChapterCount > 0 || !string.IsNullOrWhiteSpace(builder.Name))
                .Select(builder => new BluRayTitle(
                    builder.Index,
                    false,
                    builder.Duration,
                    builder.ChapterCount,
                    builder.Playlist,
                    builder.Name,
                    SourceKind: DiscKind.Dvd))
                .ToArray();
            await logger.InfoAsync($"MakeMKV reported {result.Length} DVD titles for {device}.", cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await logger.InfoAsync($"MakeMKV DVD title discovery cancelled for {disc.DisplayName}.", CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            await logger.WarningAsync($"MakeMKV DVD title discovery failed: {ex.Message}", cancellationToken).ConfigureAwait(false);
            return [];
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best effort only. Cancellation still unwinds the discovery task.
        }
    }

    private bool HasDvdPlaybackMapping(string cacheKey, int metadataIndex)
    {
        lock (_dvdMappingSync)
        {
            return _dvdPlaybackTitleByMetadataIndex.TryGetValue(cacheKey, out var mapping) &&
                mapping.TryGetValue(metadataIndex, out var selector) &&
                selector >= 0;
        }
    }

    private async Task EnsureDvdFullTitleMapAsync(
        DiscSource disc,
        IReadOnlyList<BluRayTitle> metadataTitles,
        CancellationToken cancellationToken)
    {
        // Called only for the currently loaded DVD: OpenDvdTitleAsync establishes the
        // identity first, and reusing that key keeps degraded/insufficient identities
        // consistent instead of re-establishing them per call.
        var cacheKey = _loadedDvdCacheKey ?? EstablishDiscIdentity(disc);
        lock (_dvdMappingSync)
        {
            if (_dvdFullMapCache.Contains(cacheKey))
                return;
        }

        var probePath = Path.Combine(AppContext.BaseDirectory, "dvd-probe", "ParallaxStudio.DvdProbe.exe");
        if (!File.Exists(probePath))
            throw new InvalidOperationException($"DVD title-map probe is missing: {probePath}");

        var device = Path.GetPathRoot(disc.DriveRoot) ?? disc.DriveRoot;
        var startInfo = new ProcessStartInfo
        {
            FileName = probePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(device);
        startInfo.ArgumentList.Add("0");
        startInfo.ArgumentList.Add(SharedEnginePath);

        await logger.InfoAsync($"Building full DVD title map for {device} before playback using the first authored title as the probe anchor.", cancellationToken).ConfigureAwait(false);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("The isolated DVD title-map probe could not be started.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            var exitTask = process.WaitForExitAsync(cancellationToken);
            var completed = await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(60), cancellationToken)).ConfigureAwait(false);
            if (!ReferenceEquals(completed, exitTask))
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("The isolated DVD title-map probe did not finish within 60 seconds.");
            }
            await exitTask.ConfigureAwait(false);
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = (await stderrTask.ConfigureAwait(false)).Trim();
        if (!string.IsNullOrWhiteSpace(stderr))
            await logger.WarningAsync($"DVD title-map probe error output: {stderr}", cancellationToken).ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            var unsignedExit = unchecked((uint)process.ExitCode);
            throw new InvalidOperationException($"DVD title mapping failed in the isolated probe (exit 0x{unsignedExit:X8}).");
        }

        await ApplyDvdTitleMapAsync(cacheKey, metadataTitles, ParseDvdEditionMap(stdout), cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyDvdTitleMapAsync(
        string cacheKey,
        IReadOnlyList<BluRayTitle> metadataTitles,
        IReadOnlyList<DvdEditionInfo> editions,
        CancellationToken cancellationToken)
    {
        var result = DvdTitleMatcher.BuildFullMap(metadataTitles, editions);

        await logger.InfoAsync(
            $"DVD title-map inputs: metadata [{string.Join(", ", metadataTitles.OrderBy(title => title.Index).Select(title => $"{title.DisplayNumber}={DvdTitleMatcher.Format(title.Duration)}/{title.ChapterCount}ch"))}]; " +
            $"DVD titles [{string.Join(", ", editions.OrderBy(edition => edition.Selector).Select(edition => $"{edition.Selector + 1}={DvdTitleMatcher.Format(edition.Duration)}"))}].",
            cancellationToken).ConfigureAwait(false);

        lock (_dvdMappingSync)
        {
            _dvdTitleMapResults[cacheKey] = result;
            if (result.Mapping.Count > 0)
            {
                _dvdPlaybackTitleByMetadataIndex[cacheKey] = new Dictionary<int, int>(result.Mapping);
                _dvdFullMapCache.Add(cacheKey);
            }
        }

        var mappedText = string.Join(", ", result.Outcomes
            .Where(outcome => outcome.Kind == DvdTitleMatchKind.Unique)
            .OrderBy(outcome => outcome.MetadataIndex)
            .Select(outcome => $"metadata {outcome.MetadataIndex + 1}->DVD title {outcome.Selector + 1}" +
                (outcome.Basis == DvdTitleMatchBasis.Calibrated ? " (calibrated)" : string.Empty)));
        if (result.Calibration is not null)
            await logger.InfoAsync($"DVD title-map calibration: {result.Calibration}.", cancellationToken).ConfigureAwait(false);
        else if (!string.IsNullOrWhiteSpace(result.CalibrationNote))
            await logger.InfoAsync($"DVD title-map calibration: {result.CalibrationNote}.", cancellationToken).ConfigureAwait(false);
        await logger.InfoAsync($"Full DVD title map built with {result.Mapping.Count} confident matches: {mappedText}.", cancellationToken).ConfigureAwait(false);

        foreach (var outcome in result.Outcomes.Where(outcome => outcome.Kind != DvdTitleMatchKind.Unique))
        {
            await logger.WarningAsync(
                $"DVD metadata title {outcome.MetadataIndex + 1} not mapped ({outcome.Kind.ToString().ToLowerInvariant()}): {outcome.Reason}.",
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Test seam: installs discovered metadata for <paramref name="disc"/> and applies the
    /// production title-map path to probe-style <paramref name="editions"/>, exactly as
    /// EnsureDvdFullTitleMapAsync does after the isolated probe returns.
    /// </summary>
    internal async Task SeedDvdTitleMapForTestingAsync(
        DiscSource disc,
        IReadOnlyList<BluRayTitle> metadataTitles,
        IReadOnlyList<DvdEditionInfo> editions)
    {
        var cacheKey = EstablishDiscIdentity(disc);
        await _discDiscoveryGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _dvdTitleCache[cacheKey] = metadataTitles;
        }
        finally
        {
            _discDiscoveryGate.Release();
        }

        await ApplyDvdTitleMapAsync(cacheKey, metadataTitles, editions, CancellationToken.None).ConfigureAwait(false);
        lock (_dvdMappingSync)
        {
            // The probe ran; do not run the real probe executable for this disc.
            _dvdFullMapCache.Add(cacheKey);
        }
    }

    internal IReadOnlyDictionary<int, int> GetDvdTitleMapForTesting(DiscSource disc)
    {
        lock (_dvdMappingSync)
        {
            return _dvdPlaybackTitleByMetadataIndex.TryGetValue(EstablishDiscIdentity(disc), out var mapping)
                ? new Dictionary<int, int>(mapping)
                : new Dictionary<int, int>();
        }
    }

    private string DescribeDvdMapOutcome(string cacheKey, int metadataIndex)
    {
        lock (_dvdMappingSync)
        {
            if (!_dvdTitleMapResults.TryGetValue(cacheKey, out var result) || result.OutcomeFor(metadataIndex) is not { } outcome)
                return string.Empty;
            return outcome.Kind == DvdTitleMatchKind.Unique
                ? " (its mapping was withdrawn after a conflicting playback check; see the log)"
                : $" ({outcome.Kind.ToString().ToLowerInvariant()}: {outcome.Reason})";
        }
    }

    internal static IReadOnlyList<DvdEditionInfo> ParseDvdEditionMap(string output)
    {
        var result = new List<DvdEditionInfo>();
        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!rawLine.StartsWith("DVD_EDITION|", StringComparison.Ordinal)) continue;
            var parts = rawLine.Split('|', 5);
            if (parts.Length != 5 ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var selector) ||
                !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                !double.IsFinite(seconds) || seconds <= 0)
            {
                continue;
            }

            string? title = null;
            try { title = Encoding.UTF8.GetString(Convert.FromBase64String(parts[4])); } catch { }
            result.Add(new DvdEditionInfo(
                selector,
                TimeSpan.FromSeconds(seconds),
                title,
                parts[3] == "1"));
        }
        return result;
    }

    private int ResolveDvdPlaybackTitleNumber(string cacheKey, int metadataIndex)
    {
        lock (_dvdMappingSync)
        {
            if (_dvdPlaybackTitleByMetadataIndex.TryGetValue(cacheKey, out var mapping) &&
                mapping.TryGetValue(metadataIndex, out var playbackTitleNumber) &&
                playbackTitleNumber >= 0)
            {
                return playbackTitleNumber;
            }
        }

        return metadataIndex;
    }

    private async Task ReconcileDvdHostTitleAsync(PlaybackSnapshot hostSnapshot, CancellationToken cancellationToken)
    {
        _dvdHostReconciliationPending = false;
        if (_dvdHost is not { IsActive: true } ||
            string.IsNullOrWhiteSpace(_loadedDvdCacheKey) ||
            !_dvdTitleCache.TryGetValue(_loadedDvdCacheKey, out var metadataTitles) ||
            metadataTitles.Count == 0)
        {
            return;
        }

        IReadOnlyList<MediaChapter> chapters;
        try
        {
            chapters = await _dvdHost.GetChaptersAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await logger.WarningAsync($"DVD title reconciliation could not read chapters: {ex.Message}", cancellationToken).ConfigureAwait(false);
            chapters = [];
        }

        var actualDuration = hostSnapshot.Duration;
        var actualChapterCount = chapters.Count;
        var selector = _activeDvdPlaybackTitleNumber;
        var cacheKey = _loadedDvdCacheKey;
        DvdRuntimeCalibration? calibration;
        lock (_dvdMappingSync)
        {
            calibration = _dvdTitleMapResults.TryGetValue(cacheKey, out var mapResult) ? mapResult.Calibration : null;
        }
        var loaded = DvdTitleMatcher.MatchLoadedTitle(metadataTitles, actualDuration, actualChapterCount, calibration);
        if (loaded.Kind != DvdTitleMatchKind.Unique || loaded.Title is not { } match)
        {
            // Not evidence either way: keep any mapping the full title map established and
            // keep presenting the requested title, but say that it could not be verified.
            await logger.WarningAsync(
                $"DVD title reconciliation could not verify DVD selector {selector} (title {selector + 1}) " +
                $"({loaded.Kind.ToString().ToLowerInvariant()}): {loaded.Reason}. " +
                $"runtime={FormatDuration(actualDuration)}, chapters={actualChapterCount}.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var previousMetadataIndex = _requestedDvdMetadataIndex;

        if (selector >= 0)
        {
            var conflicts = new List<string>();
            lock (_dvdMappingSync)
            {
                if (!_dvdPlaybackTitleByMetadataIndex.TryGetValue(cacheKey, out var mapping))
                {
                    mapping = new Dictionary<int, int>();
                    _dvdPlaybackTitleByMetadataIndex[cacheKey] = mapping;
                }

                // An existing entry that disagrees with this observation means one of the two
                // inferences was wrong, and neither can be preferred. Remove both claims rather
                // than letting the later observation silently overwrite the earlier one.
                foreach (var stale in mapping.Where(pair => pair.Value == selector && pair.Key != match.Index).ToArray())
                {
                    mapping.Remove(stale.Key);
                    conflicts.Add($"metadata title {stale.Key + 1} had been mapped to DVD title {selector + 1}");
                }

                if (mapping.TryGetValue(match.Index, out var mappedSelector) && mappedSelector != selector)
                {
                    mapping.Remove(match.Index);
                    conflicts.Add($"metadata title {match.DisplayNumber} had been mapped to DVD title {mappedSelector + 1}");
                }

                if (conflicts.Count == 0)
                    mapping[match.Index] = selector;
            }

            if (conflicts.Count > 0)
            {
                // The requested title stays the presented one, now unverified.
                await logger.WarningAsync(
                    $"DVD title reconciliation conflict: DVD selector {selector} (title {selector + 1}) loaded runtime={FormatDuration(actualDuration)}, " +
                    $"chapters={actualChapterCount}, which only metadata title {match.DisplayNumber} matches, but {string.Join("; ", conflicts)}. " +
                    "The conflicting mappings were withdrawn; those titles are refused for this disc until Parallax Studio is restarted.",
                    cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        _activeDvdTitleIndex = match.Index;

        var requestedText = previousMetadataIndex >= 0 ? (previousMetadataIndex + 1).ToString(CultureInfo.InvariantCulture) : "longest";
        await logger.InfoAsync(
            $"DVD title reconciled: requested metadata title {requestedText}, DVD selector {_activeDvdPlaybackTitleNumber} (title {_activeDvdPlaybackTitleNumber + 1}), " +
            $"actual runtime={FormatDuration(actualDuration)}, chapters={actualChapterCount}, " +
            $"matched metadata title {match.DisplayNumber} ({match.DurationText}, {match.ChapterCount} chapters).",
            cancellationToken).ConfigureAwait(false);
    }

    private PlaybackSnapshot ApplyDvdHostPresentation(PlaybackSnapshot hostSnapshot)
    {
        if (string.IsNullOrWhiteSpace(_loadedDvdCacheKey) ||
            !_dvdTitleCache.TryGetValue(_loadedDvdCacheKey, out var titles))
        {
            return hostSnapshot;
        }

        var activeTitle = titles.FirstOrDefault(title => title.Index == _activeDvdTitleIndex);
        var programText = _activeDvdPlaybackTitleNumber >= 0
            ? $" • DVD title {_activeDvdPlaybackTitleNumber + 1}"
            : string.Empty;
        var titleText = activeTitle is null
            ? _activeDvdDisplayName
            : $"{_activeDvdDisplayName} — {activeTitle.PrimaryText}";

        return hostSnapshot with
        {
            Source = $"DVD disc • {_activeDvdDevice}{programText}",
            Title = titleText
        };
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss") : duration.ToString(@"m\:ss");

    // Single source of optical cache identity. Strong identities derive from the disc
    // itself and are drive-letter independent; degraded identities stay drive-scoped;
    // insufficient identities are made unique per establishment so cached optical title
    // and mapping data can never be reused across a media transition that left no
    // distinguishing evidence. Internal for deterministic fallback regression coverage.
    internal string EstablishDiscIdentity(DiscSource disc) =>
        EstablishOpticalIdentity(OpticalDiscIdentity.Build(disc));

    // Test seam: exercises the insufficient-identity non-reuse mechanism with a
    // deterministic identity, independent of the host drive's evidence.
    internal string EstablishDiscIdentityForTesting(OpticalDiscIdentityInfo identity) =>
        EstablishOpticalIdentity(identity);

    private string EstablishOpticalIdentity(OpticalDiscIdentityInfo identity)
    {
        if (_establishedOpticalIdentities.Add(identity.Key))
        {
            _ = logger.InfoAsync(identity.Classification switch
            {
                OpticalIdentityClassification.Strong =>
                    $"Optical identity established: {identity.Summary}.",
                OpticalIdentityClassification.Degraded =>
                    $"Optical identity degraded: {identity.Summary}; session caches remain drive-scoped.",
                _ =>
                    $"Optical identity insufficient: {identity.Summary}; cached optical titles and mappings will not be reused."
            });
        }

        return identity.IsReusable
            ? identity.Key
            : $"{identity.Key}|SEQ{Interlocked.Increment(ref _insufficientIdentitySequence).ToString(CultureInfo.InvariantCulture)}";
    }

    private static string QuoteArgument(string value) => value.Contains(' ') ? $"\"{value}\"" : value;

    private sealed class TitleInfoBuilder(int index)
    {
        public int Index { get; } = index;
        public TimeSpan Duration { get; set; }
        public int ChapterCount { get; set; }
        public string? Playlist { get; set; }
        public string? Name { get; set; }
    }

    public async Task TogglePauseAsync(CancellationToken cancellationToken = default)
    {
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.TogglePauseAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // With no actively loading or playing media there is nothing to pause; toggling
        // would only publish a Playing/Paused state the poll loop has to correct.
        if (Snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused or PlaybackState.Loading))
            return;

        await RunPlayerCommandAsync(context =>
        {
            _paused = !_paused;
            _library.SetProperty(context, "pause", _paused ? "yes" : "no");
            // During Loading the poll loop owns the published state; only a settled
            // Playing/Paused state is flipped here.
            if (Snapshot.State is PlaybackState.Playing or PlaybackState.Paused)
                SetSnapshot(Snapshot with { State = _paused ? PlaybackState.Paused : PlaybackState.Playing });
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var previous = Snapshot;
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.StopAsync(cancellationToken).ConfigureAwait(false);
            await LogPlaybackStoppedAsync(previous, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!IsInitialized) return; // Without an engine nothing plays, and a caller that stops first can go on.

        await WithInitializedContextAsync(context =>
        {
            _library.Command(context, "stop");
            EndPlaybackRequest();
            ClearNetworkPause(context);
            _paused = false;
            SetSnapshot(Snapshot with
            {
                State = PlaybackState.Stopped,
                Position = TimeSpan.Zero,
                Duration = TimeSpan.Zero,
                BluRayRuntime = _bluRayObserver.Reset()
            });
        }, cancellationToken).ConfigureAwait(false);
        await LogPlaybackStoppedAsync(previous, cancellationToken).ConfigureAwait(false);
    }

    // Stop is a deliberate user (or UI-flow) action, never a poll-loop event, so one
    // INFO line with the previous context is safe and useful for diagnostics.
    private async Task LogPlaybackStoppedAsync(PlaybackSnapshot previous, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(previous.Source) &&
            previous.State is not (PlaybackState.Loading or PlaybackState.Playing or PlaybackState.Paused))
            return;

        await logger.InfoAsync(
            $"Playback stopped: source={previous.Source ?? "none"}, title={previous.Title}, previous state={previous.State}.",
            cancellationToken).ConfigureAwait(false);
    }

    // libmpv reports success for a seek that a stream cannot perform.
    private void ThrowIfNotSeekable()
    {
        if (Snapshot.Network is { CanSeek: false }) throw new InvalidOperationException("This stream does not support seeking.");
    }

    public async Task SeekRelativeAsync(double seconds, CancellationToken cancellationToken = default)
    {
        ThrowIfNotSeekable();
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SeekRelativeAsync(seconds, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunPlayerCommandAsync(context =>
        {
            _bluRayObserver.OnDiscontinuity();
            _library.Command(context, "seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), "relative+exact");
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SeekAbsoluteAsync(double seconds, CancellationToken cancellationToken = default)
    {
        ThrowIfNotSeekable();
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SeekAbsoluteAsync(seconds, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunPlayerCommandAsync(context =>
        {
            _bluRayObserver.OnDiscontinuity();
            _library.Command(context, "seek", Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetMutedAsync(bool muted, CancellationToken cancellationToken = default)
    {
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SetMutedAsync(muted, cancellationToken).ConfigureAwait(false);
            SetSnapshot(Snapshot with { IsMuted = muted });
            return;
        }

        await RunPlayerCommandAsync(context =>
        {
            _library.SetProperty(context, "mute", muted ? "yes" : "no");
            SetSnapshot(Snapshot with { IsMuted = muted });
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetVolumeAsync(double volume, CancellationToken cancellationToken = default)
    {
        volume = Math.Clamp(volume, 0, 100);
        SetSnapshot(Snapshot with { Volume = volume });
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SetVolumeAsync(volume, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!IsInitialized) return;

        await RunPlayerCommandAsync(context =>
            _library.SetProperty(context, "volume", volume.ToString("0.##", CultureInfo.InvariantCulture)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MediaTrack>> GetTracksAsync(CancellationToken cancellationToken = default)
    {
        if (_usingDvdHost && _dvdHost is { IsActive: true })
            return await _dvdHost.GetTracksAsync(cancellationToken).ConfigureAwait(false);

        var result = new List<MediaTrack>();
        await WithInitializedContextAsync(context =>
        {
            var count = ParseInt(_library.GetProperty(context, "track-list/count"));
            var videoWidth = ParseInt(_library.GetProperty(context, "video-params/w"));
            var videoHeight = ParseInt(_library.GetProperty(context, "video-params/h"));
            var videoFps = ParseDouble(FirstNonEmpty(
                _library.GetProperty(context, "container-fps"),
                _library.GetProperty(context, "estimated-vf-fps")));
            var videoGamma = _library.GetProperty(context, "video-params/gamma");
            var videoDetails = BuildVideoDetails(videoWidth, videoHeight, videoFps, videoGamma);
            var activeAudioId = ParseInt(_library.GetProperty(context, "aid"), -1);
            var activeSubtitleId = ParseInt(_library.GetProperty(context, "sid"), -1);
            var activeVideoId = ParseInt(_library.GetProperty(context, "vid"), -1);
            for (var index = 0; index < count; index++)
            {
                var prefix = $"track-list/{index}/";
                var type = _library.GetProperty(context, prefix + "type");
                var kind = type switch
                {
                    "video" => MediaTrackKind.Video,
                    "audio" => MediaTrackKind.Audio,
                    "sub" => MediaTrackKind.Subtitle,
                    _ => (MediaTrackKind?)null
                };
                if (kind is null) continue;

                var id = ParseInt(_library.GetProperty(context, prefix + "id"));
                var title = _library.GetProperty(context, prefix + "title");
                var language = _library.GetProperty(context, prefix + "lang");
                var codec = _library.GetProperty(context, prefix + "codec");
                var channels = _library.GetProperty(context, prefix + "demux-channel-count");
                var channelLayout = _library.GetProperty(context, prefix + "demux-channels");
                var sampleRate = ParseInt(_library.GetProperty(context, prefix + "demux-samplerate"));
                var audioLayout = FirstNonEmpty(channelLayout, !string.IsNullOrWhiteSpace(channels) ? $"{channels} ch" : null);
                var audioDetails = string.Join(" • ", new[]
                {
                    audioLayout,
                    sampleRate > 0 ? $"{sampleRate / 1000d:0.#} kHz" : null
                }.Where(value => !string.IsNullOrWhiteSpace(value)));
                var details = kind switch
                {
                    MediaTrackKind.Audio => string.IsNullOrWhiteSpace(audioDetails) ? null : audioDetails,
                    MediaTrackKind.Video => videoDetails,
                    _ => null
                };
                var label = string.IsNullOrWhiteSpace(title)
                    ? $"{kind} {id}"
                    : title;

                result.Add(new MediaTrack(
                    id, kind.Value, label, language, codec, details,
                    IsYes(_library.GetProperty(context, prefix + "default")),
                    IsYes(_library.GetProperty(context, prefix + "forced")),
                    kind.Value switch
                    {
                        MediaTrackKind.Audio => id == activeAudioId,
                        MediaTrackKind.Subtitle => id == activeSubtitleId,
                        MediaTrackKind.Video => id == activeVideoId,
                        _ => IsYes(_library.GetProperty(context, prefix + "selected"))
                    }));
            }
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<IReadOnlyList<MediaChapter>> GetChaptersAsync(CancellationToken cancellationToken = default)
    {
        if (_usingDvdHost && _dvdHost is { IsActive: true })
            return await _dvdHost.GetChaptersAsync(cancellationToken).ConfigureAwait(false);

        var result = new List<MediaChapter>();
        await WithInitializedContextAsync(context =>
        {
            var count = ParseInt(_library.GetProperty(context, "chapter-list/count"));
            var current = ParseInt(_library.GetProperty(context, "chapter"), -1);
            for (var index = 0; index < count; index++)
            {
                var prefix = $"chapter-list/{index}/";
                var title = _library.GetProperty(context, prefix + "title");
                var start = ParseSeconds(_library.GetProperty(context, prefix + "time"));
                result.Add(new MediaChapter(index, string.IsNullOrWhiteSpace(title) ? $"Chapter {index + 1}" : title, start, index == current));
            }
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task SelectTrackAsync(MediaTrack track, CancellationToken cancellationToken = default)
    {
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SelectTrackAsync(track, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunPlayerCommandAsync(context =>
        {
            var property = track.Kind switch
            {
                MediaTrackKind.Audio => "aid",
                MediaTrackKind.Subtitle => "sid",
                MediaTrackKind.Video => "vid",
                _ => throw new ArgumentOutOfRangeException(nameof(track))
            };
            _library.SetProperty(context, property, track.Id <= 0 ? "no" : track.Id.ToString(CultureInfo.InvariantCulture));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SelectChapterAsync(int chapterIndex, CancellationToken cancellationToken = default)
    {
        ThrowIfNotSeekable();
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SelectChapterAsync(chapterIndex, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunPlayerCommandAsync(context =>
        {
            _bluRayObserver.OnDiscontinuity();
            _library.SetProperty(context, "chapter", Math.Max(0, chapterIndex).ToString(CultureInfo.InvariantCulture));
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task LoadExternalSubtitleAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A subtitle path is required.", nameof(path));
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Subtitle file not found.", fullPath);

        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.LoadExternalSubtitleAsync(fullPath, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunPlayerCommandAsync(context => _library.Command(context, "sub-add", fullPath, "select"), cancellationToken)
            .ConfigureAwait(false);
    }

    // The position before controls covered it. Null while subtitles are where they belong.
    private string? _subtitlePosition;

    public async Task SetSubtitleLiftAsync(double percent, CancellationToken cancellationToken = default)
    {
        if (_disposed) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsInitialized) return;
            if (!(percent > 0))
            {
                if (_subtitlePosition is { } original && _library.TrySetProperty(_context, "sub-pos", original)) _subtitlePosition = null;
                return;
            }

            _subtitlePosition ??= _library.GetProperty(_context, "sub-pos");
            if (!double.TryParse(_subtitlePosition, NumberStyles.Float, CultureInfo.InvariantCulture, out var from))
            {
                _subtitlePosition = null;
                return;
            }

            var lifted = Math.Max(0, from - Math.Min(percent, 60));
            _library.TrySetProperty(_context, "sub-pos", lifted.ToString("0.###", CultureInfo.InvariantCulture));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetSubtitleDelayAsync(double seconds, CancellationToken cancellationToken = default)
    {
        if (_usingDvdHost && _dvdHost is { IsActive: true })
        {
            await _dvdHost.SetSubtitleDelayAsync(seconds, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunPlayerCommandAsync(context =>
            _library.SetProperty(context, "sub-delay", seconds.ToString("0.###", CultureInfo.InvariantCulture)),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task PollPlaybackAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        (long LoadId, bool IsLibMmbd)? providerResult = null;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_usingDvdHost)
                {
                    await PollDvdHostAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                List<MpvDiagnosticEvent> diagnosticEvents = [];
                long? providerCheckLoad = null;
                string? decoding = null;
                var endedRequests = 0L;
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!IsInitialized) continue;
                    endedRequests = _endedRequests;

                    // Events of an earlier file must not change the state of the newest request.
                    // Without entry ids (unknown origin) the playback state falls back to event
                    // order, but the Blu-ray observer accepts no such evidence.
                    diagnosticEvents = _requests.Attribute(_library.DrainEvents(_context), ReadInsertedEntries);

                    // A single drain can contain an error for one playlist item and a successful
                    // start for the next. Keep all diagnostics but publish only the final item.
                    var childStart = _requests.IsPlaylist
                        ? diagnosticEvents.FindLastIndex(e => e.Kind == "start-file" && e.Origin == PlaybackEventOrigin.Current)
                        : -1;
                    if (childStart >= 0)
                    {
                        LastPlaybackError = null;
                        for (var i = 0; i < childStart; i++)
                            if (diagnosticEvents[i].Origin == PlaybackEventOrigin.Current)
                                diagnosticEvents[i] = diagnosticEvents[i] with { Origin = PlaybackEventOrigin.Earlier };
                    }

                    var fileLoaded = diagnosticEvents.Any(item => item.Kind == "file-loaded" && item.Origin != PlaybackEventOrigin.Earlier);
                    var failed = diagnosticEvents.LastOrDefault(item => item.Kind == "end-file" && item.Level == "error" && item.Origin != PlaybackEventOrigin.Earlier);

                    // The cause is assigned here, under the gate, so that no new request can start
                    // between attributing an error and assigning it.
                    if (diagnosticEvents.LastOrDefault(IsCause) is { } cause)
                        LastPlaybackError = cause.Message;

                    var position = ParseSeconds(_library.GetProperty(_context, "time-pos"));
                    var duration = ParseSeconds(_library.GetProperty(_context, "duration"));
                    var pause = _library.GetProperty(_context, "pause");
                    var idle = _library.GetProperty(_context, "idle-active");
                    var mute = _library.GetProperty(_context, "mute");

                    var playbackTitle = Snapshot.Title;
                    var playbackSource = Snapshot.Source;
                    if (_requests.IsPlaylist && (childStart >= 0 || fileLoaded))
                    {
                        var path = _library.GetProperty(_context, "path");
                        var entry = childStart >= 0 ? diagnosticEvents[childStart].EntryId ?? 0 : _network?.State.Entry ?? 0;
                        // The guard still knows a refused or failed entry when "path" is already empty.
                        var remote = _networkGuard?.Find(entry)
                            ?? (string.IsNullOrWhiteSpace(path) ? null : NetworkPolicy.Classify(path));
                        if (remote is { IsRemote: true })
                        {
                            if (childStart >= 0 || _network is null)
                                _network = new NetworkLoad(entry) { Refusal = remote.Refusal };
                            playbackSource = NetworkMediaUrl.SourceLabel(remote.Address);
                            playbackTitle = NetworkMediaUrl.Host(remote.Address);
                        }
                        else if (!string.IsNullOrWhiteSpace(path))
                        {
                            LeaveNetworkEntry();
                            playbackSource = path;
                            playbackTitle = Path.GetFileNameWithoutExtension(path);
                        }
                    }

                    // libmpv's own text says nothing useful here, and the log lines around it cannot be attributed.
                    if (failed is { Origin: PlaybackEventOrigin.Current } && _network is { } failedStream)
                        LastPlaybackError = failedStream.Refusal ?? NetworkPolicy.DescribeFailure(failed.ErrorCode);
                    if (Snapshot.Source?.StartsWith(
                            "Blu-ray disc",
                            StringComparison.OrdinalIgnoreCase) == true)
                    {
                        var metadataTitle = _library.GetProperty(
                            _context,
                            "metadata/by-key/Title");

                        if (!string.IsNullOrWhiteSpace(metadataTitle))
                            playbackTitle = metadataTitle.Trim();
                    }

                    _paused = string.Equals(pause, "yes", StringComparison.OrdinalIgnoreCase);
                    var state = Snapshot.State;
                    if (!string.IsNullOrWhiteSpace(Snapshot.Source))
                    {
                        if (failed is not null)
                        {
                            state = PlaybackState.Faulted;
                        }
                        else if (Snapshot.State == PlaybackState.Faulted && childStart < 0 && !fileLoaded)
                        {
                            // Preserve the failure across idle polls. Only a new open, item or Stop ends it.
                            state = PlaybackState.Faulted;
                        }
                        else if (Snapshot.State == PlaybackState.Stopped && !_requests.HasRequest)
                        {
                            // libmpv needs a moment to become idle after a stop.
                            state = PlaybackState.Stopped;
                        }
                        else if ((Snapshot.State == PlaybackState.Loading || childStart >= 0) && !fileLoaded)
                        {
                            // Do not report Playing until mpv has completed the final file/title load.
                            state = PlaybackState.Loading;
                        }
                        else
                        {
                            state = string.Equals(idle, "yes", StringComparison.OrdinalIgnoreCase)
                                ? PlaybackState.Stopped
                                : _paused ? PlaybackState.Paused : PlaybackState.Playing;
                        }
                    }

                    if (_network is not null)
                        (state, position, duration) = UpdateNetworkStream(_context, state, position, duration);

                    // A provider result counts only after everything libmpv reported up to now, so
                    // an error or a lost history during the check still prevents a confirmation.
                    foreach (var item in diagnosticEvents) _bluRayObserver.OnEvent(item);
                    if (providerResult is { } result) _bluRayObserver.OnProviderCheck(result.LoadId, result.IsLibMmbd);
                    providerResult = null;
                    if (_bluRayObserver.Current.DiscKey is not null)
                    {
                        _bluRayObserver.OnSample(new BluRayPlaybackSample(
                            Stopwatch.GetElapsedTime(0),
                            position,
                            state == PlaybackState.Playing,
                            IsYes(_library.GetProperty(_context, "seeking")),
                            IsYes(_library.GetProperty(_context, "paused-for-cache"))));
                        if (_bluRayObserver.NeedsProviderCheck || _bluRayObserver.NeedsConfirmationCheck)
                            providerCheckLoad = _bluRayObserver.Current.LoadId;
                    }

                    var next = Snapshot with
                    {
                        State = state,
                        Source = playbackSource,
                        Title = playbackTitle,
                        Position = position,
                        Duration = duration,
                        IsMuted = string.Equals(mute, "yes", StringComparison.OrdinalIgnoreCase),
                        DisplayAspect = DisplayAspect.Read(_library, _context),
                        BluRayRuntime = _bluRayObserver.Current
                    };

                    if (next with { Network = _network?.State } != Snapshot) SetSnapshot(next);

                    if (fileLoaded) _decodingReport = DecodingReportDelay;
                    if (_decodingReport > 0 && state == PlaybackState.Playing && --_decodingReport == 0)
                        decoding = _library.GetProperty(_context, "hwdec-current");

                    if (fileLoaded && _bluRayVerificationPending)
                    {
                        // Consume the pending verification only for the load it belongs to;
                        // a superseding load (different source) discards it silently.
                        var verify = string.Equals(Snapshot.Source, _bluRayVerificationSource, StringComparison.Ordinal);
                        _bluRayVerificationPending = false;
                        _bluRayVerificationSource = null;
                        if (verify)
                            await VerifyLoadedBluRayTitleAsync(_context, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    await logger.WarningAsync($"Playback polling failed: {ex.Message}", cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }

                foreach (var item in diagnosticEvents)
                {
                    var message = $"mpv[{item.Prefix}/{item.Level}] {_networkRedactor.Redact(item.Message)}";
                    var logOrigin = item.Kind == "log" ? DescribeOrigin(item, false) : string.Empty;
                    if (item.Level is "error" or "fatal")
                    {
                        // A request that started while these lines are written makes them earlier.
                        var superseded = endedRequests != Interlocked.Read(ref _endedRequests);
                        await logger.ErrorAsync(message + DescribeOrigin(item, superseded), cancellationToken: cancellationToken).ConfigureAwait(false);
                    }
                    else if (item.Level is "warn" or "warning")
                        await logger.WarningAsync(message + logOrigin, cancellationToken).ConfigureAwait(false);
                    else
                        await logger.InfoAsync(message + logOrigin, cancellationToken).ConfigureAwait(false);
                }

                if (!string.IsNullOrEmpty(decoding)) // empty without a video track
                    await logger.InfoAsync($"Video decoding: {(decoding == "no" ? "software" : $"hardware ({decoding})")}.", cancellationToken).ConfigureAwait(false);
                if (providerCheckLoad is long loadId)
                    providerResult = (loadId, await CheckLoadedProviderAsync(loadId, cancellationToken).ConfigureAwait(false));
                await LogBluRayRuntimeAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Applies what is known about the current network stream to one poll: the loading deadline,
    /// buffering, the proven length and the end. libmpv has no reliable load timeout for these
    /// streams, and with keep-open it reports an ended stream as an ordinary pause.
    /// </summary>
    private (PlaybackState State, TimeSpan Position, TimeSpan Duration) UpdateNetworkStream(
        nint context, PlaybackState state, TimeSpan position, TimeSpan duration)
    {
        var stream = _network!;
        if (state == PlaybackState.Loading)
        {
            if (Stopwatch.GetElapsedTime(stream.Started) < NetworkLoadLimit) return (state, TimeSpan.Zero, TimeSpan.Zero);
            EndNetworkStream(context, stream, NetworkStreamEnding.None);
            LastPlaybackError = NetworkPolicy.LoadTimedOut(NetworkLoadLimit);
            return (PlaybackState.Faulted, TimeSpan.Zero, TimeSpan.Zero);
        }

        if (state is not (PlaybackState.Playing or PlaybackState.Paused)) return (state, TimeSpan.Zero, TimeSpan.Zero);

        stream.Timeline.Observe(new NetworkSample(
            duration.TotalSeconds,
            ParseDouble(_library.GetProperty(context, "demuxer-cache-time")),
            // A node property; its string form is JSON.
            _library.GetProperty(context, "demuxer-cache-state")?.Contains("\"eof\":true", StringComparison.Ordinal) == true,
            string.Equals(_library.GetProperty(context, "file-format"), "hls", StringComparison.OrdinalIgnoreCase)));
        var isFixed = stream.Timeline.IsFixed;

        if (IsYes(_library.GetProperty(context, "eof-reached")) && IsLastEntry(context))
        {
            EndNetworkStream(context, stream, !isFixed ? NetworkStreamEnding.Ended
                : stream.Timeline.ReachedEnd(position.TotalSeconds, duration.TotalSeconds) ? NetworkStreamEnding.Finished
                : NetworkStreamEnding.EndedEarly);
            return (PlaybackState.Stopped, TimeSpan.Zero, TimeSpan.Zero);
        }

        var speed = ParseDouble(_library.GetProperty(context, "speed"));
        stream.State = stream.State with
        {
            IsBuffering = IsYes(_library.GetProperty(context, "paused-for-cache")),
            IsSeeking = IsYes(_library.GetProperty(context, "seeking")),
            HasFixedDuration = isFixed,
            CanSeek = isFixed && IsYes(_library.GetProperty(context, "seekable")),
            PlaybackSpeed = speed > 0 ? speed : 1
        };
        return (state, position, isFixed ? duration : TimeSpan.Zero);
    }

    // Between two playlist entries the engine can report the end of the first one for a moment.
    private bool IsLastEntry(nint context) =>
        !_requests.IsPlaylist ||
        ParseInt(_library.GetProperty(context, "playlist-playing-pos"), -1) == ParseInt(_library.GetProperty(context, "playlist/count")) - 1;

    // The outcome still belongs to the request that opened the stream.
    private void EndNetworkStream(nint context, NetworkLoad stream, NetworkStreamEnding ending)
    {
        _library.Command(context, "stop");
        EndPlaybackRequest(preserveOutcome: true);
        ClearNetworkPause(context);
        _paused = false;
        stream.State = new NetworkStreamState(stream.State.Entry) { Ending = ending };
        _network = stream;
    }

    private void LeaveNetworkEntry()
    {
        if (_network is null) return;
        _network = null;
        _clearPause = true;
    }

    // Only an error proven to belong to the current request explains its failure. libmpv's report
    // that log messages were dropped is never one.
    private static bool IsCause(MpvDiagnosticEvent item) =>
        item is { Level: "error" or "fatal", Origin: PlaybackEventOrigin.Current } && !BluRayRuntimeObserver.IsHistoryLoss(item);

    // Tells a reader of the log which error lines are not confirmed causes of the current request.
    private static string DescribeOrigin(MpvDiagnosticEvent item, bool superseded) =>
        BluRayRuntimeObserver.IsHistoryLoss(item) ? " [log messages were lost, not a playback error]"
        : superseded || item.Origin == PlaybackEventOrigin.Earlier ? " [not from the current request]"
        : item.Origin == PlaybackEventOrigin.Unknown ? " [unattributed: may belong to another request]"
        : string.Empty;

    // The first insert id comes from an owned REDIRECT. Match the inserted slice in
    // the native playlist instead of assuming IDs are consecutive or trusting the next start.
    // The service is the only playlist writer and holds the playback gate here.
    private IEnumerable<long> ReadInsertedEntries(long first, int length)
    {
        var count = ParseInt(_library.GetProperty(_context, "playlist/count"));
        if (count < length) return [];
        var ids = new List<long>();
        for (int i = 0; i < count; i++)
        {
            if (!long.TryParse(_library.GetProperty(_context, $"playlist/{i}/id"), out var id) || id <= 0)
                return [];
            if (id == first || ids.Count > 0) ids.Add(id);
            if (ids.Count == length) return ids;
        }
        return [];
    }

    // Identifies the loaded AACS provider outside the gate (it lists modules and hashes a small
    // file). The next poll applies the result, and only if the same load is still current.
    private async Task<bool> CheckLoadedProviderAsync(long loadId, CancellationToken cancellationToken)
    {
        var module = _loadedProvider();
        await logger.InfoAsync($"Blu-ray runtime provider check (load {loadId}): {module.Detail}.", cancellationToken).ConfigureAwait(false);
        return module.IsLibMmbd;
    }

    private async Task LogBluRayRuntimeAsync(CancellationToken cancellationToken)
    {
        var observation = Snapshot.BluRayRuntime;
        if (observation == _loggedBluRayRuntime) return;
        _loggedBluRayRuntime = observation;
        var meaning = observation.State switch
        {
            BluRayRuntimeState.ProviderLoaded => "LibMMBD is loaded for this load; clean playback is not confirmed yet",
            BluRayRuntimeState.PlaybackConfirmed =>
                $"LibMMBD is loaded and {BluRayRuntimeObserver.ConfirmationThreshold.TotalSeconds:0} s of clean playback were observed; this disc and session only",
            BluRayRuntimeState.LoadFailed => "the disc did not load",
            BluRayRuntimeState.PlaybackErrors => "the playback engine reported errors for this load",
            _ => null
        };
        if (meaning is not null)
            await logger.InfoAsync($"Blu-ray runtime observation (load {observation.LoadId}): {observation.State}; {meaning}.", cancellationToken).ConfigureAwait(false);
        if (observation.EvidenceIncomplete)
            await logger.InfoAsync(
                $"Blu-ray runtime observation (load {observation.LoadId}): evidence is incomplete because libmpv events or messages were lost or could not be attributed to this load. " +
                (observation.State == BluRayRuntimeState.PlaybackConfirmed
                    ? "The earlier confirmation stands, but later playback is not covered."
                    : "This load will not be confirmed; a new load can be.") +
                " The available evidence cannot establish the cause.", cancellationToken).ConfigureAwait(false);
    }

    // Values present before Parallax touched them (for example a user-supplied libaacs), so a
    // later refresh that finds no usable provider restores them instead of clearing them.
    private readonly string? _originalLibAacsPath = Environment.GetEnvironmentVariable("LIBAACS_PATH");
    private readonly string? _originalLibBdPlusPath = Environment.GetEnvironmentVariable("LIBBDPLUS_PATH");
    private LibMmbdProviderReport? _providerReport;

    private void ConfigureDiscDecryptionProvider()
    {
        if (_providerReport is null)
            RefreshDiscDecryptionProvider();
    }

    /// <summary>
    /// Re-inspects the LibMMBD provider from static file evidence (never loading it or running
    /// MakeMKV) and points libbluray at it only when it passes every static check. Called at the
    /// start of each Blu-ray open so a provider installed, changed or removed while Parallax runs
    /// is recognized without a restart; never called during ordinary playback.
    /// </summary>
    private void RefreshDiscDecryptionProvider()
    {
        var report = LibMmbdProviderInspector.Inspect(LibMmbdDiscoveryOptions.FromEnvironment());
        // Unchanged rule: only a usable installed provider is offered through the variables.
        var usable = report.InstalledProviderUsable;
        Environment.SetEnvironmentVariable("LIBAACS_PATH", usable ? report.ProviderPath : _originalLibAacsPath, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("LIBBDPLUS_PATH", usable ? report.ProviderPath : _originalLibBdPlusPath, EnvironmentVariableTarget.Process);
        _providerReport = report;
        _discDecryptionProvider = report.State == LibMmbdProviderState.Missing
            ? "plain libaacs/libbdplus fallback (no MakeMKV LibMMBD provider found)"
            : report.Summary;
    }

    /// <summary>True only when a statically valid provider is staged beside this build
    /// (development staging). An installed provider that is not staged is not available.</summary>
    public bool IsMakeMkvLibMmbdAvailable()
    {
        ConfigureDiscDecryptionProvider();
        return _providerReport?.IsStaged == true;
    }

    public string DiscDecryptionProvider
    {
        get
        {
            ConfigureDiscDecryptionProvider();
            return _discDecryptionProvider ?? "plain libaacs/libbdplus fallback";
        }
    }

    private async Task LogNativeDiscLibrariesAsync(CancellationToken cancellationToken)
    {
        var baseDirectory = AppContext.BaseDirectory;
        foreach (var file in new[] { "libaacs.dll", "libbdplus.dll", "libdvdcss-2.dll" })
        {
            var path = Path.Combine(baseDirectory, file);
            await logger.InfoAsync($"Native library file {file}: {(File.Exists(path) ? $"present at {path} (file check only)" : "not present in output directory")}", cancellationToken)
                .ConfigureAwait(false);
        }

        var keyDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "aacs", "KEYDB.cfg");
        await logger.InfoAsync($"AACS key database: {(File.Exists(keyDb) ? keyDb : "not present")}", cancellationToken)
            .ConfigureAwait(false);
        await logger.InfoAsync($"Disc decryption provider: {DiscDecryptionProvider}", cancellationToken)
            .ConfigureAwait(false);
    }


    private static string CleanDiscTitle(string displayName, string driveRoot, string fallback = "Blu-ray Disc")
    {
        var title = displayName.Replace(driveRoot, string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(title) ? fallback : title.Replace('_', ' ');
    }

    private static int ParseInt(string? value, int fallback = 0) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : fallback;

    private static double ParseDouble(string? value, double fallback = 0) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && double.IsFinite(result)
            ? result
            : fallback;

    private static string? BuildVideoDetails(int width, int height, double fps, string? gamma)
    {
        var parts = new List<string>();
        if (width > 0 && height > 0)
            parts.Add($"{width}×{height}");
        if (fps > 0)
            parts.Add($"{fps:0.###} fps");

        if (!string.IsNullOrWhiteSpace(gamma))
        {
            if (gamma.Contains("pq", StringComparison.OrdinalIgnoreCase))
                parts.Add("HDR (PQ)");
            else if (gamma.Contains("hlg", StringComparison.OrdinalIgnoreCase))
                parts.Add("HDR (HLG)");
        }

        return parts.Count == 0 ? null : string.Join(" • ", parts);
    }

    private static bool IsYes(string? value) =>
        string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase) || value == "1" ||
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static TimeSpan ParseSeconds(string? value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds < 0)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Ends the current libmpv request together with its cause of failure; called under _gate
    /// before every new request and on stop. Later events of that request are Earlier, also when
    /// libmpv refuses the new one.
    /// </summary>
    private void EndPlaybackRequest(bool preserveOutcome = false)
    {
        _requests.EndRequest();
        LeaveNetworkEntry();
        var generation = Interlocked.Increment(ref _endedRequests);
        // A verification failure terminates native playback, but its explanation still
        // belongs to the title that initiated it, not to a new presentation request.
        if (!preserveOutcome) Interlocked.Exchange(ref _outcomeId, generation);
        LastPlaybackError = null;
    }

    private async Task StopInternalPlaybackAsync(CancellationToken cancellationToken)
    {
        if (!IsInitialized) return;
        await WithInitializedContextAsync(context =>
        {
            try { _library.Command(context, "stop"); } catch { }
            EndPlaybackRequest();
            ClearNetworkPause(context);
            _paused = false;
            _bluRayObserver.Reset();
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task StopDvdHostIfActiveAsync(CancellationToken cancellationToken)
    {
        // Release routing first: the poll loop stops querying the host before it is torn
        // down, and any in-flight failure belongs to a superseded generation.
        EndDvdHostRouting();
        if (_dvdHost is not null)
            await _dvdHost.StopHostAsync(cancellationToken).ConfigureAwait(false);
    }

    private long BeginDvdHostGeneration()
    {
        lock (_dvdHostSync)
        {
            _dvdHostGeneration++;
            _minimumDvdSessionId = (_dvdHost?.SessionId ?? 0) + 1;
            LastPlaybackError = null; // a failure of the replaced host is not this one's cause
            _usingDvdHost = true;
            return _dvdHostGeneration;
        }
    }

    private void EndDvdHostRouting()
    {
        lock (_dvdHostSync)
        {
            _dvdHostGeneration++;
            _usingDvdHost = false;
            _dvdHostReconciliationPending = false;
        }
    }

    /// <summary>
    /// Called when a DVD open fails. If this call had already claimed DVD routing, nothing
    /// may keep playing outside the service's control, so routing is released and any host
    /// (a previous one the start did not reach, or a partially started one) is stopped.
    /// If the failure happened before the claim, the existing playback is left untouched.
    /// </summary>
    private async Task AbandonDvdHostGenerationAsync(long generation, Exception cause)
    {
        if (generation < 0) return;

        bool owned;
        lock (_dvdHostSync)
        {
            owned = generation == _dvdHostGeneration;
            if (owned)
            {
                _dvdHostGeneration++;
                _usingDvdHost = false;
                _dvdHostReconciliationPending = false;
            }
        }

        if (!owned || _dvdHost is null) return;

        try
        {
            await _dvdHost.StopHostAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception cleanupEx) when (cleanupEx is AggregateException or TimeoutException)
        {
            await logger.ErrorAsync(
                $"DVD playback could not be started ({cause.GetType().Name}: {cause.Message}) and the DVD host could not be stopped cleanly.",
                cleanupEx,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    private bool IsCurrentDvdHost(long generation, DvdPlaybackHostClient host, long sessionId) =>
        generation == Volatile.Read(ref _dvdHostGeneration) &&
        sessionId >= Volatile.Read(ref _minimumDvdSessionId) &&
        ReferenceEquals(_dvdHost, host) &&
        !host.IsTransitioning &&
        host.SessionId == sessionId;

    private async Task PollDvdHostAsync(CancellationToken cancellationToken)
    {
        var generation = Volatile.Read(ref _dvdHostGeneration);
        var host = _dvdHost;
        if (host is null) return;

        // A host being started, replaced, or stopped is not polled. A newly launched host
        // can be alive while its named pipe and libmpv context are still coming online;
        // keep the UI in Loading rather than falsely reporting a crash during that window.
        var status = host.GetStatus();
        if (host.IsTransitioning || status.Phase is DvdHostPhase.None or DvdHostPhase.Starting)
            return;

        // A session that predates the current routing claim is being replaced; it is
        // neither polled for state nor allowed to fault the new generation.
        if (!IsCurrentDvdHost(generation, host, status.SessionId))
            return;

        if (status.Phase == DvdHostPhase.Connected)
        {
            try
            {
                var hostSnapshot = await host.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
                if (!IsCurrentDvdHost(generation, host, status.SessionId))
                    return;

                if (_dvdHostReconciliationPending &&
                    hostSnapshot.State is PlaybackState.Playing or PlaybackState.Paused &&
                    hostSnapshot.Duration > TimeSpan.Zero)
                {
                    await ReconcileDvdHostTitleAsync(hostSnapshot, cancellationToken).ConfigureAwait(false);
                }

                var presentedSnapshot = ApplyDvdHostPresentation(hostSnapshot);
                lock (_dvdHostSync)
                {
                    if (generation == _dvdHostGeneration && presentedSnapshot != Snapshot)
                        SetSnapshot(presentedSnapshot);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!IsCurrentDvdHost(generation, host, status.SessionId))
            {
                await logger.InfoAsync(
                    $"Ignored a polling failure from superseded DVD host session {status.SessionId}: {ex.GetType().Name}: {ex.Message}",
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await FaultDvdHostAsync(generation, host, status.SessionId, ex.Message, "The isolated DVD playback host stopped responding.", ex, cancellationToken)
                    .ConfigureAwait(false);
            }

            return;
        }

        var exitCode = status.ExitCode;
        var message = status.Phase == DvdHostPhase.Exited
            ? exitCode is int code
                ? $"The isolated DVD playback host exited with code 0x{unchecked((uint)code):X8}."
                : "The isolated DVD playback host exited unexpectedly."
            : $"The isolated DVD playback host stopped responding ({status.Reason ?? "connection lost"}).";
        await FaultDvdHostAsync(generation, host, status.SessionId, message, message, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Faults playback for <paramref name="sessionId"/> only if it is still the routed host
    /// of <paramref name="generation"/>, then reaps that session so a hung or broken host
    /// cannot keep running uncontrolled. A replacement session is never touched.
    /// </summary>
    private async Task FaultDvdHostAsync(
        long generation,
        DvdPlaybackHostClient host,
        long sessionId,
        string playbackError,
        string logMessage,
        Exception? exception,
        CancellationToken cancellationToken)
    {
        bool faulted;
        lock (_dvdHostSync)
        {
            faulted = IsCurrentDvdHost(generation, host, sessionId);
            if (faulted)
            {
                LastPlaybackError = playbackError;
                _dvdHostReconciliationPending = false;
                _usingDvdHost = false;
                _dvdHostGeneration++;
                SetSnapshot(Snapshot with { State = PlaybackState.Faulted });
            }
        }

        if (!faulted)
        {
            await logger.InfoAsync(
                $"Ignored a failure from superseded DVD host session {sessionId}: {playbackError}",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await logger.ErrorAsync(logMessage, exception, cancellationToken).ConfigureAwait(false);

        try
        {
            await host.StopSessionAsync(sessionId, "faulted during playback polling").ConfigureAwait(false);
        }
        catch (Exception cleanupEx) when (cleanupEx is AggregateException or TimeoutException)
        {
            await logger.ErrorAsync(
                $"Faulted DVD host session {sessionId} could not be stopped cleanly.",
                cleanupEx,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Test seam: provides the video surface handle and starts the playback poll loop
    /// without loading libmpv, so DVD host routing can be exercised against a stub host.
    /// </summary>
    internal void StartPollingForTesting(nint videoWindowHandle)
    {
        _videoWindowHandle = videoWindowHandle;
        _dvdHost ??= _dvdHostFactory(logger);
        _pollTask ??= PollPlaybackAsync(_pollCancellation.Token);
    }

    // These controls cannot submit or end a request. A refusal still reaches the caller,
    // but only playback events should end an already playing/paused file in this case.
    private Task RunPlayerCommandAsync(Action<nint> action, CancellationToken cancellationToken) =>
        WithInitializedContextAsync(action, cancellationToken, playerCommand: true);

    /// <summary>The engine file for the DVD processes: the loaded one, so that every process uses the same.</summary>
    private string SharedEnginePath => _library.LoadedPath ?? _enginePath ?? string.Empty;

    // DVDs play in their own process. Without an engine it could only fail with a less useful message.
    private void RequireEngineForDvd()
    {
        if (_videoWindowHandle == nint.Zero && _engineError is { } reason) throw new PlaybackEngineUnavailableException(reason);
    }

    // The DVD host checks the engine file again and reports a refusal only in its own words. If the file
    // changed since it was loaded here, that is the reason to show.
    private async Task ThrowIfEngineChangedAsync(Exception failure)
    {
        if (failure is OperationCanceledException or OpticalTitleUnavailableException || _library.LoadedPath is not { } path) return;
        if (await CheckEngineAsync(path, CancellationToken.None).ConfigureAwait(false) is { } reason)
            throw new PlaybackEngineUnavailableException(reason, failure);
    }

    private async Task WithInitializedContextAsync(Action<nint> action, CancellationToken cancellationToken, bool playerCommand = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsInitialized) throw _engineError is { } reason ? new PlaybackEngineUnavailableException(reason) : new InvalidOperationException("libmpv is not initialized yet.");
            action(_context);
        }
        catch (Exception ex)
        {
            if (!playerCommand || ex is not InvalidOperationException || !IsInitialized ||
                Snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused))
                SetSnapshot(Snapshot with { State = PlaybackState.Faulted });
            await logger.ErrorAsync("libmpv operation failed.", ex, cancellationToken).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void SetSnapshot(PlaybackSnapshot snapshot)
    {
        snapshot = snapshot with
        {
            RequestId = Interlocked.Read(ref _outcomeId),
            Network = _network?.State,
            FailureDetail = snapshot.State is PlaybackState.Stopped or PlaybackState.Faulted ? LastPlaybackError : null,
            // A source that is still loading has no picture yet; the previous one must not lend it a shape.
            DisplayAspect = snapshot.State is PlaybackState.Playing or PlaybackState.Paused ? snapshot.DisplayAspect : 0
        };
        Snapshot = snapshot;
        StateChanged?.Invoke(this, new PlaybackStateChangedEventArgs(snapshot));
    }

    private void DestroyEngine()
    {
        _library.TerminateDestroy(_context);
        _context = nint.Zero;
        // The guard thread has left libmpv only when it ends. The library is unloaded after this.
        _networkGuard?.Join(TimeSpan.FromSeconds(5));
        _networkGuard = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _pollCancellation.Cancel();
        if (_dvdHost is not null)
        {
            EndDvdHostRouting();
            try
            {
                await _dvdHost.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AggregateException or TimeoutException)
            {
                await logger.ErrorAsync("The isolated DVD playback host could not be stopped cleanly during shutdown.", ex, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            _dvdHost = null;
        }

        if (_pollTask is not null)
        {
            try { await _pollTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_context != nint.Zero)
            {
                // Stop audio/video immediately before destroying the client.
                // mpv_terminate_destroy is still the authoritative cleanup step.
                try { _library.Command(_context, "stop"); }
                catch { /* Destruction below must proceed even if stop fails. */ }

                DestroyEngine();
            }
            _library.Dispose();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
            _pollCancellation.Dispose();
        }
    }
}
