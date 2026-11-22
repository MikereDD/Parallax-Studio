using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ParallaxStudio.Infrastructure.Discs;

internal sealed record PortableExecutableInfo(
    bool IsValid,
    string? Problem,
    ushort Machine,
    bool IsPe32Plus,
    bool IsDll,
    IReadOnlySet<string> Exports)
{
    public const ushort MachineX86 = 0x014c;
    public const ushort MachineX64 = 0x8664;

    public static PortableExecutableInfo Invalid(string problem) =>
        new(false, problem, 0, false, false, new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// Reads PE headers and the export-name table with bounded random-access reads. The file is
/// only ever read as data: it is never mapped as an image, loaded, or executed.
/// </summary>
internal static class PortableExecutableInspector
{
    private const int MaximumSections = 96;
    private const int MaximumExportNames = 16384;
    private const int MaximumExportNameLength = 512;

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
            if (pe > file.Length - 24)
                return PortableExecutableInfo.Invalid("malformed PE (PE header offset is outside the file)");
            if (file.U32(pe) != 0x00004550)
                return PortableExecutableInfo.Invalid("not a PE file (no PE signature)");

            var machine = file.U16(pe + 4);
            var sectionCount = file.U16(pe + 6);
            var optionalSize = file.U16(pe + 20);
            var characteristics = file.U16(pe + 22);
            var optional = pe + 24;
            file.Require(optional, optionalSize);
            if (sectionCount is 0 or > MaximumSections)
                throw new FormatException($"implausible section count {sectionCount}");

            var magic = file.U16(optional);
            var pe32Plus = magic == 0x20b;
            if (magic != 0x10b && !pe32Plus)
                throw new FormatException($"unknown optional header magic 0x{magic:x4}");

            var directoryCountOffset = optional + (pe32Plus ? 108u : 92u);
            var directories = optional + (pe32Plus ? 112u : 96u);
            if (directoryCountOffset + 4 > optional + optionalSize)
                throw new FormatException("optional header is too small");

            var sectionTable = optional + optionalSize;
            file.Require(sectionTable, sectionCount * 40u);

            var exports = new HashSet<string>(StringComparer.Ordinal);
            if (file.U32(directoryCountOffset) >= 1 && directories + 8 <= optional + optionalSize)
            {
                var exportRva = file.U32(directories);
                if (exportRva != 0)
                {
                    var exportDirectory = RvaToOffset(file, sectionTable, sectionCount, exportRva);
                    file.Require(exportDirectory, 40);
                    var nameCount = file.U32(exportDirectory + 24);
                    if (nameCount > MaximumExportNames)
                        throw new FormatException($"implausible export name count {nameCount}");
                    if (nameCount > 0)
                    {
                        var names = RvaToOffset(file, sectionTable, sectionCount, file.U32(exportDirectory + 32));
                        file.Require(names, nameCount * 4);
                        for (var i = 0u; i < nameCount; i++)
                            exports.Add(file.CString(RvaToOffset(file, sectionTable, sectionCount, file.U32(names + i * 4)), MaximumExportNameLength));
                    }
                }
            }

            return new PortableExecutableInfo(true, null, machine, pe32Plus, (characteristics & 0x2000) != 0, exports);
        }
        catch (FormatException ex)
        {
            return PortableExecutableInfo.Invalid($"malformed PE ({ex.Message})");
        }
    }

    private static uint RvaToOffset(Reader file, uint sectionTable, uint sectionCount, uint rva)
    {
        for (var i = 0u; i < sectionCount; i++)
        {
            var header = sectionTable + i * 40;
            var virtualSize = file.U32(header + 8);
            var virtualAddress = file.U32(header + 12);
            var rawSize = file.U32(header + 16);
            var rawPointer = file.U32(header + 20);
            var size = Math.Max(virtualSize, rawSize);
            if (rva >= virtualAddress && rva - virtualAddress < size)
            {
                var offset = (ulong)rawPointer + (rva - virtualAddress);
                if (offset >= (ulong)file.Length)
                    throw new FormatException("an RVA points outside the file (truncated)");
                return (uint)offset;
            }
        }

        throw new FormatException($"RVA 0x{rva:x8} is not inside any section");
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
