using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace ParallaxStudio.Infrastructure.Playback;

internal enum MpvEngineProblem
{
    None,
    NotSelected,
    NotFound,
    Unreadable,
    NotALibrary,
    WrongArchitecture,
    MissingFunctions,
    NotQualified
}

/// <summary>
/// The playback engine is supplied by the user and never shipped, downloaded or searched for.
/// The application, the DVD host and the DVD probe all find and check it here.
/// </summary>
internal static class MpvEngineFile
{
    /// <summary>The one qualified build: official mpv 0.42.0, GPL, Windows x64 (PX-A02).</summary>
    public const string QualifiedSha256 = "59d68b9670699b30d2c3d47bd29b1856dbde92ade136fa57711413a5c3e07b10";
    public const string QualifiedName = "libmpv-2.dll from the official mpv 0.42.0 GPL build for Windows x64";

    /// <summary>Overrides the location chosen in Settings. The file has to pass the same checks.</summary>
    public const string OverrideVariable = "PARALLAX_STUDIO_LIBMPV";

    /// <summary>Every function <see cref="LibMpvLibrary"/> binds.</summary>
    public static readonly IReadOnlyList<string> RequiredExports =
    [
        "mpv_create", "mpv_initialize", "mpv_terminate_destroy", "mpv_set_option_string", "mpv_set_property_string",
        "mpv_get_property_string", "mpv_free", "mpv_command", "mpv_command_ret", "mpv_free_node_contents",
        "mpv_client_api_version", "mpv_error_string", "mpv_request_log_messages", "mpv_wait_event",
        "mpv_create_client", "mpv_destroy", "mpv_hook_add", "mpv_hook_continue"
    ];

    /// <summary>The override when it is set, otherwise the selected location. There is no other source.</summary>
    public static string? Resolve(string? selected)
    {
        var configured = Environment.GetEnvironmentVariable(OverrideVariable);
        return string.IsNullOrWhiteSpace(configured) ? selected : configured.Trim();
    }

    /// <summary>
    /// Checks the file and returns it opened, or null with the reason. While the returned stream is open
    /// Windows refuses to change, replace or delete the file, so what was checked is what gets loaded.
    /// </summary>
    public static FileStream? OpenVerified(string? path, out MpvEngineProblem problem, out string? message)
    {
        FileStream? file = null;
        (problem, message) = Check(path, ref file);
        if (problem == MpvEngineProblem.None) return file;
        file?.Dispose();
        return null;
    }

    private static (MpvEngineProblem, string?) Check(string? path, ref FileStream? file)
    {
        if (string.IsNullOrWhiteSpace(path))
            return (MpvEngineProblem.NotSelected, "No playback engine is selected. Choose libmpv-2.dll in Settings, under Playback engine.");
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            return (MpvEngineProblem.NotFound, $"The playback engine was not found at {path}. Choose libmpv-2.dll again in Settings, under Playback engine.");

        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var name = Path.GetFileName(path);
            try
            {
                using var image = new PEReader(file, PEStreamOptions.LeaveOpen);
                var headers = image.PEHeaders;
                if (headers.PEHeader is null || !headers.IsDll)
                    return (MpvEngineProblem.NotALibrary, $"{name} is not a Windows library.");
                if (headers.CoffHeader.Machine != Machine.Amd64)
                    return (MpvEngineProblem.WrongArchitecture, $"{name} is built for {Describe(headers.CoffHeader.Machine)}. Parallax Studio needs the 64-bit (x64) version.");
                var exports = ReadExports(image, headers.PEHeader.ExportTableDirectory);
                var missing = RequiredExports.Where(export => !exports.Contains(export)).ToArray();
                if (missing.Length > 0)
                    return (MpvEngineProblem.MissingFunctions, $"{name} is not a compatible libmpv. Missing: {string.Join(", ", missing.Take(3))}{(missing.Length > 3 ? $" and {missing.Length - 3} more" : string.Empty)}.");
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException or InvalidOperationException or OverflowException)
            {
                return (MpvEngineProblem.NotALibrary, $"{name} is not a Windows library, or it is damaged.");
            }

            file.Position = 0;
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(QualifiedSha256, StringComparison.OrdinalIgnoreCase))
                return (MpvEngineProblem.NotQualified, $"{name} is a different version, or it was changed. Parallax Studio accepts only {QualifiedName}.");
            return (MpvEngineProblem.None, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (MpvEngineProblem.Unreadable, $"The playback engine could not be read: {ex.Message}");
        }
    }

    private static HashSet<string> ReadExports(PEReader image, DirectoryEntry directory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (directory.Size == 0) return names;

        var table = image.GetSectionData(directory.RelativeVirtualAddress).GetReader();
        table.Offset = 24; // IMAGE_EXPORT_DIRECTORY.NumberOfNames
        var count = table.ReadInt32();
        table.Offset = 32; // IMAGE_EXPORT_DIRECTORY.AddressOfNames
        var addresses = image.GetSectionData(table.ReadInt32()).GetReader();
        for (var i = 0; i < count; i++)
        {
            var name = image.GetSectionData(addresses.ReadInt32()).GetReader();
            var length = name.IndexOf(0);
            if (length < 0) throw new BadImageFormatException("Unterminated export name.");
            names.Add(name.ReadUTF8(length));
        }
        return names;
    }

    private static string Describe(Machine machine) => machine switch
    {
        Machine.I386 => "32-bit Windows (x86)",
        Machine.Arm64 => "Windows on ARM64",
        _ => machine.ToString()
    };
}
