namespace ParallaxStudio.Core.Models;

/// <summary>
/// Static capability of the optional, user-installed MakeMKV LibMMBD provider, established from
/// file evidence only. The provider is never loaded and MakeMKV is never run to produce this
/// state. No value says that a provider is in use or that a protected disc plays: that is a
/// separate runtime observation (<see cref="BluRayRuntimeObservation"/>).
/// </summary>
public enum LibMmbdProviderState
{
    /// <summary>No provider candidate exists.</summary>
    Missing,

    /// <summary>A candidate exists but fails a static check: file format, architecture,
    /// export surface or MakeMKV x64 backend.</summary>
    PresentButUnusable,

    /// <summary>The installed provider passes every static check, but this build has no usable
    /// staged copy for libbluray to load. Static compatibility only: not proof that protected
    /// Blu-ray playback works.</summary>
    StaticallyCompatible,

    /// <summary>The libaacs.dll and libbdplus.dll staged beside this build are themselves a
    /// statically valid LibMMBD (placed there by the user; no build copies them), and a valid MakeMKV
    /// backend exists. The staged copy does not have to match the installed MakeMKV version.</summary>
    Staged
}

/// <summary>Result of one provider inspection.</summary>
/// <param name="State">The capability state.</param>
/// <param name="ProviderPath">The selected installed libmmbd64.dll candidate, if any exists.</param>
/// <param name="BackendPath">The MakeMKV x64 backend (makemkvcon64.exe) that passed static checks, if any.</param>
/// <param name="CandidatesChecked">Provider candidates in the order they were considered.</param>
/// <param name="Problems">Reasons the candidate is unusable. Empty unless the state is
/// <see cref="LibMmbdProviderState.PresentButUnusable"/> or <see cref="LibMmbdProviderState.Missing"/>.</param>
/// <param name="Diagnostics">Additional, non-deciding observations.</param>
public sealed record LibMmbdProviderReport(
    LibMmbdProviderState State,
    string? ProviderPath,
    string? BackendPath,
    IReadOnlyList<string> CandidatesChecked,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Diagnostics)
{
    /// <summary>True only when libbluray can find a statically valid provider beside this
    /// build. It does not say that the provider was loaded or that a disc played.</summary>
    public bool IsStaged => State == LibMmbdProviderState.Staged;

    /// <summary>The staged libaacs.dll, when the staged pair is a statically valid LibMMBD.</summary>
    public string? StagedProviderPath { get; init; }

    /// <summary>The valid staged provider and the installed provider are different files, for
    /// example after a MakeMKV update. Diagnostic information, not evidence of a failure.</summary>
    public bool StagedDiffersFromInstalled { get; init; }

    /// <summary>The installed provider and backend pass every static check. This alone decides
    /// whether LIBAACS_PATH/LIBBDPLUS_PATH point at the installed provider.</summary>
    public bool InstalledProviderUsable { get; init; }

    public string Summary => State switch
    {
        LibMmbdProviderState.Staged =>
            $"MakeMKV LibMMBD present beside this build ({StagedProviderPath}); static checks only, runtime use is observed separately" +
            (StagedDiffersFromInstalled ? $"; differs from the installed MakeMKV provider ({ProviderPath}), which is diagnostic information and not a failure" : string.Empty),
        LibMmbdProviderState.StaticallyCompatible =>
            $"MakeMKV LibMMBD installed and statically compatible, not beside this build ({ProviderPath}); static checks only, not proof of protected-disc playback",
        LibMmbdProviderState.PresentButUnusable =>
            $"MakeMKV LibMMBD present but unusable ({ProviderPath ?? StagedProviderPath}): {string.Join("; ", Problems)}",
        _ => CandidatesChecked.Count == 0
            ? "No MakeMKV LibMMBD provider found"
            : $"No MakeMKV LibMMBD provider found (checked: {string.Join("; ", CandidatesChecked)})"
    };
}
