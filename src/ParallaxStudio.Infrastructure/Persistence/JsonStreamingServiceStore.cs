using ParallaxStudio.Core;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

namespace ParallaxStudio.Infrastructure.Persistence;

public sealed class JsonStreamingServiceStore : IStreamingServiceStore
{
    private readonly AppPaths _paths;
    private readonly IAppLogger _logger;
    private readonly AtomicJsonFile<List<StreamingServiceEntry>> _store;

    public JsonStreamingServiceStore(AppPaths paths, IAppLogger logger)
    {
        _paths = paths;
        _logger = logger;
        paths.EnsureCreated();
        _store = new AtomicJsonFile<List<StreamingServiceEntry>>(paths.ServicesFile, logger);
    }

    public async Task<IReadOnlyList<StreamingServiceEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        var raw = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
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
        var dir = GetProfileDirectory(serviceId);
        if (!Directory.Exists(dir)) return;

        // WebView2 releases profile file handles shortly after disposal; retry briefly before failing.
        Exception? lastError = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Directory.Delete(dir, recursive: true);
                await _logger.InfoAsync($"Deleted browser profile data for service '{StreamingServiceUrl.SanitizeProfileId(serviceId)}'.").ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new IOException("Could not delete all browser profile files because they are still in use. Close the service and try again.", lastError);
    }
}
