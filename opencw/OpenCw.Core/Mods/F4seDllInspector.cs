using System.Buffers.Binary;
using System.Text;

namespace OpenCommonwealth.Core.Mods;

public enum F4seDllKind
{
    NonF4seDll = 0,
    F4seOgPlugin = 1,
    F4seNgPlugin = 2,
    F4seUniversalPlugin = 3,
    PreloaderOrInjector = 4,
    WrongGameSkse = 5,
}

public enum PeMachineKind
{
    Unknown = 0,
    X86 = 1,
    X64 = 2,
    Arm64 = 3,
    Other = 4,
}

public sealed record F4seDllInspectionResult(
    string? FilePath,
    string FileName,
    bool IsValidPe,
    bool IsPe32Plus,
    ushort RawMachine,
    PeMachineKind Machine,
    F4seDllKind Kind,
    bool HasF4seQuery,
    bool HasF4seLoad,
    bool HasF4seVersion,
    bool HasSkseExports,
    IReadOnlyList<string> Exports,
    string? Error = null)
{
    public string ArchitectureLabel => Machine switch
    {
        PeMachineKind.X64 => "x64",
        PeMachineKind.X86 => "x86",
        PeMachineKind.Arm64 => "arm64",
        _ => $"0x{RawMachine:X4}",
    };

    public string FormatSummary()
    {
        if (!IsValidPe)
            return $"{Kind} (invalid/unreadable PE: {Error ?? "unknown error"})";

        var peTag = IsPe32Plus ? "PE32+" : "PE32";
        var notable = new List<string>(4);
        if (HasF4seQuery) notable.Add(F4seDllInspector.ExportF4seQuery);
        if (HasF4seLoad) notable.Add(F4seDllInspector.ExportF4seLoad);
        if (HasF4seVersion) notable.Add(F4seDllInspector.ExportF4seVersion);
        if (HasSkseExports) notable.Add("SKSEPlugin_*");

        return notable.Count > 0
            ? $"{Kind} ({ArchitectureLabel}, {peTag}, exports: {string.Join(", ", notable)})"
            : $"{Kind} ({ArchitectureLabel}, {peTag}, {Exports.Count} exports)";
    }
}

public sealed record ResolvedRelocation(
    ulong Id,
    ulong? Offset,
    string? ModuleName,
    string? GameVersion)
{
    public bool Found => Offset.HasValue;

    public string FormatDiagnostic()
    {
        var module = string.IsNullOrWhiteSpace(ModuleName) ? "Fallout4.exe" : ModuleName;
        var version = string.IsNullOrWhiteSpace(GameVersion) ? "unknown" : GameVersion;
        return Offset is { } rva
            ? $"REL::ID({Id}) -> {module}+0x{rva:X} (v{version})"
            : $"REL::ID({Id}) -> <unresolved> ({module}, v{version})";
    }
}

/// <summary>
/// Read-only static PE32/PE32+ header and export-table inspector for F4SE plugin DLLs.
/// Never calls LoadLibrary or executes native code.
/// </summary>
public static class F4seDllInspector
{
    public const string ExportF4seQuery = "F4SEPlugin_Query";
    public const string ExportF4seLoad = "F4SEPlugin_Load";
    public const string ExportF4seVersion = "F4SEPlugin_Version";
    public const string ExportSksePrefix = "SKSEPlugin_";

    private const ushort DosMagic = 0x5A4D; // "MZ"
    private const uint PeSignature = 0x00004550; // "PE\0\0"
    private const ushort Pe32Magic = 0x010B;
    private const ushort Pe32PlusMagic = 0x020B;
    private const ushort MachineI386 = 0x014C;
    private const ushort MachineAmd64 = 0x8664;
    private const ushort MachineArm64 = 0xAA64;

    private const int MinDosHeaderSize = 0x40;
    private const int DosPeOffsetLocation = 0x3C;
    private const int CoffHeaderSize = 20;
    private const int SectionHeaderSize = 40;
    private const int ExportDirectorySize = 40;
    private const int MaxSectionCount = 256;
    private const int MaxExportCount = 65_536;
    private const int MaxExportNameLength = 512;

