using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Discs;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// Static LibMMBD provider inspection (1.0-dev.5.7), independent validation of the staged
/// provider (1.0-dev.5.8) and Blu-ray protection classification.
/// Every provider and backend fixture is a synthetic PE header built by <see cref="SyntheticPe"/>;
/// no MakeMKV binary is copied, loaded or executed, and no physical disc is accessed.
/// </summary>
internal static partial class Program
{
    private static (string Name, Func<Task> Run)[] ProviderInspectionChecks =>
    [
        ("provider: no candidate is Missing and lists every candidate checked", Sync(ProviderMissing)),
        ("provider: configured path to an absent file is diagnosed and falls back", Sync(ProviderConfiguredAbsentFallsBack)),
        ("provider: non-PE file is present but unusable", Sync(ProviderNonPe)),
        ("provider: truncated PE is present but unusable", Sync(ProviderTruncated)),
        ("provider: malformed PE header is present but unusable", Sync(ProviderMalformedHeader)),
        ("provider: x86 DLL is present but unusable", Sync(ProviderX86)),
        ("provider: missing required exports is present but unusable", Sync(ProviderMissingExports)),
        ("provider: executable instead of DLL is present but unusable", Sync(ProviderNotDll)),
        ("provider: missing x64 backend is present but unusable", Sync(ProviderBackendMissing)),
        ("provider: 32-bit backend is not accepted as the x64 backend", Sync(ProviderBackend32Bit)),
        ("provider: backend is found from installed locations, not only beside the DLL", Sync(ProviderBackendFromInstallLocation)),
        ("provider: supporting backend DLLs are diagnostics only", Sync(ProviderSupportingFilesAreDiagnostics)),
        ("provider: complete fixture is statically compatible, never ready or staged", Sync(ProviderStaticallyCompatible)),
        ("staged: a valid staged pair is Staged", Sync(StagedPairIsStaged)),
        ("staged: a MakeMKV update keeps a valid staged provider", Sync(StagedSurvivesMakeMkvUpdate)),
        ("staged: a MakeMKV update while Parallax runs keeps the staged provider", Sync(StagedSurvivesUpdateWhileRunning)),
        ("staged: valid pair with an absent installed DLL", Sync(StagedWithoutInstalledDll)),
        ("staged: valid pair with an unusable installed DLL", Sync(StagedWithUnusableInstalledDll)),
        ("staged: a valid x64 backend is always required", Sync(StagedNeedsBackend)),
        ("staged: standard libaacs/libbdplus never qualify", Sync(StandardLibrariesAreNotStaged)),
        ("staged: missing, mixed or different aliases never qualify", Sync(PartialStagingIsNotStaged)),
        ("staged: PX-B01/PX-B02 corruption in the aliases never qualifies", Sync(CorruptAliasesAreNeverStaged)),
        ("staged: the staging marker describes origin only", Sync(StagingMarkerIsOriginOnly)),
        ("provider: configured path is honored before install locations", Sync(ProviderConfiguredHonored)),
        ("provider: service re-evaluates install, change and removal", Sync(ProviderRefresh)),
        ("provider: inspection leaves the candidate unlocked and unchanged", Sync(ProviderNotLockedOrChanged)),
        ("provider: PX-B01 complete export mapping control is statically compatible", Sync(ExportMappingControl)),
        ("provider: PX-B01 required export with zero function RVA is unusable, never active", Sync(ExportZeroFunctionRva)),
        ("provider: PX-B01 required export ordinal outside the function table is unusable", Sync(ExportOrdinalOutOfRange)),
        ("provider: PX-B01 export names without a function table are unusable", Sync(ExportNoFunctionTable)),
        ("provider: PX-B01 truncated export table is unusable", Sync(ExportTableTruncated)),
        ("provider: PX-B01 required export mapped outside the image is unusable", Sync(ExportFunctionOutsideImage)),
        ("provider: PX-B01 required export mapped to non-executable data is unusable", Sync(ExportFunctionNotExecutable)),
        ("provider: PX-B01 required export forwarded to another module is unusable", Sync(ExportForwarded)),
        ("provider: PX-B02 complete x64 backend control is statically compatible", Sync(BackendControl)),
        ("provider: PX-B02 backend truncated to its headers is rejected, never active", Sync(BackendHeadersOnly)),
        ("provider: PX-B02 backend raw-data pointer outside the file is rejected", Sync(BackendRawPointerOutside)),
        ("provider: PX-B02 backend raw range beyond end of file is rejected", Sync(BackendRawRangeBeyondEof)),
        ("provider: PX-B02 backend AMD64 machine with PE32 header is rejected", Sync(BackendAmd64Pe32)),
        ("provider: PX-B02 backend with truncated optional header is rejected", Sync(BackendTruncatedOptionalHeader)),
        ("provider: PX-B02 backend without an executable entry point is rejected", Sync(BackendNoEntryPoint)),
        ("provider: PX-B02 provider AMD64 machine with PE32 header is unusable", Sync(ProviderAmd64Pe32)),
        ("protection: AACS directory classifies Protected", Sync(ProtectionProtected)),
        ("protection: BDMV without AACS classifies Unprotected", Sync(ProtectionUnprotected)),
        ("protection: unreadable root classifies Unknown", Sync(ProtectionUnreadable)),
        ("protection: missing BDMV classifies Unknown", Sync(ProtectionNoBdmv)),
        ("protection: incomplete BDMV classifies Unknown", Sync(ProtectionIncomplete)),
        ("protection: BD+ without AACS classifies Unknown", Sync(ProtectionAmbiguous)),
        ("protection: service carries the physical-disc identity key", Sync(ProtectionServiceIdentity))
    ];

