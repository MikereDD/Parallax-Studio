using ParallaxStudio.Core.Models;

namespace ParallaxStudio.Infrastructure.Discs;

/// <summary>Where provider and backend evidence is looked for.</summary>
/// <param name="ConfiguredProviderPath">Explicit provider path (PARALLAX_STUDIO_LIBMMBD), honored first.</param>
/// <param name="InstalledProviderCandidates">Standard MakeMKV install locations of libmmbd64.dll.</param>
/// <param name="InstalledBackendCandidates">Standard MakeMKV install locations of makemkvcon64.exe.</param>
/// <param name="RuntimeDirectory">The running build's directory, where development builds stage aliases.</param>
public sealed record LibMmbdDiscoveryOptions(
    string? ConfiguredProviderPath,
    IReadOnlyList<string> InstalledProviderCandidates,
    IReadOnlyList<string> InstalledBackendCandidates,
    string RuntimeDirectory)
{
    public const string ProviderEnvironmentVariable = "PARALLAX_STUDIO_LIBMMBD";

    /// <summary>The same provider sources as build.ps1 and earlier releases, plus the
    /// MakeMKV install locations already used for title discovery.</summary>
    public static LibMmbdDiscoveryOptions FromEnvironment()
    {
        var installRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
        }.Where(root => !string.IsNullOrWhiteSpace(root)).Select(root => Path.Combine(root, "MakeMKV")).ToArray();

        return new LibMmbdDiscoveryOptions(
            Environment.GetEnvironmentVariable(ProviderEnvironmentVariable),
            installRoots.Select(root => Path.Combine(root, "libmmbd64.dll")).ToArray(),
            installRoots.Select(root => Path.Combine(root, "makemkvcon64.exe")).ToArray(),
            AppContext.BaseDirectory);
    }
}

/// <summary>
/// Static LibMMBD capability inspection. Reads files as data only: never LoadLibrary, never
/// starts makemkvcon or any MakeMKV binary, never touches a disc.
/// </summary>
public static class LibMmbdProviderInspector
{
    /// <summary>Entry points libbluray resolves from libaacs/libbdplus, plus the LibMMBD
    /// marker export. Their presence is a static compatibility signal only.</summary>
    public static readonly IReadOnlyList<string> RequiredExports =
    [
        "aacs_open2", "aacs_close", "aacs_select_title", "aacs_decrypt_unit", "aacs_get_vid",
        "bdplus_init", "bdplus_free", "bdplus_set_title", "bdplus_fixup",
        "mmbd_open"
    ];

    public const string BackendFileName = "makemkvcon64.exe";

    /// <summary>Files that normally sit beside the backend. Reported as diagnostics only.</summary>
    public static readonly IReadOnlyList<string> SupportingBackendFiles = ["libmakemkv64.dll", "libdriveio64.dll"];

