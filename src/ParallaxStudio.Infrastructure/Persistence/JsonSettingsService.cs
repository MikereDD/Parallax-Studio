using ParallaxStudio.Core.Models;
using ParallaxStudio.Core.Services;

namespace ParallaxStudio.Infrastructure.Persistence;

public sealed class JsonSettingsService : ISettingsService
{
    private readonly AtomicJsonFile<AppSettings> _store;
    private readonly AppPaths _paths;
    private readonly IAppLogger _logger;

    public JsonSettingsService(AppPaths paths, IAppLogger logger)
    {
        _paths = paths;
        _logger = logger;
        paths.EnsureCreated();
        _store = new AtomicJsonFile<AppSettings>(paths.SettingsFile, logger);
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (settings.SchemaVersion < AppSettings.CurrentSchemaVersion)
            await KeepOriginalAsync(settings.SchemaVersion, cancellationToken).ConfigureAwait(false);
        return settings;
    }

    // One untouched copy of the file as the older version left it. Never replaced, never fatal.
    private async Task KeepOriginalAsync(int version, CancellationToken cancellationToken)
    {
        var copy = _paths.SettingsFile + $".schema{version}.bak";
        try
        {
            if (File.Exists(_paths.SettingsFile) && !File.Exists(copy)) File.Copy(_paths.SettingsFile, copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _logger.WarningAsync($"Could not keep a copy of the previous settings: {ex.Message}", cancellationToken).ConfigureAwait(false);
        }
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) =>
        _store.SaveAsync(settings, cancellationToken);
}