    private static byte[] CompleteProvider(params string[] extraExports) =>
        SyntheticPe.Build(SyntheticPe.X64, dll: true, [.. LibMmbdProviderInspector.RequiredExports, "mmbd_close", .. extraExports]);

    private static byte[] X64Backend() => SyntheticPe.Build(SyntheticPe.X64, dll: false, []);

    private static void ProviderMissing()
    {
        using var fixture = new ProviderFixture();
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.Missing, $"Expected Missing, got {report.State}");
        Check(!report.IsStaged && report.ProviderPath is null, "Missing must not claim a provider");
        Check(report.CandidatesChecked.Count == 1 && report.CandidatesChecked[0] == fixture.ProviderPath, "Missing must list the candidates checked");
        Check(report.Summary.Contains("No MakeMKV LibMMBD provider found", StringComparison.Ordinal), "Missing summary must say no provider was found");
        CheckNoReadinessClaim(report);
    }

    private static void ProviderConfiguredAbsentFallsBack()
    {
        using var fixture = new ProviderFixture();
        var absent = Path.Combine(fixture.Root, "elsewhere", "libmmbd64.dll");
        var missing = LibMmbdProviderInspector.Inspect(fixture.Options(absent));
        Check(missing.State == LibMmbdProviderState.Missing, "An absent configured provider with no install must be Missing");
        Check(missing.Diagnostics.Any(d => d.Contains(LibMmbdDiscoveryOptions.ProviderEnvironmentVariable, StringComparison.Ordinal)), "The absent configured path must be diagnosed");
        Check(missing.CandidatesChecked.Count == 2 && missing.CandidatesChecked[0].StartsWith(LibMmbdDiscoveryOptions.ProviderEnvironmentVariable, StringComparison.Ordinal), "Configured path is checked first");

        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(X64Backend());
        var fallback = LibMmbdProviderInspector.Inspect(fixture.Options(absent));
        Check(fallback.State == LibMmbdProviderState.StaticallyCompatible && fallback.ProviderPath == fixture.ProviderPath, "Install location must be used when the configured file is absent");
    }

    private static void ProviderNonPe()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(Encoding.ASCII.GetBytes("This is a text file named libmmbd64.dll."));
        fixture.WriteBackend(X64Backend());
        ExpectUnusable(fixture, "not a PE file");
    }

    private static void ProviderTruncated()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider()[..0x180]);
        fixture.WriteBackend(X64Backend());
        ExpectUnusable(fixture, "malformed PE");
    }

    private static void ProviderMalformedHeader()
    {
        using var fixture = new ProviderFixture();
        var bytes = CompleteProvider();
        BitConverter.GetBytes(0x7FFF_FFF0u).CopyTo(bytes, 0x3C); // e_lfanew far outside the file
        fixture.WriteProvider(bytes);
        fixture.WriteBackend(X64Backend());
        ExpectUnusable(fixture, "malformed PE");
    }

    private static void ProviderX86()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(SyntheticPe.Build(SyntheticPe.X86, dll: true, LibMmbdProviderInspector.RequiredExports));
        fixture.WriteBackend(X64Backend());
        ExpectUnusable(fixture, "x86 (32-bit) DLL");
    }

    private static void ProviderMissingExports()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(SyntheticPe.Build(SyntheticPe.X64, dll: true, LibMmbdProviderInspector.RequiredExports.Where(n => n != "aacs_open2" && n != "bdplus_fixup").ToArray()));
        fixture.WriteBackend(X64Backend());
        var report = ExpectUnusable(fixture, "missing required exports");
        Check(report.Problems.Any(p => p.Contains("aacs_open2", StringComparison.Ordinal) && p.Contains("bdplus_fixup", StringComparison.Ordinal)), "Every missing export must be named");
    }

    private static void ProviderNotDll()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(SyntheticPe.Build(SyntheticPe.X64, dll: false, LibMmbdProviderInspector.RequiredExports));
        fixture.WriteBackend(X64Backend());
        ExpectUnusable(fixture, "not a DLL");
    }

    private static void ProviderBackendMissing()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider());
        ExpectUnusable(fixture, "makemkvcon64.exe");
    }

    private static void ProviderBackend32Bit()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(SyntheticPe.Build(SyntheticPe.X86, dll: false, []));
        File.WriteAllBytes(Path.Combine(fixture.InstallDirectory, "makemkvcon.exe"), SyntheticPe.Build(SyntheticPe.X86, dll: false, []));
        var report = ExpectUnusable(fixture, "makemkvcon64.exe");
        Check(report.Diagnostics.Any(d => d.Contains("backend candidate rejected", StringComparison.Ordinal)), "The rejected backend must be diagnosed");
        Check(report.Diagnostics.Any(d => d.Contains("32-bit makemkvcon.exe", StringComparison.Ordinal)), "A 32-bit-only backend must be diagnosed");
    }

    private static void ProviderBackendFromInstallLocation()
    {
        using var fixture = new ProviderFixture();
        var custom = Path.Combine(fixture.Root, "custom", "libmmbd64.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
        File.WriteAllBytes(custom, CompleteProvider());
        fixture.WriteBackend(X64Backend()); // installed MakeMKV backend, not beside the configured DLL
        var report = LibMmbdProviderInspector.Inspect(fixture.Options(custom));
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, $"Expected StaticallyCompatible, got {report.State}: {string.Join("; ", report.Problems)}");
        Check(report.BackendPath == fixture.BackendPath, "The installed MakeMKV backend must be found");
    }

    private static void ProviderSupportingFilesAreDiagnostics()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(X64Backend());
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, "Absent supporting DLLs must not make the provider unusable");
        Check(LibMmbdProviderInspector.SupportingBackendFiles.All(name => report.Diagnostics.Any(d => d.Contains(name, StringComparison.Ordinal) && d.Contains("diagnostic only", StringComparison.Ordinal))), "Absent supporting DLLs must be diagnosed");
    }

    private static void ProviderStaticallyCompatible()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(X64Backend());
        File.WriteAllBytes(Path.Combine(fixture.InstallDirectory, "libmakemkv64.dll"), [1]);
        File.WriteAllBytes(Path.Combine(fixture.InstallDirectory, "libdriveio64.dll"), [1]);
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, $"Expected StaticallyCompatible, got {report.State}: {string.Join("; ", report.Problems)}");
        Check(!report.IsStaged, "Static compatibility must not be staged");
        Check(report.ProviderPath == fixture.ProviderPath && report.BackendPath == fixture.BackendPath, "Provider and backend paths must be reported");
        Check(report.Summary.Contains("static checks only, not proof of protected-disc playback", StringComparison.Ordinal), "Static compatibility must be qualified");
        Check(report.Summary.Contains("not beside this build", StringComparison.Ordinal), "Static compatibility must say where the provider is not");
        CheckNoReadinessClaim(report);
    }

    private static void StagedPairIsStaged()
    {
        using var fixture = StagedFixture(CompleteProvider(), CompleteProvider());
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        ExpectStaged(fixture, report, differs: false);
        Check(report.InstalledProviderUsable, "The installed provider is usable in the control");
    }

    // The defect: before 1.0-dev.5.8 this case reported that the build "cannot activate" the provider.
    private static void StagedSurvivesMakeMkvUpdate()
    {
        using var fixture = StagedFixture(CompleteProvider(), CompleteProvider("export_added_by_update"));
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        ExpectStaged(fixture, report, differs: true);
        Check(report.Problems.Count == 0, "A version difference is not a problem");
        Check(report.Diagnostics.Any(d => d.Contains("differs from the installed provider", StringComparison.Ordinal) && d.Contains("not a failure", StringComparison.Ordinal)),
            "The difference must be reported as a diagnostic");
        Check(!Regex.IsMatch(report.Summary, "rebuild|restage|reinstall|build\\.ps1", RegexOptions.IgnoreCase), "A difference must not recommend a rebuild or restage");
    }

    private static void StagedSurvivesUpdateWhileRunning()
    {
        using var fixture = StagedFixture(CompleteProvider(), CompleteProvider());
        var service = new BluRayProtectionService(() => fixture.Options());
        ExpectStaged(fixture, service.InspectProvider(), differs: false);
        fixture.WriteProvider(CompleteProvider("export_added_by_update"));
        ExpectStaged(fixture, service.InspectProvider(), differs: true);
        fixture.WriteProvider(CompleteProvider());
        ExpectStaged(fixture, service.InspectProvider(), differs: false);
    }

    private static void StagedWithoutInstalledDll()
    {
        using var fixture = StagedFixture(CompleteProvider(), installed: null);
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        ExpectStaged(fixture, report, differs: false);
        Check(report.ProviderPath is null && !report.InstalledProviderUsable, "An absent installed provider must not be claimed as usable");
    }

    private static void StagedWithUnusableInstalledDll()
    {
        using var fixture = StagedFixture(CompleteProvider(), SyntheticPe.Build(SyntheticPe.X86, dll: true, LibMmbdProviderInspector.RequiredExports));
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        ExpectStaged(fixture, report, differs: true);
        Check(!report.InstalledProviderUsable, "An x86 installed provider must not be offered through LIBAACS_PATH");
    }

    private static void StagedNeedsBackend()
    {
        foreach (var installed in new[] { CompleteProvider(), CompleteProvider("export_added_by_update"), null })
        {
            using var fixture = StagedFixture(CompleteProvider(), installed);
            File.Delete(fixture.BackendPath);
            var missing = LibMmbdProviderInspector.Inspect(fixture.Options());
            Check(missing.State == LibMmbdProviderState.PresentButUnusable && missing.Problems.Any(p => p.Contains("makemkvcon64.exe", StringComparison.Ordinal)),
                $"A staged provider without the backend is unusable, got {missing.State}");
            fixture.WriteBackend(SyntheticPe.Build(SyntheticPe.X86, dll: false, []));
            Check(LibMmbdProviderInspector.Inspect(fixture.Options()).State == LibMmbdProviderState.PresentButUnusable, "An x86 backend must not support a staged provider");
        }
    }

    private static void StandardLibrariesAreNotStaged()
    {
        var aacs = SyntheticPe.Build(SyntheticPe.X64, dll: true, [.. LibMmbdProviderInspector.RequiredExports.Where(e => e.StartsWith("aacs_", StringComparison.Ordinal))]);
        var bdPlus = SyntheticPe.Build(SyntheticPe.X64, dll: true, [.. LibMmbdProviderInspector.RequiredExports.Where(e => e.StartsWith("bdplus_", StringComparison.Ordinal))]);
        ExpectNotStaged(aacs, bdPlus, "libaacs.dll beside this build is not a usable LibMMBD");
        // Every libaacs/libbdplus entry point without the LibMMBD marker export is still not LibMMBD.
        var unmarked = SyntheticPe.Build(SyntheticPe.X64, dll: true, [.. LibMmbdProviderInspector.RequiredExports.Where(e => e != "mmbd_open")]);
        ExpectNotStaged(unmarked, unmarked, "mmbd_open");
    }

    private static void PartialStagingIsNotStaged()
    {
        var bdPlus = SyntheticPe.Build(SyntheticPe.X64, dll: true, ["bdplus_init"]);
        ExpectNotStaged(CompleteProvider(), null, "no libaacs.dll/libbdplus.dll pair beside this build");
        ExpectNotStaged(null, CompleteProvider(), "no libaacs.dll/libbdplus.dll pair beside this build");
        ExpectNotStaged(CompleteProvider(), bdPlus, "libbdplus.dll beside this build is not a usable LibMMBD");
        ExpectNotStaged(CompleteProvider(), CompleteProvider("other"), "must be identical");
    }

    private static void CorruptAliasesAreNeverStaged()
    {
        var zeroRva = MappedProvider();
        SetFunctionRva(zeroRva, "aacs_open2", 0);
        var ordinal = MappedProvider();
        SyntheticPe.WriteU16(ordinal, SyntheticPe.OrdinalTable(MappedExports.Length) + 2 * SyntheticPe.IndexOf(MappedExports, "aacs_open2"), ushort.MaxValue);
        var noTable = MappedProvider();
        SyntheticPe.WriteU32(noTable, SyntheticPe.ExportRaw + 20, 0);
        SyntheticPe.WriteU32(noTable, SyntheticPe.ExportRaw + 28, 0);
        var data = MappedProvider();
        SetFunctionRva(data, "aacs_open2", SyntheticPe.ExportRva);
        var outside = MappedProvider();
        SetFunctionRva(outside, "aacs_open2", 0x00F0_0000);
        var pe32 = MappedProvider();
        SyntheticPe.WriteU16(pe32, SyntheticPe.Optional, 0x10b);
        var x86 = SyntheticPe.Build(SyntheticPe.X86, dll: true, LibMmbdProviderInspector.RequiredExports);
        var executable = SyntheticPe.Build(SyntheticPe.X64, dll: false, LibMmbdProviderInspector.RequiredExports);
        // The installed provider is valid throughout, so only the aliases can decide the state.
        foreach (var alias in new[] { zeroRva, ordinal, noTable, data, outside, pe32, x86, executable, MappedProvider()[..0x180], Encoding.ASCII.GetBytes("text") })
            ExpectNotStaged(alias, alias, "is not a usable LibMMBD");
    }

    private static void StagingMarkerIsOriginOnly()
    {
        var provider = CompleteProvider();
        using var fixture = StagedFixture(provider, provider);
        var marker = Path.Combine(fixture.RuntimeDirectory, "libmmbd.staged");
        void Expect(string diagnostic)
        {
            var report = LibMmbdProviderInspector.Inspect(fixture.Options());
            ExpectStaged(fixture, report, differs: false);
            Check(report.Diagnostics.Any(d => d.Contains(diagnostic, StringComparison.Ordinal)), $"Expected '{diagnostic}', got: {string.Join("; ", report.Diagnostics)}");
        }

        // Nothing writes the marker any more: a pair placed by the user has none, and that is normal.
        var unmarked = LibMmbdProviderInspector.Inspect(fixture.Options());
        ExpectStaged(fixture, unmarked, differs: false);
        Check(!unmarked.Diagnostics.Any(d => d.Contains("marker", StringComparison.Ordinal)), "A missing marker must not be reported");
        File.WriteAllText(marker, $"provider=C:\\x\\libmmbd64.dll\r\nsha256={Convert.ToHexString(SHA256.HashData(provider))}\r\n");
        Expect("matches its libmmbd.staged marker");
        File.WriteAllText(marker, "sha256=00");
        Expect("its origin is uncertain");
    }

    private static ProviderFixture StagedFixture(byte[] staged, byte[]? installed)
    {
        var fixture = new ProviderFixture();
        if (installed is not null) fixture.WriteProvider(installed);
        fixture.WriteBackend(X64Backend());
        StageAliases(fixture, staged);
        return fixture;
    }

    private static void ExpectStaged(ProviderFixture fixture, LibMmbdProviderReport report, bool differs)
    {
        Check(report.State == LibMmbdProviderState.Staged && report.IsStaged, $"Expected Staged, got {report.State}: {string.Join("; ", report.Problems)}");
        Check(report.StagedProviderPath == Path.Combine(fixture.RuntimeDirectory, "libaacs.dll"), "The staged file must be identified");
        Check(report.StagedDiffersFromInstalled == differs, $"StagedDiffersFromInstalled must be {differs}");
        Check(report.Summary.Contains("static checks only", StringComparison.Ordinal), "Staged must be qualified as static evidence");
        CheckNoReadinessClaim(report);
    }

    private static void ExpectNotStaged(byte[]? aacs, byte[]? bdPlus, string diagnostic)
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(X64Backend());
        if (aacs is not null) File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libaacs.dll"), aacs);
        if (bdPlus is not null) File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libbdplus.dll"), bdPlus);
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible && !report.IsStaged && report.StagedProviderPath is null, $"Expected StaticallyCompatible, got {report.State}");
        Check(report.Diagnostics.Any(d => d.Contains(diagnostic, StringComparison.Ordinal)), $"Expected '{diagnostic}', got: {string.Join("; ", report.Diagnostics)}");
    }

    private static void ProviderConfiguredHonored()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(SyntheticPe.Build(SyntheticPe.X86, dll: true, LibMmbdProviderInspector.RequiredExports));
        fixture.WriteBackend(X64Backend());
        var custom = Path.Combine(fixture.Root, "custom", "libmmbd64.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(custom)!);
        File.WriteAllBytes(custom, CompleteProvider());
        var report = LibMmbdProviderInspector.Inspect(fixture.Options(custom));
        Check(report.ProviderPath == Path.GetFullPath(custom), "The configured provider must be selected before install locations");
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, $"Expected StaticallyCompatible, got {report.State}");

        File.WriteAllText(custom, "replaced by a text file");
        report = LibMmbdProviderInspector.Inspect(fixture.Options(custom));
        Check(report.ProviderPath == Path.GetFullPath(custom) && report.State == LibMmbdProviderState.PresentButUnusable, "An existing configured provider is never silently replaced by another candidate");
    }

    private static void ProviderRefresh()
    {
        using var fixture = new ProviderFixture();
        var service = new BluRayProtectionService(() => fixture.Options());
        Check(service.InspectProvider().State == LibMmbdProviderState.Missing, "Initially Missing");

        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(X64Backend());
        Check(service.InspectProvider().State == LibMmbdProviderState.StaticallyCompatible, "A newly installed provider must be recognized without a restart");

        fixture.WriteProvider(SyntheticPe.Build(SyntheticPe.X86, dll: true, LibMmbdProviderInspector.RequiredExports));
        Check(service.InspectProvider().State == LibMmbdProviderState.PresentButUnusable, "A changed provider must be re-evaluated");

        File.Delete(fixture.ProviderPath);
        Check(service.InspectProvider().State == LibMmbdProviderState.Missing, "A removed provider must be recognized");
    }

    private static void ProviderNotLockedOrChanged()
    {
        using var fixture = new ProviderFixture();
        var provider = CompleteProvider();
        fixture.WriteProvider(provider);
        fixture.WriteBackend(X64Backend());
        var before = SHA256.HashData(provider);
        _ = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(SHA256.HashData(File.ReadAllBytes(fixture.ProviderPath)).SequenceEqual(before), "Inspection must not modify the provider");
        // A loaded image would be locked against deletion; a data read leaves no handle behind.
        File.Delete(fixture.ProviderPath);
        File.Delete(fixture.BackendPath);
        Check(!File.Exists(fixture.ProviderPath) && !File.Exists(fixture.BackendPath), "Inspected files must not stay locked");
    }

    // ---- PX-B01: a required export counts only when it maps to a real exported function -------

    private static readonly string[] MappedExports = [.. LibMmbdProviderInspector.RequiredExports, "mmbd_close"];

    private static byte[] MappedProvider() => SyntheticPe.Build(SyntheticPe.X64, dll: true, MappedExports);

    private static void SetFunctionRva(byte[] image, string export, uint rva) =>
        SyntheticPe.WriteU32(image, SyntheticPe.FunctionTable + 4 * SyntheticPe.IndexOf(MappedExports, export), rva);

    private static void ExportMappingControl()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(MappedProvider());
        fixture.WriteBackend(X64Backend());
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, $"A coherent export table must be compatible, got {report.State}: {string.Join("; ", report.Problems)}");
        StageAliases(fixture, File.ReadAllBytes(fixture.ProviderPath));
        Check(LibMmbdProviderInspector.Inspect(fixture.Options()).State == LibMmbdProviderState.Staged, "The coherent control with matching aliases must be staged");
    }

    private static void ExportZeroFunctionRva()
    {
        var image = MappedProvider();
        SetFunctionRva(image, "aacs_open2", 0);
        ExpectInvalidProvider(image, "aacs_open2 (its function RVA is zero)");
    }

    private static void ExportOrdinalOutOfRange()
    {
        var image = MappedProvider();
        SyntheticPe.WriteU16(image, SyntheticPe.OrdinalTable(MappedExports.Length) + 2 * SyntheticPe.IndexOf(MappedExports, "aacs_open2"), ushort.MaxValue);
        ExpectInvalidProvider(image, "aacs_open2 (its ordinal 65535 is outside the export function table");
    }

    private static void ExportNoFunctionTable()
    {
        var image = MappedProvider();
        SyntheticPe.WriteU32(image, SyntheticPe.ExportRaw + 20, 0); // NumberOfFunctions
        SyntheticPe.WriteU32(image, SyntheticPe.ExportRaw + 28, 0); // AddressOfFunctions
        ExpectInvalidProvider(image, "the export has no function table");
    }

    private static void ExportTableTruncated()
    {
        var image = MappedProvider();
        // Keep the headers coherent with a shorter file: the export section now ends mid-table.
        var truncated = image[..(SyntheticPe.FunctionTable + 8)];
        var edata = SyntheticPe.SectionTable(SyntheticPe.X64) + 40;
        SyntheticPe.WriteU32(truncated, edata + 16, (uint)(truncated.Length - SyntheticPe.ExportRaw));
        ExpectInvalidProvider(truncated, "malformed PE");
    }

    private static void ExportFunctionOutsideImage()
    {
        var image = MappedProvider();
        SetFunctionRva(image, "bdplus_fixup", 0x0009_0000);
        ExpectInvalidProvider(image, "bdplus_fixup (its function RVA 0x00090000 is outside the file's section data)");
    }

    private static void ExportFunctionNotExecutable()
    {
        var image = MappedProvider();
        // Inside .edata padding, past the export directory range: present data, but not code.
        SetFunctionRva(image, "aacs_decrypt_unit", SyntheticPe.ExportRva + 0x1F0);
        ExpectInvalidProvider(image, "aacs_decrypt_unit (its function RVA 0x000021f0 is not in an executable section)");
    }

    private static void ExportForwarded()
    {
        var image = MappedProvider();
        // An RVA inside the export directory range is a forwarder string, not code in this image.
        SetFunctionRva(image, "mmbd_open", SyntheticPe.ExportRva + 40);
        ExpectInvalidProvider(image, "mmbd_open (it is forwarded to another module");
    }

    private static void ExpectInvalidProvider(byte[] image, string reason)
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(image);
        fixture.WriteBackend(X64Backend());
        ExpectUnusable(fixture, reason);
        StageAliases(fixture, image);
        var staged = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(staged.State == LibMmbdProviderState.PresentButUnusable, $"Matching aliases must not make a malformed provider active, got {staged.State}");
    }

    // ---- PX-B02: the backend must be a structurally complete x64 executable ---------------------

    private static void BackendControl()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(MappedProvider());
        fixture.WriteBackend(X64Backend());
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible && report.BackendPath == fixture.BackendPath, $"A complete backend must be accepted, got {report.State}: {string.Join("; ", report.Problems)}");
    }

    private static void BackendHeadersOnly() => ExpectRejectedBackend(X64Backend()[..SyntheticPe.TextRaw], "extends beyond the end of the file");

    private static void BackendRawPointerOutside()
    {
        var backend = X64Backend();
        SyntheticPe.WriteU32(backend, SyntheticPe.TextHeader(SyntheticPe.X64) + 20, 0xFFFF_FFF0);
        ExpectRejectedBackend(backend, "extends beyond the end of the file");
    }

    private static void BackendRawRangeBeyondEof() => ExpectRejectedBackend(X64Backend()[..(SyntheticPe.ExportRaw + 0x100)], "extends beyond the end of the file");

    private static void BackendAmd64Pe32()
    {
        var backend = X64Backend();
        SyntheticPe.WriteU16(backend, SyntheticPe.Optional, 0x10b);
        ExpectRejectedBackend(backend, "requires a PE32+ optional header");
    }

    private static void BackendTruncatedOptionalHeader()
    {
        var backend = X64Backend();
        SyntheticPe.WriteU16(backend, SyntheticPe.PeOffset + 20, 64); // SizeOfOptionalHeader
        ExpectRejectedBackend(backend, "optional header is truncated");
    }

    private static void BackendNoEntryPoint()
    {
        var zero = X64Backend();
        SyntheticPe.WriteU32(zero, SyntheticPe.Optional + 16, 0);
        ExpectRejectedBackend(zero, "has no entry point inside executable section data");
        var data = X64Backend();
        SyntheticPe.WriteU32(data, SyntheticPe.Optional + 16, SyntheticPe.ExportRva);
        ExpectRejectedBackend(data, "has no entry point inside executable section data");
    }

    private static void ProviderAmd64Pe32()
    {
        var image = MappedProvider();
        SyntheticPe.WriteU16(image, SyntheticPe.Optional, 0x10b);
        ExpectInvalidProvider(image, "requires a PE32+ optional header");
    }

    private static void ExpectRejectedBackend(byte[] backend, string reason)
    {
        using var fixture = new ProviderFixture();
        var provider = MappedProvider();
        fixture.WriteProvider(provider);
        fixture.WriteBackend(backend);
        var report = ExpectUnusable(fixture, "makemkvcon64.exe");
        Check(report.BackendPath is null, "A malformed backend must not be reported as the backend");
        Check(report.Diagnostics.Any(d => d.Contains("backend candidate rejected", StringComparison.Ordinal) && d.Contains(reason, StringComparison.Ordinal)),
            $"Expected a backend rejection containing '{reason}', got: {string.Join("; ", report.Diagnostics)}");
        StageAliases(fixture, provider);
        var staged = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(staged.State == LibMmbdProviderState.PresentButUnusable, $"A malformed backend must never contribute to Staged, got {staged.State}");
    }

    private static void StageAliases(ProviderFixture fixture, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libaacs.dll"), bytes);
        File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libbdplus.dll"), bytes);
    }

    private static LibMmbdProviderReport ExpectUnusable(ProviderFixture fixture, string reason)
    {
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.PresentButUnusable, $"Expected PresentButUnusable, got {report.State}");
        Check(report.ProviderPath == fixture.ProviderPath, "The unusable candidate must be identified");
        Check(report.Problems.Any(p => p.Contains(reason, StringComparison.Ordinal)), $"Expected a problem containing '{reason}', got: {string.Join("; ", report.Problems)}");
        Check(report.Summary.Contains(reason, StringComparison.Ordinal), "The summary must carry the specific reason");
        CheckNoReadinessClaim(report);
        return report;
    }

    private static void CheckNoReadinessClaim(LibMmbdProviderReport report) =>
        Check(!System.Text.RegularExpressions.Regex.IsMatch(report.Summary, @"\bready\b|\bactive\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            $"A {report.State} provider must not be described as ready or active: {report.Summary}");

    private static void ProtectionProtected()
    {
        using var disc = new ProtectionFixture(("BDMV/index.bdmv", "INDX"), ("AACS/Unit_Key_RO.inf", "keys"));
        var report = BluRayProtectionClassifier.Classify(disc.Disc);
        Check(report.Protection == BluRayProtection.Protected, $"Expected Protected, got {report.Protection}");
        Check(report.Reason.Contains("AACS", StringComparison.Ordinal), "The reason must name the AACS directory");
    }

    private static void ProtectionUnprotected()
    {
        using var disc = new ProtectionFixture(("BDMV/index.bdmv", "INDX"), ("BDMV/PLAYLIST/00000.mpls", "MPLS"));
        Check(BluRayProtectionClassifier.Classify(disc.Disc).Protection == BluRayProtection.Unprotected, "A readable BDMV without AACS must be Unprotected");
    }

    private static void ProtectionUnreadable()
    {
        var disc = new DiscSource(Path.Combine(Path.GetTempPath(), $"parallax-missing-{Guid.NewGuid():N}"), "GONE", DiscKind.BluRay, true);
        Check(BluRayProtectionClassifier.Classify(disc).Protection == BluRayProtection.Unknown, "An unreadable root must be Unknown");
    }

    private static void ProtectionNoBdmv()
    {
        using var disc = new ProtectionFixture(("VIDEO/readme.txt", "not a Blu-ray"));
        Check(BluRayProtectionClassifier.Classify(disc.Disc).Protection == BluRayProtection.Unknown, "A root without BDMV must be Unknown");
    }

    private static void ProtectionIncomplete()
    {
        using var disc = new ProtectionFixture(("BDMV/PLAYLIST/00000.mpls", "MPLS"));
        var report = BluRayProtectionClassifier.Classify(disc.Disc);
        Check(report.Protection == BluRayProtection.Unknown && report.Reason.Contains("index.bdmv", StringComparison.Ordinal), "An incomplete BDMV must be Unknown");
    }

    private static void ProtectionAmbiguous()
    {
        using var disc = new ProtectionFixture(("BDMV/index.bdmv", "INDX"), ("BDSVM/00000.svm", "svm"));
        Check(BluRayProtectionClassifier.Classify(disc.Disc).Protection == BluRayProtection.Unknown, "BD+ material without AACS is ambiguous and must be Unknown");
    }

    private static void ProtectionServiceIdentity()
    {
        using var disc = new ProtectionFixture(("BDMV/index.bdmv", "INDX-ROAD"), ("BDMV/MovieObject.bdmv", "MOBJ-ROAD"), ("BDMV/PLAYLIST/00000.mpls", "PL-ROAD"), ("AACS/Unit_Key_RO.inf", "keys"));
        var report = new BluRayProtectionService(() => new LibMmbdDiscoveryOptions(null, [], [], disc.Root)).ClassifyDisc(disc.Disc);
        var identity = OpticalDiscIdentity.Build(disc.Disc);
        Check(report.Protection == BluRayProtection.Protected, "The service must classify through the classifier");
        Check(identity.IsReusable && report.DiscIdentityKey == identity.Key, "The service must report the physical-disc identity key");
    }

    private sealed class ProviderFixture : IDisposable
    {
        public ProviderFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), $"parallax-provider-{Guid.NewGuid():N}");
            InstallDirectory = Path.Combine(Root, "Program Files (x86)", "MakeMKV");
            RuntimeDirectory = Path.Combine(Root, "runtime");
            Directory.CreateDirectory(InstallDirectory);
            Directory.CreateDirectory(RuntimeDirectory);
        }

        public string Root { get; }
        public string InstallDirectory { get; }
        public string RuntimeDirectory { get; }
        public string ProviderPath => Path.Combine(InstallDirectory, "libmmbd64.dll");
        public string BackendPath => Path.Combine(InstallDirectory, "makemkvcon64.exe");

        public void WriteProvider(byte[] bytes) => File.WriteAllBytes(ProviderPath, bytes);
        public void WriteBackend(byte[] bytes) => File.WriteAllBytes(BackendPath, bytes);

        public LibMmbdDiscoveryOptions Options(string? configured = null) =>
            new(configured, [ProviderPath], [BackendPath], RuntimeDirectory);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed class ProtectionFixture : IDisposable
    {
        public ProtectionFixture(params (string RelativePath, string Content)[] files)
        {
            Root = Path.Combine(Path.GetTempPath(), $"parallax-protection-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            foreach (var (relativePath, content) in files)
            {
                var path = Path.Combine(Root, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
                File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            }
            Disc = new DiscSource(Root, "SYNTHETIC_BD", DiscKind.BluRay, true);
        }

        public string Root { get; }
        public DiscSource Disc { get; }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
        }
    }
}

