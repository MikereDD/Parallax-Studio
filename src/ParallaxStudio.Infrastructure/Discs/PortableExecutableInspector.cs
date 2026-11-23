using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ParallaxStudio.Infrastructure.Discs;

/// <param name="Exports">Export names that resolve, through their ordinal, to a nonzero,
/// non-forwarded function RVA inside an executable section whose data is present in the file.</param>
/// <param name="InvalidExports">Export names that are present but do not resolve to such a
/// function, with the reason.</param>
/// <param name="HasValidEntryPoint">The entry point is nonzero and lies in executable section data.</param>
internal sealed record PortableExecutableInfo(
    bool IsValid,
    string? Problem,
    ushort Machine,
    bool IsPe32Plus,
    bool IsDll,
    bool HasValidEntryPoint,
    IReadOnlySet<string> Exports,
    IReadOnlyDictionary<string, string> InvalidExports)
{
    public const ushort MachineX86 = 0x014c;
    public const ushort MachineX64 = 0x8664;
    public const ushort MachineArm64 = 0xAA64;

    public static PortableExecutableInfo Invalid(string problem) =>
        new(false, problem, 0, false, false, false, new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>
/// Static structural validation of a PE file with bounded random-access reads: headers, the
/// machine/optional-header combination, every section's file extent, the entry point and the
/// export directory (names, ordinals and function addresses). The file is only ever read as
/// data: it is never mapped as an image, loaded, or executed. Passing these checks is
/// structural evidence only, not proof that the image runs.
/// </summary>
internal static class PortableExecutableInspector
{
    private const int MaximumSections = 96;
    private const uint MaximumExportNames = 16384;
    private const uint MaximumExportFunctions = 65536;
    private const int MaximumExportNameLength = 512;
    private const uint SectionContainsCode = 0x00000020;
    private const uint SectionMemoryExecute = 0x20000000;

    public static PortableExecutableInfo Inspect(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Inspect(new Reader(handle, RandomAccess.GetLength(handle)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return PortableExecutableInfo.Invalid($"file cannot be read ({ex.GetType().Name})");
        }
    }

    private static PortableExecutableInfo Inspect(Reader file)
    {
        if (file.Length < 64 || file.U16(0) != 0x5A4D)
            return PortableExecutableInfo.Invalid("not a PE file (no MZ header)");

        try
        {
            var pe = file.U32(0x3C);
            if (pe < 64 || pe > file.Length - 24)
                return PortableExecutableInfo.Invalid("malformed PE (PE header offset is outside the file)");
            if (file.U32(pe) != 0x00004550)
                return PortableExecutableInfo.Invalid("not a PE file (no PE signature)");

            var machine = file.U16(pe + 4);
            var sectionCount = file.U16(pe + 6);
            var optionalSize = file.U16(pe + 20);
            var characteristics = file.U16(pe + 22);
            var optional = pe + 24;
            if (sectionCount is 0 or > MaximumSections)
                throw new FormatException($"implausible section count {sectionCount}");
            if (optionalSize < 2)
                throw new FormatException("optional header is missing");
            file.Require(optional, optionalSize);

            var magic = file.U16(optional);
            var pe32Plus = magic == 0x20b;
            if (magic != 0x10b && !pe32Plus)
                throw new FormatException($"unknown optional header magic 0x{magic:x4}");
            if (machine is PortableExecutableInfo.MachineX64 or PortableExecutableInfo.MachineArm64 && !pe32Plus)
                throw new FormatException($"machine 0x{machine:x4} requires a PE32+ optional header, but the header is PE32");
            if (machine == PortableExecutableInfo.MachineX86 && pe32Plus)
                throw new FormatException("an x86 machine requires a PE32 optional header, but the header is PE32+");

            // Fixed fields up to and including NumberOfRvaAndSizes, then the declared directories.
            var directoryCountOffset = optional + (pe32Plus ? 108u : 92u);
            var directories = optional + (pe32Plus ? 112u : 96u);
            if (directoryCountOffset + 4 > optional + optionalSize)
                throw new FormatException("optional header is truncated");
            var directoryCount = Math.Min(file.U32(directoryCountOffset), 16u);
            if (directories + directoryCount * 8 > optional + optionalSize)
                throw new FormatException("optional header is smaller than its declared data directories");

            var sectionTable = optional + optionalSize;
            file.Require(sectionTable, sectionCount * 40u);
            var sections = new Section[sectionCount];
            for (var i = 0; i < sectionCount; i++)
            {
                var header = sectionTable + (uint)i * 40;
                var section = new Section(
                    VirtualSize: file.U32(header + 8),
                    VirtualAddress: file.U32(header + 12),
                    RawSize: file.U32(header + 16),
                    RawPointer: file.U32(header + 20),
                    Characteristics: file.U32(header + 36));
                if (section.RawSize > 0 && (ulong)section.RawPointer + section.RawSize > (ulong)file.Length)
                    throw new FormatException($"section {i + 1} raw data (0x{section.RawPointer:x8}+0x{section.RawSize:x}) extends beyond the end of the file");
                sections[i] = section;
            }

            var entryPoint = file.U32(optional + 16);
            var hasEntryPoint = entryPoint != 0 && TryMap(sections, entryPoint, 1, out _, out var entrySection) && entrySection.IsExecutable;

            var exports = new HashSet<string>(StringComparer.Ordinal);
            var invalidExports = new Dictionary<string, string>(StringComparer.Ordinal);
            if (directoryCount >= 1)
            {
                var exportRva = file.U32(directories);
                var exportSize = file.U32(directories + 4);
                if (exportRva != 0)
                    ReadExports(file, sections, exportRva, exportSize, exports, invalidExports);
            }

            return new PortableExecutableInfo(true, null, machine, pe32Plus, (characteristics & 0x2000) != 0, hasEntryPoint, exports, invalidExports);
        }
        catch (FormatException ex)
        {
            return PortableExecutableInfo.Invalid($"malformed PE ({ex.Message})");
        }
    }

    private static void ReadExports(Reader file, Section[] sections, uint exportRva, uint exportSize, HashSet<string> exports, Dictionary<string, string> invalid)
    {
        var directory = Map(sections, exportRva, 40, "export directory");
        var functionCount = file.U32(directory + 20);
        var nameCount = file.U32(directory + 24);
        var functionsRva = file.U32(directory + 28);
        var namesRva = file.U32(directory + 32);
        var ordinalsRva = file.U32(directory + 36);
        if (nameCount > MaximumExportNames)
            throw new FormatException($"implausible export name count {nameCount}");
        if (functionCount > MaximumExportFunctions)
            throw new FormatException($"implausible export function count {functionCount}");
        if (nameCount == 0)
            return;

        var names = Map(sections, namesRva, nameCount * 4, "export name table");
        var ordinals = Map(sections, ordinalsRva, nameCount * 2, "export ordinal table");
        uint? functions = functionCount > 0 && functionsRva != 0
            ? Map(sections, functionsRva, functionCount * 4, "export function table")
            : null;

        for (var i = 0u; i < nameCount; i++)
        {
            var name = file.CString(Map(sections, file.U32(names + i * 4), 1, "export name"), MaximumExportNameLength);
            var ordinal = file.U16(ordinals + i * 2);
            string? reason;
            if (functions is null)
            {
                reason = "the export has no function table";
            }
            else if (ordinal >= functionCount)
            {
                reason = $"its ordinal {ordinal} is outside the export function table ({functionCount} entries)";
            }
            else
            {
                var functionRva = file.U32(functions.Value + (uint)ordinal * 4);
                if (functionRva == 0)
                    reason = "its function RVA is zero";
                else if (functionRva >= exportRva && functionRva - exportRva < exportSize)
                    reason = "it is forwarded to another module, not implemented here";
                else if (!TryMap(sections, functionRva, 1, out _, out var section))
                    reason = $"its function RVA 0x{functionRva:x8} is outside the file's section data";
                else if (!section.IsExecutable)
                    reason = $"its function RVA 0x{functionRva:x8} is not in an executable section";
                else
                    reason = null;
            }

            if (reason is null) exports.Add(name);
            else invalid.TryAdd(name, reason);
        }
    }

    private static uint Map(Section[] sections, uint rva, uint count, string what) =>
        TryMap(sections, rva, count, out var offset, out _)
            ? offset
            : throw new FormatException($"the {what} at RVA 0x{rva:x8} is not inside the file's section data (truncated or invalid)");

    // Maps an RVA range to file offsets only when the bytes are actually present in the file.
    private static bool TryMap(Section[] sections, uint rva, uint count, out uint offset, out Section section)
    {
        foreach (var candidate in sections)
        {
            if (rva < candidate.VirtualAddress) continue;
            var delta = (ulong)rva - candidate.VirtualAddress;
            if (delta + count > candidate.RawSize) continue;
            offset = (uint)(candidate.RawPointer + delta);
            section = candidate;
            return true;
        }

        offset = 0;
        section = default;
        return false;
    }

    private readonly record struct Section(uint VirtualSize, uint VirtualAddress, uint RawSize, uint RawPointer, uint Characteristics)
    {
        public bool IsExecutable => (Characteristics & (SectionMemoryExecute | SectionContainsCode)) != 0;
    }

    private sealed class Reader(SafeFileHandle handle, long length)
    {
        public long Length { get; } = length;

        public void Require(uint offset, uint count)
        {
            if ((ulong)offset + count > (ulong)Length)
                throw new FormatException("the file is truncated");
        }

        private byte[] Read(uint offset, int count)
        {
            Require(offset, (uint)count);
            var buffer = new byte[count];
            var read = 0;
            while (read < count)
            {
                var n = RandomAccess.Read(handle, buffer.AsSpan(read), offset + read);
                if (n <= 0) throw new FormatException("the file is truncated");
                read += n;
            }
            return buffer;
        }

        public ushort U16(uint offset) => BitConverter.ToUInt16(Read(offset, 2));
        public uint U32(uint offset) => BitConverter.ToUInt32(Read(offset, 4));

        public string CString(uint offset, int maximum)
        {
            var available = (int)Math.Min(maximum, Length - offset);
            if (available <= 0) throw new FormatException("the file is truncated");
            var bytes = Read(offset, available);
            var end = Array.IndexOf(bytes, (byte)0);
            if (end < 0) throw new FormatException("an export name is not terminated");
            return Encoding.ASCII.GetString(bytes, 0, end);
        }
    }
}
