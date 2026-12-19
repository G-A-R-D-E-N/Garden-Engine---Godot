using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record GpakArchiveSummary(
    int Version,
    uint ChunkIndex,
    bool IsDelta,
    string MountPrefix,
    long EntryCount,
    long BlobCount,
    long TotalUncompressedBytes,
    long TotalCompressedBytes);

public static class GpakCacheDiscovery
{
    public const string Extension = ".gpak";
    public const string PacksSubdir = "packs";
    public const string ModsSubdir = "mods";
    public const string VanillaPrefix = "Fallout4 - ";
    public const int MeshFormatVersion = 58;

    public static int? MeshFormatOnDisk(string cacheRoot)
    {
        try
        {
            string marker = File.ReadAllText(Path.Combine(cacheRoot, ".convert_format")).Trim();
            return int.TryParse(marker.Split('-')[0], out int version) ? version : 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Mesh format marker unreadable in {cacheRoot}: {ex.Message}");
            return null;
        }
    }

    private static readonly StringComparer PathNameOrder = StringComparer.OrdinalIgnoreCase;

    public static IReadOnlyList<string> DiscoverPacks(string? cacheRootAbs, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(cacheRootAbs) || !Directory.Exists(cacheRootAbs))
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();

        string[] baseDirs = [cacheRootAbs, Path.Combine(cacheRootAbs, PacksSubdir)];
        string[] modDirs = [Path.Combine(cacheRootAbs, ModsSubdir), Path.Combine(cacheRootAbs, PacksSubdir, ModsSubdir)];