/// <summary>
/// Builds small, structurally complete PE images as plain bytes: DOS and PE headers, an
/// executable <c>.text</c> section holding one <c>ret</c> per exported function, and an
/// <c>.edata</c> section with the export directory, function table, name table and ordinal table.
/// They exist only to exercise static inspection and are never loaded or executed. The public
/// offsets let tests corrupt exactly one structure.
/// </summary>
internal static class SyntheticPe
{
    public const ushort X86 = 0x014c;
    public const ushort X64 = 0x8664;
    public const int PeOffset = 0x80;
    public const int Optional = PeOffset + 24;
    public const int TextRaw = 0x400;
    public const uint TextRva = 0x1000;
    public const int TextSize = 0x200;
    public const int ExportRaw = 0x600;
    public const uint ExportRva = 0x2000;

    public static int OptionalSize(ushort machine) => machine == X86 ? 224 : 240;
    public static int SectionTable(ushort machine) => Optional + OptionalSize(machine);
    public static int TextHeader(ushort machine) => SectionTable(machine);
    public const int FunctionTable = ExportRaw + 40;
    public static int OrdinalTable(int exportCount) => FunctionTable + 8 * exportCount;

    public static byte[] Build(ushort machine, bool dll, IReadOnlyList<string> exports)
    {
        if (exports.Count > TextSize / 8) throw new ArgumentOutOfRangeException(nameof(exports));
        var pe32Plus = machine != X86;
        var optionalSize = OptionalSize(machine);
        var names = exports.Select(Encoding.ASCII.GetBytes).ToArray();
        var count = names.Length;

        // .edata: directory (40) | functions (4n) | name RVAs (4n) | ordinals (2n) | strings
        var stringsOffset = 40 + 10 * count;
        var exportLength = stringsOffset + names.Sum(n => n.Length + 1);
        var exportRawSize = Math.Max(0x200, (exportLength + 0x1FF) & ~0x1FF);
        var image = new byte[ExportRaw + exportRawSize];

        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        WriteU32(image, 0x3C, PeOffset);
        WriteU32(image, PeOffset, 0x00004550);
        WriteU16(image, PeOffset + 4, machine);
        WriteU16(image, PeOffset + 6, 2);
        WriteU16(image, PeOffset + 20, (ushort)optionalSize);
        WriteU16(image, PeOffset + 22, (ushort)(0x0022 | (dll ? 0x2000 : 0)));

        WriteU16(image, Optional, (ushort)(pe32Plus ? 0x20b : 0x10b));
        WriteU32(image, Optional + 16, TextRva);                         // AddressOfEntryPoint
        if (pe32Plus) BitConverter.GetBytes(0x180000000UL).CopyTo(image, Optional + 24);
        else WriteU32(image, Optional + 28, 0x10000000);
        WriteU32(image, Optional + 32, 0x1000);                          // SectionAlignment
        WriteU32(image, Optional + 36, 0x200);                           // FileAlignment
        WriteU32(image, Optional + 56, 0x3000);                          // SizeOfImage
        WriteU32(image, Optional + 60, 0x400);                           // SizeOfHeaders
        WriteU16(image, Optional + 68, 3);                               // Subsystem: console
        WriteU32(image, Optional + (pe32Plus ? 108 : 92), 16);           // NumberOfRvaAndSizes
        var directories = Optional + (pe32Plus ? 112 : 96);
        if (count > 0)
        {
            WriteU32(image, directories, ExportRva);
            WriteU32(image, directories + 4, (uint)exportLength);
        }

        var text = SectionTable(machine);
        Encoding.ASCII.GetBytes(".text").CopyTo(image, text);
        WriteU32(image, text + 8, TextSize);
        WriteU32(image, text + 12, TextRva);
        WriteU32(image, text + 16, TextSize);
        WriteU32(image, text + 20, TextRaw);
        WriteU32(image, text + 36, 0x60000020);                          // code | execute | read
        var edata = text + 40;
        Encoding.ASCII.GetBytes(".edata").CopyTo(image, edata);
        WriteU32(image, edata + 8, (uint)exportLength);
        WriteU32(image, edata + 12, ExportRva);
        WriteU32(image, edata + 16, (uint)exportRawSize);
        WriteU32(image, edata + 20, ExportRaw);
        WriteU32(image, edata + 36, 0x40000040);                         // initialized data | read

        for (var i = 0; i < TextSize / 8; i++) image[TextRaw + i * 8] = 0xC3;

        WriteU32(image, ExportRaw + 16, 1);                              // Base
        WriteU32(image, ExportRaw + 20, (uint)count);                    // NumberOfFunctions
        WriteU32(image, ExportRaw + 24, (uint)count);                    // NumberOfNames
        WriteU32(image, ExportRaw + 28, ExportRva + 40);                 // AddressOfFunctions
        WriteU32(image, ExportRaw + 32, ExportRva + 40 + 4 * (uint)count);   // AddressOfNames
        WriteU32(image, ExportRaw + 36, ExportRva + 40 + 8 * (uint)count);   // AddressOfNameOrdinals
        var cursor = stringsOffset;
        for (var i = 0; i < count; i++)
        {
            WriteU32(image, FunctionTable + 4 * i, TextRva + 8 * (uint)i);
            WriteU32(image, FunctionTable + 4 * count + 4 * i, ExportRva + (uint)cursor);
            WriteU16(image, OrdinalTable(count) + 2 * i, (ushort)i);
            names[i].CopyTo(image, ExportRaw + cursor);
            cursor += names[i].Length + 1;
        }

        return image;
    }

    /// <summary>Function-table index of a named export in an image built by <see cref="Build"/>.</summary>
    public static int IndexOf(IReadOnlyList<string> exports, string name) =>
        exports.Select((value, index) => (value, index)).Single(e => e.value == name).index;

    public static void WriteU16(byte[] buffer, int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
    public static void WriteU32(byte[] buffer, int offset, uint value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
}
