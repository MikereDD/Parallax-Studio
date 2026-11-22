using System.Security.Cryptography;
using System.Text;
using ParallaxStudio.Core.Enums;
using ParallaxStudio.Core.Models;
using ParallaxStudio.Infrastructure.Discs;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// 1.0-dev.5.7: static LibMMBD provider inspection and Blu-ray protection classification.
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
        ("provider: complete fixture is statically compatible, never ready or active", Sync(ProviderStaticallyCompatible)),
        ("provider: byte-identical staged aliases make the provider active", Sync(ProviderActiveWhenStaged)),
        ("provider: mismatched staged aliases stay statically compatible", Sync(ProviderMismatchedAliases)),
        ("provider: configured path is honored before install locations", Sync(ProviderConfiguredHonored)),
        ("provider: service re-evaluates install, change and removal", Sync(ProviderRefresh)),
        ("provider: inspection leaves the candidate unlocked and unchanged", Sync(ProviderNotLockedOrChanged)),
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
        Check(!report.IsActive && report.ProviderPath is null, "Missing must not claim a provider");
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
        Check(!report.IsActive, "Static compatibility must not be active");
        Check(report.ProviderPath == fixture.ProviderPath && report.BackendPath == fixture.BackendPath, "Provider and backend paths must be reported");
        Check(report.Summary.Contains("static checks only, not proof of protected-disc playback", StringComparison.Ordinal), "Static compatibility must be qualified");
        Check(report.Summary.Contains("not activated by this build", StringComparison.Ordinal), "Static compatibility must say it is not activated");
        CheckNoReadinessClaim(report);
    }

    private static void ProviderActiveWhenStaged()
    {
        using var fixture = new ProviderFixture();
        var provider = CompleteProvider();
        fixture.WriteProvider(provider);
        fixture.WriteBackend(X64Backend());
        File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libaacs.dll"), provider);
        File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libbdplus.dll"), provider);
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.Active && report.IsActive, $"Expected Active, got {report.State}");
        Check(report.Summary.StartsWith("MakeMKV LibMMBD active via staged libaacs.dll/libbdplus.dll", StringComparison.Ordinal), "The development staging summary must be preserved");
    }

    private static void ProviderMismatchedAliases()
    {
        using var fixture = new ProviderFixture();
        fixture.WriteProvider(CompleteProvider());
        fixture.WriteBackend(X64Backend());
        var other = CompleteProvider("extra_export");
        File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libaacs.dll"), other);
        File.WriteAllBytes(Path.Combine(fixture.RuntimeDirectory, "libbdplus.dll"), other);
        var report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, "Aliases that differ from the provider must not activate it");

        File.Copy(fixture.ProviderPath, Path.Combine(fixture.RuntimeDirectory, "libaacs.dll"), overwrite: true);
        report = LibMmbdProviderInspector.Inspect(fixture.Options());
        Check(report.State == LibMmbdProviderState.StaticallyCompatible, "Both aliases must match before the provider is active");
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
/// Builds minimal PE images as plain bytes: headers, one section and an export-name table.
/// They contain no code and exist only to exercise static inspection.
/// </summary>
internal static class SyntheticPe
{
    public const ushort X86 = 0x014c;
    public const ushort X64 = 0x8664;

    public static byte[] Build(ushort machine, bool dll, IReadOnlyList<string> exports)
    {
        const int peOffset = 0x40;
        const int sectionRaw = 0x200;
        const uint sectionRva = 0x1000;
        var pe32Plus = machine != X86;
        var optionalSize = pe32Plus ? 240 : 224;

        var names = exports.Select(Encoding.ASCII.GetBytes).ToArray();
        var nameTable = 40;
        var strings = nameTable + 4 * names.Length;
        var section = new byte[strings + names.Sum(n => n.Length + 1) + 8];
        WriteU32(section, 24, (uint)names.Length);
        WriteU32(section, 32, sectionRva + (uint)nameTable);
        var cursor = strings;
        for (var i = 0; i < names.Length; i++)
        {
            WriteU32(section, nameTable + 4 * i, sectionRva + (uint)cursor);
            names[i].CopyTo(section, cursor);
            cursor += names[i].Length + 1;
        }

        var image = new byte[sectionRaw + section.Length];
        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        WriteU32(image, 0x3C, peOffset);
        WriteU32(image, peOffset, 0x00004550);
        WriteU16(image, peOffset + 4, machine);
        WriteU16(image, peOffset + 6, 1);
        WriteU16(image, peOffset + 20, (ushort)optionalSize);
        WriteU16(image, peOffset + 22, (ushort)(0x0002 | (dll ? 0x2000 : 0)));
        var optional = peOffset + 24;
        WriteU16(image, optional, (ushort)(pe32Plus ? 0x20b : 0x10b));
        WriteU32(image, optional + (pe32Plus ? 108 : 92), 16);
        var directories = optional + (pe32Plus ? 112 : 96);
        if (names.Length > 0)
        {
            WriteU32(image, directories, sectionRva);
            WriteU32(image, directories + 4, (uint)section.Length);
        }

        var header = optional + optionalSize;
        Encoding.ASCII.GetBytes(".edata").CopyTo(image, header);
        WriteU32(image, header + 8, (uint)section.Length);
        WriteU32(image, header + 12, sectionRva);
        WriteU32(image, header + 16, (uint)section.Length);
        WriteU32(image, header + 20, sectionRaw);
        section.CopyTo(image, sectionRaw);
        return image;
    }

    private static void WriteU16(byte[] buffer, int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
    private static void WriteU32(byte[] buffer, int offset, uint value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
}