    public static LibMmbdProviderReport Inspect(LibMmbdDiscoveryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var checkedCandidates = new List<string>();
        var diagnostics = new List<string>();
        string? provider = null;

        if (!string.IsNullOrWhiteSpace(options.ConfiguredProviderPath))
        {
            var configured = SafeFullPath(options.ConfiguredProviderPath);
            checkedCandidates.Add($"{LibMmbdDiscoveryOptions.ProviderEnvironmentVariable}={configured}");
            if (File.Exists(configured)) provider = configured;
            else diagnostics.Add($"{LibMmbdDiscoveryOptions.ProviderEnvironmentVariable} points to a file that does not exist: {configured}");
        }

        if (provider is null)
        {
            foreach (var candidate in options.InstalledProviderCandidates.Select(SafeFullPath))
            {
                checkedCandidates.Add(candidate);
                if (!File.Exists(candidate)) continue;
                provider = candidate;
                break;
            }
        }

        var staged = InspectStagedPair(options.RuntimeDirectory, diagnostics);
        if (provider is null && staged is null)
            return new LibMmbdProviderReport(LibMmbdProviderState.Missing, null, null, checkedCandidates,
                ["no libmmbd64.dll candidate exists"], diagnostics);

        var backend = FindBackend(provider, options, diagnostics);
        string[] backendProblems = backend is null ? [$"MakeMKV x64 backend ({BackendFileName}) not found"] : [];
        var installedProblems = provider is null ? [] : ValidateProviderImage(provider);
        installedProblems.AddRange(backendProblems);
        var installedUsable = provider is not null && installedProblems.Count == 0;

        // The staged pair is judged on its own content. libbluray loads those files whatever the
        // installed MakeMKV version is, so a difference is reported but never disqualifies them.
        var differs = staged is not null && provider is not null && !FilesMatch(provider, staged);
        if (differs)
            diagnostics.Add($"the staged provider (SHA-256 {ShortHash(staged!)}) differs from the installed provider (SHA-256 {ShortHash(provider!)}); diagnostic only, not a failure");

        var state = staged is not null
            ? backend is null ? LibMmbdProviderState.PresentButUnusable : LibMmbdProviderState.Staged
            : installedUsable ? LibMmbdProviderState.StaticallyCompatible : LibMmbdProviderState.PresentButUnusable;
        IReadOnlyList<string> problems = state != LibMmbdProviderState.PresentButUnusable ? []
            : staged is not null ? backendProblems
            : installedProblems;

        return new LibMmbdProviderReport(state, provider, backend, checkedCandidates, problems, diagnostics)
        {
            StagedProviderPath = staged,
            StagedDiffersFromInstalled = differs,
            InstalledProviderUsable = installedUsable
        };
    }

    /// <summary>
    /// Structural and export validation of one provider image (PX-B01/PX-B02). The same checks
    /// apply to the installed provider, to each staged alias and to a module found loaded.
    /// </summary>
    internal static List<string> ValidateProviderImage(string path)
    {
        var problems = new List<string>();
        var image = PortableExecutableInspector.Inspect(path);
        if (!image.IsValid)
        {
            problems.Add(image.Problem!);
            return problems;
        }

        if (image.Machine == PortableExecutableInfo.MachineX86)
            problems.Add("x86 (32-bit) DLL; the x64 libmmbd64.dll is required");
        else if (image.Machine != PortableExecutableInfo.MachineX64 || !image.IsPe32Plus)
            problems.Add($"unsupported architecture (machine 0x{image.Machine:x4}); x64 is required");
        if (!image.IsDll)
            problems.Add("not a DLL");
        // A required name counts only when it resolves to a real exported function (PX-B01).
        var missingExports = RequiredExports.Where(name => !image.Exports.Contains(name) && !image.InvalidExports.ContainsKey(name)).ToArray();
        var invalidExports = RequiredExports.Where(name => !image.Exports.Contains(name) && image.InvalidExports.ContainsKey(name))
            .Select(name => $"{name} ({image.InvalidExports[name]})").ToArray();
        if (missingExports.Length > 0)
            problems.Add($"missing required exports: {string.Join(", ", missingExports)}");
        if (invalidExports.Length > 0)
            problems.Add($"required exports without a valid exported function: {string.Join("; ", invalidExports)}");
        return problems;
    }

    /// <summary>
    /// Returns the staged libaacs.dll path when libaacs.dll and libbdplus.dll beside this build
    /// are the same statically valid LibMMBD; otherwise null, with the reason as a diagnostic.
    /// Standard libaacs/libbdplus never qualify: each lacks the other's exports and mmbd_open.
    /// </summary>
    private static string? InspectStagedPair(string runtimeDirectory, List<string> diagnostics)
    {
        var aacs = Path.Combine(runtimeDirectory, "libaacs.dll");
        var bdPlus = Path.Combine(runtimeDirectory, "libbdplus.dll");
        if (!File.Exists(aacs) || !File.Exists(bdPlus))
        {
            diagnostics.Add("this build has no staged libaacs.dll/libbdplus.dll pair");
            return null;
        }

        foreach (var alias in new[] { aacs, bdPlus })
        {
            var problems = ValidateProviderImage(alias);
            if (problems.Count == 0) continue;
            diagnostics.Add($"{Path.GetFileName(alias)} beside this build is not a usable LibMMBD: {string.Join("; ", problems)}");
            return null;
        }

        if (!FilesMatch(aacs, bdPlus))
        {
            diagnostics.Add("libaacs.dll and libbdplus.dll beside this build are different LibMMBD files; a staged pair must be identical");
            return null;
        }

        DescribeStagingMarker(runtimeDirectory, aacs, diagnostics);
        return aacs;
    }

