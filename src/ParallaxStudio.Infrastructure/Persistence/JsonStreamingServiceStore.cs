using System.Text.Json;
using ParallaxStudio.Core;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

namespace ParallaxStudio.Infrastructure.Persistence;

public sealed class JsonStreamingServiceStore : IStreamingServiceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly IAppLogger _logger;
    private readonly AtomicJsonFile<List<StreamingServiceEntry>> _store;
    private readonly AtomicJsonFile<List<PreservedServiceProfile>> _preservedStore;

    public JsonStreamingServiceStore(AppPaths paths, IAppLogger logger)
    {
        _paths = paths;
        _logger = logger;
        paths.EnsureCreated();
        _store = new AtomicJsonFile<List<StreamingServiceEntry>>(paths.ServicesFile, logger);
        _preservedStore = new AtomicJsonFile<List<PreservedServiceProfile>>(paths.PreservedServicesFile, logger);
    }

    public async Task<IReadOnlyList<StreamingServiceEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.ServicesFile)) return [];

        List<StreamingServiceEntry> raw;
        try
        {
            await using var stream = new FileStream(
                _paths.ServicesFile,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            raw = await JsonSerializer.DeserializeAsync<List<StreamingServiceEntry>>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new IOException("services.json did not contain a valid service list.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            await _logger.ErrorAsync("Could not read services.json; existing file was left untouched.", ex, cancellationToken)
                .ConfigureAwait(false);
            throw new IOException("Could not read services.json. Existing service links were not overwritten.", ex);
        }

        var valid = new List<StreamingServiceEntry>(raw.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in raw)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name)) continue;
            if (!StreamingServiceUrl.TryCreate(item.Url, item.AllowHttpForLocal, out var uri, out _)) continue;

            string safeId;
            try { safeId = StreamingServiceUrl.SanitizeProfileId(item.Id); }
            catch (ArgumentException) { continue; }

            if (!seen.Add(safeId)) continue;

            valid.Add(new StreamingServiceEntry
            {
                Id = safeId,
                Name = item.Name.Trim(),
                Url = uri!.AbsoluteUri,
                AllowHttpForLocal = item.AllowHttpForLocal
            });
        }

        return valid;
    }

    public Task SaveAsync(IReadOnlyList<StreamingServiceEntry> services, CancellationToken cancellationToken = default)
    {
        var normalized = new List<StreamingServiceEntry>(services.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in services)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name))
                throw new ArgumentException("Each streaming service must have a name.", nameof(services));
            if (!StreamingServiceUrl.TryCreate(item.Url, item.AllowHttpForLocal, out var uri, out var problem))
                throw new ArgumentException(problem, nameof(services));

            var safeId = StreamingServiceUrl.SanitizeProfileId(item.Id);
            if (!seen.Add(safeId))
                throw new ArgumentException($"Duplicate streaming service id '{safeId}'.", nameof(services));

            normalized.Add(new StreamingServiceEntry
            {
                Id = safeId,
                Name = item.Name.Trim(),
                Url = uri!.AbsoluteUri,
                AllowHttpForLocal = item.AllowHttpForLocal
            });
        }

        return _store.SaveAsync(normalized, cancellationToken);
    }

    public string GetProfileDirectory(string serviceId)
    {
        var safeId = StreamingServiceUrl.SanitizeProfileId(serviceId);
        var rootFull = Path.GetFullPath(_paths.ServiceProfiles);
        var targetFull = Path.GetFullPath(Path.Combine(rootFull, safeId));
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;

        if (!targetFull.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Resolved profile directory escapes the service profiles root.");

        return targetFull;
    }

    public bool HasProfileData(string serviceId)
    {
        var dir = GetProfileDirectory(serviceId);
        return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any();
    }

    public async Task DeleteProfileDataAsync(string serviceId, CancellationToken cancellationToken = default)
    {
        var safeId = StreamingServiceUrl.SanitizeProfileId(serviceId);
        var dir = GetProfileDirectory(safeId);
        if (Directory.Exists(dir))
        {
            // WebView2 releases profile file handles shortly after disposal; retry briefly before failing.
            Exception? lastError = null;
            var deleted = false;
            for (var attempt = 0; attempt < 6; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    Directory.Delete(dir, recursive: true);
                    deleted = true;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    lastError = ex;
                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }
            }

            if (!deleted)
            {
                throw new IOException("Could not delete all browser profile files because they are still in use. Close the service and try again.", lastError);
            }

            await _logger.InfoAsync($"Deleted browser profile data for service '{safeId}'.").ConfigureAwait(false);
        }

        await RemovePreservedMetadataAsync(safeId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PreservedServiceProfile>> ListPreservedProfilesAsync(
        IReadOnlyCollection<string> activeServiceIds,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_paths.ServiceProfiles)) return [];

        var active = new HashSet<string>(activeServiceIds, StringComparer.OrdinalIgnoreCase);
        var metadata = new Dictionary<string, PreservedServiceProfile>(StringComparer.OrdinalIgnoreCase);

        if (File.Exists(_paths.PreservedServicesFile))
        {
            try
            {
                var saved = await _preservedStore.LoadAsync(cancellationToken).ConfigureAwait(false);
                foreach (var entry in saved)
                {
                    if (entry is null) continue;
                    try
                    {
                        var safeId = StreamingServiceUrl.SanitizeProfileId(entry.Id);
                        metadata[safeId] = entry;
                    }
                    catch (ArgumentException) { }
                }
            }
            catch { }
        }

        var results = new List<PreservedServiceProfile>();
        foreach (var dirPath in Directory.EnumerateDirectories(_paths.ServiceProfiles))
        {
            var folderName = Path.GetFileName(dirPath);
            string safeId;
            try { safeId = StreamingServiceUrl.SanitizeProfileId(folderName); }
            catch (ArgumentException) { continue; }

            if (active.Contains(safeId)) continue;
            if (!Directory.EnumerateFileSystemEntries(dirPath).Any()) continue;

            if (metadata.TryGetValue(safeId, out var known) && known.CanRestore)
            {
                results.Add(new PreservedServiceProfile
                {
                    Id = safeId,
                    Name = known.Name.Trim(),
                    Url = known.Url,
                    AllowHttpForLocal = known.AllowHttpForLocal,
                    PreservedUtc = known.PreservedUtc
                });
            }
            else
            {
                results.Add(new PreservedServiceProfile { Id = safeId });
            }
        }

        results.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    public async Task RecordPreservedProfileAsync(StreamingServiceEntry entry, CancellationToken cancellationToken = default)
    {
        var safeId = StreamingServiceUrl.SanitizeProfileId(entry.Id);
        var list = File.Exists(_paths.PreservedServicesFile)
            ? await _preservedStore.LoadAsync(cancellationToken).ConfigureAwait(false)
            : [];
        list.RemoveAll(p => string.Equals(p.Id, safeId, StringComparison.OrdinalIgnoreCase));
        list.Add(new PreservedServiceProfile
        {
            Id = safeId,
            Name = entry.Name.Trim(),
            Url = entry.Url,
            AllowHttpForLocal = entry.AllowHttpForLocal,
            PreservedUtc = DateTimeOffset.UtcNow
        });
        await _preservedStore.SaveAsync(list, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemovePreservedMetadataAsync(string serviceId, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.PreservedServicesFile)) return;
        var safeId = StreamingServiceUrl.SanitizeProfileId(serviceId);
        var list = await _preservedStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (list.RemoveAll(p => string.Equals(p.Id, safeId, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            await _preservedStore.SaveAsync(list, cancellationToken).ConfigureAwait(false);
        }
    }
}