        AppendSortedPacks(baseDirs, seen, ordered, warn);
        AppendSortedPacks(modDirs, seen, ordered, warn);
        return ordered;
    }

    public static IReadOnlyList<string> DiscoverStagePacks(string? cacheRootAbs, string stagePrefix, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(stagePrefix))
            return [];

        var all = DiscoverPacks(cacheRootAbs, warn);
        if (all.Count == 0)
            return [];

        string gardenPrefix = "garden_" + stagePrefix;
        string vanillaPrefix = VanillaPrefix + stagePrefix;
        var matched = new List<string>();
        for (int i = 0; i < all.Count; i++)
        {
            string fileName = Path.GetFileName(all[i]);
            if (MatchesStageFileName(fileName, stagePrefix)
                || MatchesStageFileName(fileName, gardenPrefix)
                || MatchesStageFileName(fileName, vanillaPrefix))
                matched.Add(all[i]);
        }
        return matched;
    }

    public static IReadOnlyList<string> DiscoverWorldspacePacks(string? cacheRootAbs, string worldspaceName, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(worldspaceName))
            return [];
        return DiscoverStagePacks(cacheRootAbs, "world_" + worldspaceName.Trim(), warn);
    }

    public static IReadOnlyList<string> PackFamily(string dirAbs, string packFileName)
    {
        if (!Directory.Exists(dirAbs)) return [];
        string stem = Path.GetFileNameWithoutExtension(packFileName);
        return Directory.EnumerateFiles(dirAbs, "*" + Extension).Where(p => PackGeneration(stem, Path.GetFileName(p)) >= 0).ToList();
    }

    public static string NextPackName(string packFileName, IEnumerable<string> existingPacks)
    {
        string stem = Path.GetFileNameWithoutExtension(packFileName);
        int highest = existingPacks.Select(p => PackGeneration(stem, Path.GetFileName(p))).DefaultIfEmpty(-1).Max();
        return highest < 0 ? packFileName : $"{stem}_r{highest + 1:D4}{Extension}";
    }

    public static IEnumerable<string> Replaced(IEnumerable<string> packs, IEnumerable<string> written, Func<string, IEnumerable<string>?> entries)
    {
        var rewritten = written.SelectMany(p => entries(p) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return packs.Where(p => entries(p) is not { } held || held.All(rewritten.Contains));
    }

    public static bool DeleteAllBut(IEnumerable<string> packs, IEnumerable<string> keep, Action<string>? warn = null)
    {
        var kept = keep.Where(k => !string.IsNullOrWhiteSpace(k)).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (kept.Count == 0) return true;
        bool removedAll = true;
        foreach (string pack in packs)
        {
            if (kept.Contains(Path.GetFullPath(pack))) continue;
            try { File.Delete(pack); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                removedAll = false;
                warn?.Invoke($"could not remove replaced pack '{pack}': {ex.Message}");
            }
        }
        return removedAll;
    }

    private static int PackGeneration(string stem, string fileName)
    {
        var match = Regex.Match(fileName, $@"^{Regex.Escape(stem)}(?:_r(\d{{4}}))?(?:_\d+)?\.gpak$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return -1;
        return match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
    }

    private static bool MatchesStageFileName(string fileName, string prefix)
    {
        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;
        if (fileName.Length == prefix.Length + Extension.Length)
            return fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
        char next = fileName[prefix.Length];
        return next is '_' or '-' or '.';
    }

    private static void AppendSortedPacks(string[] directories, HashSet<string> seen, List<string> target, Action<string>? warn)
    {
        var tier = new List<string>();
        for (int i = 0; i < directories.Length; i++)
        {
            string dir = directories[i];
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.gpak", SearchOption.TopDirectoryOnly))
                {
                    if (!file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string full = Path.GetFullPath(file);
                    if (seen.Add(full))
                        tier.Add(full);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warn?.Invoke($"Could not enumerate .gpak directory '{dir}': {ex.Message}");
            }
        }

        tier.Sort(ComparePackPaths);
        target.AddRange(tier);
    }

    private static int ComparePackPaths(string left, string right)
    {
        int byName = PathNameOrder.Compare(Path.GetFileName(left), Path.GetFileName(right));
        if (byName != 0) return byName;
        int byNameOrdinal = string.CompareOrdinal(Path.GetFileName(left), Path.GetFileName(right));
        if (byNameOrdinal != 0) return byNameOrdinal;
        return string.CompareOrdinal(left, right);
    }
}

public static class GpakArchiveInspector
{
    public const uint HeaderMagic = 0x4B415047u;
    public const uint FooterMagic = 0x54464B47u;
    public const ushort FormatVersionV1 = 1;
    public const ushort HeaderSize = 64;
    public const int FooterSize = 64;
    public const uint HeaderFlagFinalized = 1u << 0;
    public const uint HeaderFlagDelta = 1u << 1;

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private readonly record struct ParsedHeader(
        ushort Version,
        uint Flags,
        uint ChunkIndex,
        ulong FooterOffset,
        ulong TocOffset,
        ulong BlobCount,
        ulong EntryCount);

    private readonly record struct ParsedFooter(
        ulong BlobTableOffset,
        ulong EntryTableOffset,
        ulong StringTableOffset,
        ulong StringTableSize,
        ulong HashTableOffset,
        ulong HashBucketCount,
        uint TocCrc32);

    public static Func<string, bool, bool>? VerifyHook { get; set; }

    private const int BlobRecordSize = 64;
    private const int EntryRecordSize = 32;
    private const int HashBucketSize = 16;
    private const uint InvalidIndex = 0xFFFFFFFFu;
    private const byte CodecRaw = 0;
    private const byte CodecZstd = 1;
    private const ulong MaxTocBytes = 256UL * 1024 * 1024;
    private const ulong MaxRawEntryBytes = 64UL * 1024 * 1024;

    public static Func<string, GpakArchiveSummary?>? InspectHook { get; set; }

    public static bool Verify(string path, bool verifyBlobs = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (VerifyHook is { } hook)
            return hook(path, verifyBlobs);
        return InspectBinaryHeaderAndFooter(path) is not null;
    }

    public static GpakArchiveSummary? Inspect(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (InspectHook is { } hook)
            return hook(path);
        return InspectBinaryHeaderAndFooter(path);
    }

    public static GpakArchiveSummary? InspectBinaryHeaderAndFooter(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < HeaderSize + FooterSize) return null;

            if (!TryReadHeader(fs, (ulong)fs.Length, out var header)) return null;
            if (!TryReadFooter(fs, header.FooterOffset, out var footer)) return null;
            if (!ValidateLayout(header, footer)) return null;

            return new GpakArchiveSummary(
                Version: header.Version,
                ChunkIndex: header.ChunkIndex,
                IsDelta: (header.Flags & HeaderFlagDelta) != 0,
                MountPrefix: "",
                EntryCount: (long)header.EntryCount,
                BlobCount: (long)header.BlobCount,
                TotalUncompressedBytes: 0,
                TotalCompressedBytes: (long)(header.TocOffset - HeaderSize));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool TryReadHeader(Stream fs, ulong fileLength, out ParsedHeader parsed)
    {
        parsed = default;
        Span<byte> buf = stackalloc byte[HeaderSize];
        if (!ReadExact(fs, buf)) return false;

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf[0..4]);
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(buf[4..6]);
        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(buf[6..8]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(buf[8..12]);
        uint chunkIndex = BinaryPrimitives.ReadUInt32LittleEndian(buf[12..16]);
        ulong footerOffset = BinaryPrimitives.ReadUInt64LittleEndian(buf[16..24]);
        ulong tocOffset = BinaryPrimitives.ReadUInt64LittleEndian(buf[24..32]);
        ulong blobCount = BinaryPrimitives.ReadUInt64LittleEndian(buf[32..40]);
        ulong entryCount = BinaryPrimitives.ReadUInt64LittleEndian(buf[40..48]);
        uint headerCrc = BinaryPrimitives.ReadUInt32LittleEndian(buf[60..64]);

        if (magic != HeaderMagic || version != FormatVersionV1 || headerSize != HeaderSize)
            return false;
        if ((flags & HeaderFlagFinalized) == 0 || ComputeCrc32(buf[..60]) != headerCrc)
            return false;
        if (footerOffset != fileLength - FooterSize || tocOffset < HeaderSize || tocOffset > footerOffset)
            return false;
        if (blobCount > long.MaxValue || entryCount > long.MaxValue)
            return false;

        parsed = new ParsedHeader(version, flags, chunkIndex, footerOffset, tocOffset, blobCount, entryCount);
        return true;
    }

    private static bool TryReadFooter(Stream fs, ulong footerOffset, out ParsedFooter parsed)
    {
        parsed = default;
        fs.Seek((long)footerOffset, SeekOrigin.Begin);
        Span<byte> buf = stackalloc byte[FooterSize];
        if (!ReadExact(fs, buf)) return false;

        uint footerVersion = BinaryPrimitives.ReadUInt32LittleEndian(buf[52..56]);
        uint footerMagic = BinaryPrimitives.ReadUInt32LittleEndian(buf[56..60]);
        uint footerCrc = BinaryPrimitives.ReadUInt32LittleEndian(buf[60..64]);

        if (footerMagic != FooterMagic || footerVersion != FormatVersionV1 || ComputeCrc32(buf[..60]) != footerCrc)
            return false;

        parsed = new ParsedFooter(
            BlobTableOffset: BinaryPrimitives.ReadUInt64LittleEndian(buf[0..8]),
            EntryTableOffset: BinaryPrimitives.ReadUInt64LittleEndian(buf[8..16]),
            StringTableOffset: BinaryPrimitives.ReadUInt64LittleEndian(buf[16..24]),
            StringTableSize: BinaryPrimitives.ReadUInt64LittleEndian(buf[24..32]),
            HashTableOffset: BinaryPrimitives.ReadUInt64LittleEndian(buf[32..40]),
            HashBucketCount: BinaryPrimitives.ReadUInt64LittleEndian(buf[40..48]),
            TocCrc32: BinaryPrimitives.ReadUInt32LittleEndian(buf[48..52]));
        return true;
    }

    private static bool ValidateLayout(ParsedHeader header, ParsedFooter footer)
    {
        if (footer.BlobTableOffset != header.TocOffset) return false;
        if (footer.EntryTableOffset < footer.BlobTableOffset) return false;
        if (footer.StringTableOffset < footer.EntryTableOffset) return false;
        if (footer.StringTableSize > header.FooterOffset - footer.StringTableOffset) return false;
        ulong stringTableEnd = footer.StringTableOffset + footer.StringTableSize;
        return footer.HashTableOffset >= stringTableEnd && footer.HashTableOffset <= header.FooterOffset;
    }

    public static byte[]? TryReadRawEntry(string path, string virtualPath) =>
        ReadEntry(path, virtualPath, readPayload: true, decompressZstd: null);

    public static byte[]? TryReadEntry(string path, string virtualPath, Func<byte[], int, byte[]>? decompressZstd) =>
        ReadEntry(path, virtualPath, readPayload: true, decompressZstd);

    public static bool HasEntry(string path, string virtualPath) =>
        ReadEntry(path, virtualPath, readPayload: false, decompressZstd: null) != null;

    public static bool? ProbeEntry(string path, string virtualPath)
    {
        try
        {
            byte[]? hit = ReadEntryCore(path, virtualPath, readPayload: false, decompressZstd: null, out bool damaged);
            return damaged ? null : hit != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static string LegacyChunkPath(string packAbs) => Path.ChangeExtension(packAbs, null) + "_01.gpak";

    public static bool LegacyChunkCleared(string packAbs, params string[] entries)
    {
        string legacy = LegacyChunkPath(packAbs);
        if (!File.Exists(legacy)) return true;
        foreach (string entry in entries)
            if (ProbeEntry(legacy, entry) != false) return false;
        return true;
    }

    private static byte[]? ReadEntry(string path, string virtualPath, bool readPayload, Func<byte[], int, byte[]>? decompressZstd)
    {
        try
        {
            return ReadEntryCore(path, virtualPath, readPayload, decompressZstd, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static byte[]? ReadEntryCore(string path, string virtualPath, bool readPayload, Func<byte[], int, byte[]>? decompressZstd, out bool damaged)
    {
        damaged = false;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        damaged = true;
        if (fs.Length < HeaderSize + FooterSize) return null;
        if (!TryReadHeader(fs, (ulong)fs.Length, out var header)) return null;
        if (!TryReadFooter(fs, header.FooterOffset, out var footer) || !ValidateLayout(header, footer)) return null;
        ulong tocLength = header.FooterOffset - header.TocOffset;
        if (tocLength > MaxTocBytes) return null;
        var toc = new byte[tocLength];
        fs.Seek((long)header.TocOffset, SeekOrigin.Begin);
        if (!ReadExact(fs, toc) || ComputeCrc32(toc) != footer.TocCrc32) return null;
        damaged = false;
        var layout = new TocLayout(toc, header, footer);
        long blobIndex = FindBlobIndex(layout, System.Text.Encoding.UTF8.GetBytes(virtualPath));
        if (blobIndex < 0) return null;
        return readPayload ? ReadBlob(fs, layout, (ulong)blobIndex, decompressZstd) : Array.Empty<byte>();
    }

    public static ulong Fnv1a64(ReadOnlySpan<byte> data)
    {
        ulong hash = 0xcbf29ce484222325UL;
        for (int i = 0; i < data.Length; i++)
            hash = (hash ^ data[i]) * 0x100000001b3UL;
        return hash;
    }

    private readonly record struct TocLayout(byte[] Toc, ParsedHeader Header, ParsedFooter Footer)
    {
        public ulong Relative(ulong absolute) => absolute - Header.TocOffset;
    }

    private static long FindBlobIndex(TocLayout layout, byte[] key)
    {
        ulong buckets = layout.Footer.HashBucketCount;
        if (buckets == 0 || (buckets & (buckets - 1)) != 0) return -1;
        ulong hashStart = layout.Relative(layout.Footer.HashTableOffset);
        if (buckets > (ulong)layout.Toc.Length / HashBucketSize || hashStart + buckets * HashBucketSize > (ulong)layout.Toc.Length) return -1;
        ulong hash = Fnv1a64(key);
        for (ulong probe = 0; probe < buckets; probe++)
        {
            var bucket = layout.Toc.AsSpan((int)(hashStart + ((hash + probe) & (buckets - 1)) * HashBucketSize), HashBucketSize);
            uint entryIndex = BinaryPrimitives.ReadUInt32LittleEndian(bucket[8..12]);
            if (entryIndex == InvalidIndex) return -1;
            if (BinaryPrimitives.ReadUInt64LittleEndian(bucket[0..8]) != hash || entryIndex >= layout.Header.EntryCount) continue;
            long blob = MatchEntry(layout, entryIndex, key);
            if (blob != -2) return blob;
        }
        return -1;
    }

    private static long MatchEntry(TocLayout layout, uint entryIndex, byte[] key)
    {
        ulong at = layout.Relative(layout.Footer.EntryTableOffset) + (ulong)entryIndex * EntryRecordSize;
        if (at + EntryRecordSize > layout.Relative(layout.Footer.StringTableOffset)) return -1;
        var record = layout.Toc.AsSpan((int)at, EntryRecordSize);
        ulong pathOffset = BinaryPrimitives.ReadUInt64LittleEndian(record[8..16]);
        uint pathLength = BinaryPrimitives.ReadUInt32LittleEndian(record[16..20]);
        if (pathLength != key.Length || pathLength > layout.Footer.StringTableSize || pathOffset > layout.Footer.StringTableSize - pathLength) return -2;
        ulong pathStart = layout.Relative(layout.Footer.StringTableOffset) + pathOffset;
        if (!layout.Toc.AsSpan((int)pathStart, (int)pathLength).SequenceEqual(key)) return -2;
        uint blobIndex = BinaryPrimitives.ReadUInt32LittleEndian(record[20..24]);
        return blobIndex == InvalidIndex || blobIndex >= layout.Header.BlobCount ? -1 : blobIndex;
    }

    private readonly record struct BlobRecord(ulong DataOffset, ulong Stored, ulong Size, byte Codec, uint ExpectedCrc);

    private static byte[]? ReadBlob(Stream fs, TocLayout layout, ulong blobIndex, Func<byte[], int, byte[]>? decompressZstd)
    {
        if (!TryReadBlobRecord(layout, blobIndex, out var blob)) return null;
        if (!IsBlobRecordSupported(blob, layout.Header.TocOffset, decompressZstd)) return null;
        if (blob.Stored == 0)
            return blob.ExpectedCrc == ComputeCrc32(ReadOnlySpan<byte>.Empty) ? Array.Empty<byte>() : null;
        var payload = new byte[blob.Stored];
        fs.Seek((long)blob.DataOffset, SeekOrigin.Begin);
        if (!ReadExact(fs, payload)) return null;
        return DecodeBlobPayload(blob, payload, decompressZstd);
    }

    private static bool TryReadBlobRecord(TocLayout layout, ulong blobIndex, out BlobRecord blob)
    {
        blob = default;
        ulong at = blobIndex * BlobRecordSize;
        if (at + BlobRecordSize > layout.Relative(layout.Footer.EntryTableOffset)) return false;
        var record = layout.Toc.AsSpan((int)at, BlobRecordSize);
        blob = new BlobRecord(
            DataOffset: BinaryPrimitives.ReadUInt64LittleEndian(record[32..40]),
            Stored: BinaryPrimitives.ReadUInt64LittleEndian(record[40..48]),
            Size: BinaryPrimitives.ReadUInt64LittleEndian(record[48..56]),
            Codec: record[56],
            ExpectedCrc: BinaryPrimitives.ReadUInt32LittleEndian(record[60..64]));
        return true;
    }

    private static bool IsBlobRecordSupported(in BlobRecord blob, ulong tocOffset, Func<byte[], int, byte[]>? decompressZstd)
    {
        if (blob.Size > MaxRawEntryBytes || blob.Stored > MaxRawEntryBytes) return false;
        if (blob.Codec == CodecRaw)
        {
            if (blob.Stored != blob.Size) return false;
        }
        else if (blob.Codec != CodecZstd || decompressZstd == null || blob.Stored == 0)
        {
            return false;
        }
        if (blob.Stored == 0) return true;
        return blob.DataOffset >= HeaderSize && blob.Stored <= tocOffset && blob.DataOffset <= tocOffset - blob.Stored;
    }

    private static byte[]? DecodeBlobPayload(in BlobRecord blob, byte[] payload, Func<byte[], int, byte[]>? decompressZstd)
    {
        if (ComputeCrc32(payload) != blob.ExpectedCrc) return null;
        if (blob.Codec == CodecRaw) return payload;
        var decompressed = decompressZstd!(payload, (int)blob.Size);
        return decompressed != null && (ulong)decompressed.Length == blob.Size ? decompressed : null;
    }

    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = (crc >> 8) ^ Crc32Table[(crc ^ data[i]) & 0xFF];
        return crc ^ 0xFFFFFFFFu;
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer[offset..]);
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }
}