    // The libmmbd.staged marker records where build.ps1 took the provider from. It describes
    // origin, not capability, so a missing or different marker is only a diagnostic.
    private static void DescribeStagingMarker(string runtimeDirectory, string staged, List<string> diagnostics)
    {
        try
        {
            var marker = Path.Combine(runtimeDirectory, "libmmbd.staged");
            if (!File.Exists(marker))
            {
                diagnostics.Add("the staged provider has no libmmbd.staged marker; its origin is not recorded");
                return;
            }

            var recorded = File.ReadLines(marker).Take(16)
                .FirstOrDefault(line => line.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))?["sha256=".Length..].Trim();
            diagnostics.Add(string.Equals(recorded, FullHash(staged), StringComparison.OrdinalIgnoreCase)
                ? "the staged provider matches its libmmbd.staged marker"
                : "the staged provider does not match the SHA-256 in its libmmbd.staged marker; its origin is uncertain");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add($"the libmmbd.staged marker could not be read ({ex.GetType().Name})");
        }
    }

    private static string? FullHash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string ShortHash(string path) => FullHash(path)?[..12] ?? "unavailable";

    private static string? FindBackend(string? provider, LibMmbdDiscoveryOptions options, List<string> diagnostics)
    {
        var providerDirectory = provider is null ? null : Path.GetDirectoryName(provider);
        var candidates = new List<string>();
        if (!string.IsNullOrEmpty(providerDirectory)) candidates.Add(Path.Combine(providerDirectory, BackendFileName));
        candidates.AddRange(options.InstalledBackendCandidates.Select(SafeFullPath));

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(candidate)) continue;
            var image = PortableExecutableInspector.Inspect(candidate);
            // Structural checks only (PX-B02); the backend is never started.
            string? rejection = !image.IsValid ? image.Problem
                : image.Machine != PortableExecutableInfo.MachineX64 || !image.IsPe32Plus ? "not an x64 (PE32+) executable"
                : image.IsDll ? "is a DLL, not an executable"
                : !image.HasValidEntryPoint ? "has no entry point inside executable section data"
                : null;
            if (rejection is not null)
            {
                diagnostics.Add($"backend candidate rejected: {candidate}: {rejection}");
                continue;
            }

            var directory = Path.GetDirectoryName(candidate)!;
            foreach (var supporting in SupportingBackendFiles.Where(name => !File.Exists(Path.Combine(directory, name))))
                diagnostics.Add($"{supporting} not found beside {BackendFileName} (diagnostic only)");
            return candidate;
        }

        if (!string.IsNullOrEmpty(providerDirectory) && File.Exists(Path.Combine(providerDirectory, "makemkvcon.exe")))
            diagnostics.Add("only the 32-bit makemkvcon.exe was found beside the provider");
        return null;
    }

    internal static bool FilesMatch(string left, string right)
    {
        try
        {
            var leftInfo = new FileInfo(left);
            var rightInfo = new FileInfo(right);
            if (!leftInfo.Exists || !rightInfo.Exists || leftInfo.Length != rightInfo.Length) return false;
            using var a = File.OpenRead(left);
            using var b = File.OpenRead(right);
            Span<byte> bufferA = stackalloc byte[16384];
            Span<byte> bufferB = stackalloc byte[16384];
            while (true)
            {
                var readA = a.ReadAtLeast(bufferA, bufferA.Length, throwOnEndOfStream: false);
                var readB = b.ReadAtLeast(bufferB, bufferB.Length, throwOnEndOfStream: false);
                if (readA != readB) return false;
                if (readA == 0) return true;
                if (!bufferA[..readA].SequenceEqual(bufferB[..readB])) return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path.Trim().Trim('"')); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }
}