    private static readonly HashSet<string> KnownPreloaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "IpHlpAPI.dll",
        "winhttp.dll",
        "LoadAccelerator.dll",
        "xSEPluginPreloader.dll",
        "d3d11.dll",
        "dxgi.dll",
        "version.dll",
        "bink2w64.dll",
    };

    private readonly record struct PeSection(
        uint VirtualAddress,
        uint VirtualSize,
        uint RawAddress,
        uint RawSize);

    public static F4seDllInspectionResult InspectFile(string dllPath)
    {
        var fileName = string.IsNullOrWhiteSpace(dllPath) ? string.Empty : Path.GetFileName(dllPath);
        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            return InvalidResult(dllPath, fileName, "File does not exist.");

        try
        {
            var bytes = File.ReadAllBytes(dllPath);
            return InspectBytes(bytes, fileName, dllPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return InvalidResult(dllPath, fileName, ex.Message);
        }
    }

    public static bool TryInspectFile(string dllPath, out F4seDllInspectionResult result)
    {
        result = InspectFile(dllPath);
        return result.IsValidPe;
    }

    public static F4seDllInspectionResult InspectBytes(ReadOnlySpan<byte> data, string fileName = "", string? filePath = null)
    {
        if (data.Length < MinDosHeaderSize)
            return InvalidResult(filePath, fileName, "Buffer too small for DOS header.");

        if (BinaryPrimitives.ReadUInt16LittleEndian(data[0..2]) != DosMagic)
            return InvalidResult(filePath, fileName, "Missing MZ DOS signature.");

        var peOffsetSigned = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(DosPeOffsetLocation, 4));
        if (peOffsetSigned < 0 || peOffsetSigned > data.Length - 4 - CoffHeaderSize)
            return InvalidResult(filePath, fileName, "Invalid PE header offset.");

        var peOffset = peOffsetSigned;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(peOffset, 4)) != PeSignature)
            return InvalidResult(filePath, fileName, "Missing PE signature.");

        var coffOffset = peOffset + 4;
        var rawMachine = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(coffOffset, 2));
        var numSections = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(coffOffset + 2, 2));
        var optHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(coffOffset + 16, 2));
        var machine = ClassifyMachine(rawMachine);

        if (numSections > MaxSectionCount)
            return InvalidResult(filePath, fileName, $"Unreasonable section count ({numSections}).");

        var optOffset = coffOffset + CoffHeaderSize;
        if (optHeaderSize < 2 || optOffset + optHeaderSize > data.Length)
            return InvalidResult(filePath, fileName, "Optional header truncated.");

        var optMagic = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(optOffset, 2));
        bool isPe32Plus;
        int numRvaOffset;
        int exportDirEntryOffset;
        int sizeOfHeadersOffset = 60;

        if (optMagic == Pe32PlusMagic)
        {
            isPe32Plus = true;
            numRvaOffset = 108;
            exportDirEntryOffset = 112;
        }
        else if (optMagic == Pe32Magic)
        {
            isPe32Plus = false;
            numRvaOffset = 92;
            exportDirEntryOffset = 96;
        }
        else
        {
            return InvalidResult(filePath, fileName, $"Unsupported optional header magic 0x{optMagic:X4}.");
        }

        uint sizeOfHeaders = 0;
        if (optHeaderSize >= sizeOfHeadersOffset + 4)
            sizeOfHeaders = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + sizeOfHeadersOffset, 4));

        var sectionTableOffset = optOffset + optHeaderSize;
        var sectionTableBytes = numSections * SectionHeaderSize;
        if (sectionTableOffset + sectionTableBytes > data.Length)
            return InvalidResult(filePath, fileName, "Section header table truncated.");

        var sections = new PeSection[numSections];
        for (var i = 0; i < numSections; i++)
        {
            var sOff = sectionTableOffset + (i * SectionHeaderSize);
            sections[i] = new PeSection(
                VirtualSize: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(sOff + 8, 4)),
                VirtualAddress: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(sOff + 12, 4)),
                RawSize: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(sOff + 16, 4)),
                RawAddress: BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(sOff + 20, 4)));
        }

        var exports = new List<string>();
        if (optHeaderSize >= exportDirEntryOffset + 8)
        {
            var numRvaAndSizes = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + numRvaOffset, 4));
            if (numRvaAndSizes >= 1)
            {
                var exportRva = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + exportDirEntryOffset, 4));
                var exportSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(optOffset + exportDirEntryOffset + 4, 4));
                if (exportRva != 0 && exportSize >= ExportDirectorySize)
                    TryReadExportNames(data, sections, sizeOfHeaders, exportRva, exports);
            }
        }

        var hasQuery = false;
        var hasLoad = false;
        var hasVersion = false;
        var hasSkse = false;

        foreach (var name in exports)
        {
            if (name.Equals(ExportF4seQuery, StringComparison.OrdinalIgnoreCase))
                hasQuery = true;
            else if (name.Equals(ExportF4seLoad, StringComparison.OrdinalIgnoreCase))
                hasLoad = true;
            else if (name.Equals(ExportF4seVersion, StringComparison.OrdinalIgnoreCase))
                hasVersion = true;
            else if (name.StartsWith(ExportSksePrefix, StringComparison.OrdinalIgnoreCase))
                hasSkse = true;
        }

        var kind = ClassifyKind(fileName, hasQuery, hasLoad, hasVersion, hasSkse);
        return new F4seDllInspectionResult(
            FilePath: filePath,
            FileName: fileName,
            IsValidPe: true,
            IsPe32Plus: isPe32Plus,
            RawMachine: rawMachine,
            Machine: machine,
            Kind: kind,
            HasF4seQuery: hasQuery,
            HasF4seLoad: hasLoad,
            HasF4seVersion: hasVersion,
            HasSkseExports: hasSkse,
            Exports: exports,
            Error: null);
    }

    public static ResolvedRelocation ResolveRelocation(
        ulong id,
        IReadOnlyDictionary<ulong, ulong> idToOffset,
        AddressLibraryHeader? header = null)
    {
        ArgumentNullException.ThrowIfNull(idToOffset);
        ulong? offset = idToOffset.TryGetValue(id, out var value) ? value : null;
        return new ResolvedRelocation(id, offset, header?.ModuleName, header?.GameVersion);
    }

    public static IReadOnlyList<ResolvedRelocation> ResolveRelocations(
        IEnumerable<ulong> ids,
        IReadOnlyDictionary<ulong, ulong> idToOffset,
        AddressLibraryHeader? header = null)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(idToOffset);
        var results = new List<ResolvedRelocation>();
        foreach (var id in ids)
            results.Add(ResolveRelocation(id, idToOffset, header));
        return results;
    }

    public static bool TryResolveRelocationFromFile(string binPath, ulong id, out ResolvedRelocation? result)
    {
        result = null;
        if (!AddressLibraryIndex.TryReadEntries(binPath, out var header, out var map) || map is null)
            return false;

        result = ResolveRelocation(id, map, header);
        return result.Found;
    }

    private static F4seDllKind ClassifyKind(
        string fileName,
        bool hasQuery,
        bool hasLoad,
        bool hasVersion,
        bool hasSkse)
    {
        var hasF4se = hasQuery || hasLoad || hasVersion;
        if (hasSkse && !hasF4se)
            return F4seDllKind.WrongGameSkse;

        if (hasQuery && hasVersion)
            return F4seDllKind.F4seUniversalPlugin;

        if (hasVersion)
            return F4seDllKind.F4seNgPlugin;

        if (hasQuery || hasLoad)
            return F4seDllKind.F4seOgPlugin;

        if (!string.IsNullOrEmpty(fileName) && KnownPreloaderNames.Contains(Path.GetFileName(fileName)))
            return F4seDllKind.PreloaderOrInjector;

        return F4seDllKind.NonF4seDll;
    }

    private static PeMachineKind ClassifyMachine(ushort rawMachine) => rawMachine switch
    {
        MachineAmd64 => PeMachineKind.X64,
        MachineI386 => PeMachineKind.X86,
        MachineArm64 => PeMachineKind.Arm64,
        0 => PeMachineKind.Unknown,
        _ => PeMachineKind.Other,
    };

    private static void TryReadExportNames(
        ReadOnlySpan<byte> data,
        PeSection[] sections,
        uint sizeOfHeaders,
        uint exportRva,
        List<string> exports)
    {
        if (!TryRvaToFileOffset(exportRva, sections, sizeOfHeaders, data.Length, out var dirOffset))
            return;
        if (dirOffset > data.Length - ExportDirectorySize)
            return;

        var numberOfNames = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(dirOffset + 24, 4));
        var addressOfNamesRva = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(dirOffset + 32, 4));
        if (numberOfNames == 0 || addressOfNamesRva == 0)
            return;

        var count = (int)Math.Min(numberOfNames, MaxExportCount);
        if (!TryRvaToFileOffset(addressOfNamesRva, sections, sizeOfHeaders, data.Length, out var namesTableOffset))
            return;

        for (var i = 0; i < count; i++)
        {
            var entryOffset = namesTableOffset + (i * 4);
            if (entryOffset < 0 || entryOffset > data.Length - 4)
                break;

            var nameRva = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(entryOffset, 4));
            if (nameRva == 0) continue;

            if (!TryRvaToFileOffset(nameRva, sections, sizeOfHeaders, data.Length, out var nameOffset))
                continue;

            var name = ReadNullTerminatedAscii(data, nameOffset, MaxExportNameLength);
            if (!string.IsNullOrEmpty(name))
                exports.Add(name);
        }
    }

    private static bool TryRvaToFileOffset(
        uint rva,
        PeSection[] sections,
        uint sizeOfHeaders,
        int dataLength,
        out int fileOffset)
    {
        if (rva < sizeOfHeaders && rva < (uint)dataLength)
        {
            fileOffset = (int)rva;
            return true;
        }

        foreach (var section in sections)
        {
            var span = Math.Max(section.VirtualSize, section.RawSize);
            if (span == 0) continue;
            if (rva >= section.VirtualAddress && rva < section.VirtualAddress + span)
            {
                var delta = rva - section.VirtualAddress;
                if (delta >= section.RawSize)
                {
                    fileOffset = 0;
                    return false;
                }

                var candidate = (ulong)section.RawAddress + delta;
                if (candidate < (ulong)dataLength)
                {
                    fileOffset = (int)candidate;
                    return true;
                }
            }
        }

        fileOffset = 0;
        return false;
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> data, int offset, int maxLength)
    {
        if (offset < 0 || offset >= data.Length)
            return string.Empty;

        var end = Math.Min(data.Length, offset + maxLength);
        var len = 0;
        for (var i = offset; i < end; i++)
        {
            var b = data[i];
            if (b == 0) break;
            if (b < 0x20 || b > 0x7E) return string.Empty;
            len++;
        }

        return len > 0 ? Encoding.ASCII.GetString(data.Slice(offset, len)) : string.Empty;
    }

    private static F4seDllInspectionResult InvalidResult(string? filePath, string fileName, string error) =>
        new(
            FilePath: filePath,
            FileName: fileName,
            IsValidPe: false,
            IsPe32Plus: false,
            RawMachine: 0,
            Machine: PeMachineKind.Unknown,
            Kind: F4seDllKind.NonF4seDll,
            HasF4seQuery: false,
            HasF4seLoad: false,
            HasF4seVersion: false,
            HasSkseExports: false,
            Exports: Array.Empty<string>(),
            Error: error);
}
