using System.ComponentModel;
using System.Diagnostics;

namespace ParallaxStudio.Infrastructure.Discs;

/// <param name="IsLibMmbd">The loaded module's own file passes the static LibMMBD checks.</param>
/// <param name="Detail">What was found, for the log.</param>
internal sealed record LoadedProviderModule(bool IsLibMmbd, string Detail);

/// <summary>
/// Looks for the AACS provider that is already loaded in this process and identifies it by its
/// file content, not by its name: standard libaacs uses the same libaacs.dll name. Read-only:
/// it lists modules and reads files, and never loads, frees or calls a library.
/// </summary>
internal static class LoadedProviderProbe
{
    private static readonly string[] LibMmbdNames = ["libmmbd64.dll", "libmmbd.dll"];

    public static LoadedProviderModule Inspect()
    {
        try
        {
            return Identify(ListModulePaths());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return new LoadedProviderModule(false, $"the loaded modules could not be listed ({ex.GetType().Name})");
        }
    }

    internal static IReadOnlyList<string> ListModulePaths()
    {
        using var process = Process.GetCurrentProcess();
        return [.. process.Modules.Cast<ProcessModule>().Select(module => module.FileName).Where(path => !string.IsNullOrEmpty(path))];
    }

    internal static LoadedProviderModule Identify(IEnumerable<string> modulePaths)
    {
        var paths = modulePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // libbluray resolves AACS from libaacs.dll. Any loaded libaacs.dll that is not LibMMBD
        // makes the identification fail, even if a LibMMBD file is loaded as well.
        var candidates = paths.Where(path => string.Equals(Path.GetFileName(path), "libaacs.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0)
            candidates = paths.Where(path => LibMmbdNames.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0)
            return new LoadedProviderModule(false, "no AACS provider module is loaded");

        foreach (var candidate in candidates)
        {
            var problems = LibMmbdProviderInspector.ValidateProviderImage(candidate);
            if (problems.Count > 0)
                return new LoadedProviderModule(false, $"the loaded module is not a verified LibMMBD ({candidate}): {string.Join("; ", problems)}");
        }

        return new LoadedProviderModule(true, $"LibMMBD loaded from {candidates[0]} (SHA-256 {LibMmbdProviderInspector.ShortHash(candidates[0])})");
    }
}
