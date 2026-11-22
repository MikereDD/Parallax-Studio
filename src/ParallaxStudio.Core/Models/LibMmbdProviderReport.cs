namespace ParallaxStudio.Core.Models;

/// <summary>
/// Capability of the optional, user-installed MakeMKV LibMMBD provider, established from
/// static file evidence only. The provider is never loaded and MakeMKV is never run to
/// produce this state.
/// </summary>
public enum LibMmbdProviderState
{
    /// <summary>No provider candidate exists.</summary>
    Missing,

    /// <summary>A candidate exists but fails a static check: file format, architecture,
    /// export surface or MakeMKV x64 backend.</summary>
    PresentButUnusable,

    /// <summary>Every static check passes. Static compatibility only: this is not proof that
    /// protected Blu-ray playback works, and this build has not activated the provider.</summary>
    StaticallyCompatible,

    /// <summary>Statically compatible and staged for this build under the library names
    /// libbluray loads (development builds staged by build.ps1).</summary>
    Active
}

/// <summary>Result of one provider inspection.</summary>
/// <param name="State">The capability state.</param>
/// <param name="ProviderPath">The selected libmmbd64.dll candidate, if any exists.</param>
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
    /// <summary>True only when this build can hand the provider to libbluray.</summary>
    public bool IsActive => State == LibMmbdProviderState.Active;

    public string Summary => State switch
    {
        LibMmbdProviderState.Active =>
            $"MakeMKV LibMMBD active via staged libaacs.dll/libbdplus.dll ({ProviderPath})",
        LibMmbdProviderState.StaticallyCompatible =>
            $"MakeMKV LibMMBD statically compatible but not activated by this build ({ProviderPath}); static checks only, not proof of protected-disc playback",
        LibMmbdProviderState.PresentButUnusable =>
            $"MakeMKV LibMMBD present but unusable ({ProviderPath}): {string.Join("; ", Problems)}",
        _ => CandidatesChecked.Count == 0
            ? "No MakeMKV LibMMBD provider found"
            : $"No MakeMKV LibMMBD provider found (checked: {string.Join("; ", CandidatesChecked)})"
    };
}
