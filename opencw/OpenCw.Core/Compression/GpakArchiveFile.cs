using System.Buffers.Binary;
using System.Text;
using System.Text.Unicode;

namespace OpenCommonwealth.Services.Compression;

public readonly record struct GpakHeaderInfo(
    ushort Version,
    uint Flags,
    uint ChunkIndex,
    ulong FooterOffset,
    ulong TocOffset,
    ulong BlobCount,
    ulong EntryCount,
    uint MountPrefixOffset,
    uint MountPrefixLength,
    uint Reserved);

public readonly record struct GpakFooterInfo(
    ulong BlobTableOffset,
    ulong EntryTableOffset,
    ulong StringTableOffset,
    ulong StringTableSize,
    ulong HashTableOffset,
    ulong HashBucketCount,
    uint TocCrc32,
    uint Version,
    uint Magic);

public sealed record GpakArchiveInfo(
    GpakHeaderInfo Header,
    GpakFooterInfo Footer,
    string MountPrefix);

/// <summary>
/// Pure-C# reader and writer for the Godot GPAK v1 archive format (zero GodotSharp dependency).
/// Format layout matches GardenCore/gpak/gpak_format.h byte-for-byte.
/// </summary>
public static class GpakArchiveFile
{
    public const uint HeaderMagic = 0x4B415047u;
    public const uint FooterMagic = 0x54464B47u;
    public const ushort FormatVersionV1 = 1;
    public const ushort HeaderSize = 64;
    public const int FooterSize = 64;
    internal const int GenerationStampSize = HeaderSize + FooterSize;
    public const ulong BlobAlignment = 8UL;
    public const uint HeaderFlagFinalized = 1u << 0;
    public const uint HeaderFlagDelta = 1u << 1;
    public const uint HeaderFlagsKnownMask = HeaderFlagFinalized | HeaderFlagDelta;

    public const int BlobRecordSize = 64;
    public const int EntryRecordSize = 32;
    public const int HashBucketSize = 16;
    public const uint InvalidIndex = 0xFFFFFFFFu;
    public const byte CodecRaw = 0;
    public const byte CodecZstd = 1;
    public const uint EntryFlagTombstone = 1u << 0;
    public const uint EntryFlagsKnownMask = EntryFlagTombstone;
    public const int MaxPathLength = 4096;
    public const ulong MaxTocBytes = 256UL * 1024 * 1024;
    public const ulong MaxRawEntryBytes = 64UL * 1024 * 1024;

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    internal readonly record struct TocLayout(byte[] Toc, GpakHeaderInfo Header, GpakFooterInfo Footer)
    {
        public ulong Relative(ulong absolute) => absolute - Header.TocOffset;
    }

    private readonly record struct BlobRecord(ulong DataOffset, ulong Stored, ulong Size, byte Codec, uint ExpectedCrc);

    public static bool TryInspectHeaderAndFooter(string path, out GpakHeaderInfo header, out GpakFooterInfo footer)
    {
        header = default;
        footer = default;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < HeaderSize + FooterSize) return false;
            if (!TryReadHeader(fs, (ulong)fs.Length, out header, Span<byte>.Empty)) return false;
            if (!TryReadFooter(fs, header.FooterOffset, out footer, Span<byte>.Empty)) return false;
            return ValidateHeaderFooterLayout(header, footer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool TryReadInfo(string path, out GpakArchiveInfo? info)
    {
        info = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!TryReadValidatedToc(fs, out TocLayout layout, out _, Span<byte>.Empty, out _))
                return false;
            string mountPrefix = string.Empty;
            if (layout.Header.MountPrefixLength > 0)
            {
                ulong prefixStart = layout.Relative(layout.Footer.StringTableOffset) + layout.Header.MountPrefixOffset;
                ReadOnlySpan<byte> prefixBytes = layout.Toc.AsSpan((int)prefixStart, (int)layout.Header.MountPrefixLength);
                if (!IsValidUtf8NoNul(prefixBytes))
                    return false;
                mountPrefix = Encoding.UTF8.GetString(prefixBytes);
            }
            info = new GpakArchiveInfo(layout.Header, layout.Footer, mountPrefix);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static byte[]? TryReadEntryBytes(string path, string virtualPath, Func<byte[], int, byte[]>? decompressZstd = null)
    {
        try
        {
            return ReadEntryCore(path, virtualPath, readPayload: true, decompressZstd, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool HasEntry(string path, string virtualPath) =>
        ProbeEntry(path, virtualPath, out _) == true;

    public static bool? ProbeEntry(string path, string virtualPath, out bool damaged)
    {
        damaged = false;
        try
        {
            byte[]? hit = ReadEntryCore(path, virtualPath, readPayload: false, decompressZstd: null, out damaged);
            return damaged ? null : hit is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            damaged = true;
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool TryOpenIndex(string path, out GpakArchiveIndex? index)
    {
        index = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            string fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                return false;
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var generationStamp = new byte[GenerationStampSize];
            if (!TryReadValidatedToc(fs, out TocLayout layout, out _, generationStamp, out long fileLength))
                return false;
            index = new GpakArchiveIndex(fullPath, fileLength, generationStamp, layout);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static IReadOnlyList<string> ListEntries(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return Array.Empty<string>();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!TryReadValidatedToc(fs, out TocLayout layout, out _, Span<byte>.Empty, out _))
                return Array.Empty<string>();
            return ListEntriesFromLayout(layout) ?? Array.Empty<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Array.Empty<string>();
        }
    }

    internal static IReadOnlyList<string>? ListEntriesFromLayout(in TocLayout layout)
    {
        if (layout.Header.EntryCount == 0)
            return Array.Empty<string>();
        var results = new List<string>((int)layout.Header.EntryCount);
        ulong entryBase = layout.Relative(layout.Footer.EntryTableOffset);
        ulong stringBase = layout.Relative(layout.Footer.StringTableOffset);
        for (ulong i = 0; i < layout.Header.EntryCount; i++)
        {
            ReadOnlySpan<byte> rec = layout.Toc.AsSpan((int)(entryBase + i * EntryRecordSize), EntryRecordSize);
            uint entryFlags = BinaryPrimitives.ReadUInt32LittleEndian(rec[24..28]);
            uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(rec[28..32]);
            if ((entryFlags & ~EntryFlagsKnownMask) != 0 || reserved != 0)
                return null;
            if ((entryFlags & EntryFlagTombstone) != 0)
                continue;

            ulong pathHash = BinaryPrimitives.ReadUInt64LittleEndian(rec[0..8]);
            ulong pathOffset = BinaryPrimitives.ReadUInt64LittleEndian(rec[8..16]);
            uint pathLength = BinaryPrimitives.ReadUInt32LittleEndian(rec[16..20]);
            uint blobIndex = BinaryPrimitives.ReadUInt32LittleEndian(rec[20..24]);
            if (pathLength == 0 || pathLength > MaxPathLength || pathLength > layout.Footer.StringTableSize || pathOffset > layout.Footer.StringTableSize - pathLength)
                return null;
            ReadOnlySpan<byte> pathBytes = layout.Toc.AsSpan((int)(stringBase + pathOffset), (int)pathLength);
            if (!IsValidVirtualPath(pathBytes) || pathHash != Fnv1a64(pathBytes))
                return null;
            if (blobIndex >= layout.Header.BlobCount)
                return null;
            results.Add(Encoding.UTF8.GetString(pathBytes));
        }
        return results;
    }

    public static bool IsValidVirtualPath(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty || utf8.Length > MaxPathLength || !IsValidUtf8NoNul(utf8))
            return false;
        if (utf8[0] == (byte)'/' || utf8[^1] == (byte)'/')
            return false;

        int segStart = 0;
        for (int i = 0; i <= utf8.Length; i++)
        {
            if (i < utf8.Length && utf8[i] == (byte)'\\')
                return false;
            if (i == utf8.Length || utf8[i] == (byte)'/')
            {
                int segLen = i - segStart;
                if (segLen == 0)
                    return false;
                if (segLen == 1 && utf8[segStart] == (byte)'.')
                    return false;
                if (segLen == 2 && utf8[segStart] == (byte)'.' && utf8[segStart + 1] == (byte)'.')
                    return false;
                segStart = i + 1;
            }
        }
        return true;
    }

    public static ulong Fnv1a64(ReadOnlySpan<byte> data)
    {
        ulong hash = 0xcbf29ce484222325UL;
        for (int i = 0; i < data.Length; i++)
            hash = (hash ^ data[i]) * 0x100000001b3UL;
        return hash;
    }

    public static uint ComputeCrc32(ReadOnlySpan<byte> data) =>
        data.IsEmpty ? 0u : UpdateCrc32State(0xFFFFFFFFu, data) ^ 0xFFFFFFFFu;

    public static int ExtractMissing(string path, Func<string, string?> targetFor, Action<string, Action<string>> writeThenMove,
        Func<byte[], int, byte[]>? decompressZstd = null)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!TryReadValidatedToc(fs, out TocLayout layout, out _, Span<byte>.Empty, out _))
            throw new InvalidDataException($"'{path}' is damaged");
        var entries = ListEntriesFromLayout(layout) ?? throw new InvalidDataException($"'{path}' has an invalid entry table");
        var restored = new List<string>();
        try
        {
            foreach (string entry in entries)
            {
                if (targetFor(entry) is not { } target || File.Exists(target)) continue;
                long blob = FindBlobIndex(layout, Encoding.UTF8.GetBytes(entry));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                writeThenMove(target, temp =>
                {
                    using var output = File.Create(temp);
                    if (blob < 0 || !TryCopyBlob(fs, layout, (ulong)blob, output, decompressZstd))
                        throw new InvalidDataException($"'{path}' entry '{entry}' could not be read");
                });
                restored.Add(target);
            }
        }
        catch
        {
            foreach (var file in restored)
            {
                try { File.Delete(file); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"[gpak] could not remove the partly restored '{file}': {cleanup.Message}");
                }
            }
            throw;
        }
        return restored.Count;
    }

    private static bool TryCopyBlob(Stream fs, in TocLayout layout, ulong blobIndex, Stream output, Func<byte[], int, byte[]>? decompressZstd)
    {
        if (!TryReadBlobRecord(layout, blobIndex, out BlobRecord blob)) return false;
        if (blob.Codec != CodecRaw)
        {
            if (ReadBlob(fs, layout, blobIndex, decompressZstd) is not { } bytes) return false;
            output.Write(bytes);
            return true;
        }
        if (blob.Stored != blob.Size) return false;
        if (blob.Stored == 0) return blob.ExpectedCrc == 0u;
        if (blob.DataOffset < HeaderSize || blob.Stored > layout.Header.TocOffset || blob.DataOffset > layout.Header.TocOffset - blob.Stored)
            return false;
        var chunk = new byte[1 << 20];
        uint crc = 0xFFFFFFFFu;
        fs.Seek((long)blob.DataOffset, SeekOrigin.Begin);
        for (ulong left = blob.Stored; left > 0;)
        {
            int count = (int)Math.Min(left, (ulong)chunk.Length);
            if (!ReadExact(fs, chunk.AsSpan(0, count))) return false;
            crc = UpdateCrc32State(crc, chunk.AsSpan(0, count));
            output.Write(chunk, 0, count);
            left -= (ulong)count;
        }
        return (crc ^ 0xFFFFFFFFu) == blob.ExpectedCrc;
    }

    private static bool TryReadBlobRecord(in TocLayout layout, ulong blobIndex, out BlobRecord blob)
    {
        blob = default;
        ulong at = blobIndex * BlobRecordSize;
        if (at + BlobRecordSize > layout.Relative(layout.Footer.EntryTableOffset)) return false;
        ReadOnlySpan<byte> record = layout.Toc.AsSpan((int)at, BlobRecordSize);
        blob = new BlobRecord(
            BinaryPrimitives.ReadUInt64LittleEndian(record[32..40]),
            BinaryPrimitives.ReadUInt64LittleEndian(record[40..48]),
            BinaryPrimitives.ReadUInt64LittleEndian(record[48..56]),
            record[56],
            BinaryPrimitives.ReadUInt32LittleEndian(record[60..64]));
        return true;
    }

    private static byte[]? ReadEntryCore(
        string path,
        string virtualPath,
        bool readPayload,
        Func<byte[], int, byte[]>? decompressZstd,
        out bool damaged)
    {
        damaged = false;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!TryReadValidatedToc(fs, out TocLayout layout, out damaged, Span<byte>.Empty, out _))
            return null;
        long blobIndex = FindBlobIndex(layout, Encoding.UTF8.GetBytes(virtualPath));
        if (blobIndex < 0) return null;
        return readPayload ? ReadBlob(fs, layout, (ulong)blobIndex, decompressZstd) : Array.Empty<byte>();
    }

    internal static FileStream OpenPackReadStream(string packPath) =>
        new(packPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    internal static bool TryReadGenerationStamp(Stream fs, out long fileLength, Span<byte> stamp)
    {
        fileLength = fs.Length;
        if (fileLength < GenerationStampSize || stamp.Length < GenerationStampSize)
            return false;
        fs.Seek(0, SeekOrigin.Begin);
        if (!ReadExact(fs, stamp[..HeaderSize]))
            return false;
        fs.Seek(fileLength - FooterSize, SeekOrigin.Begin);
        return ReadExact(fs, stamp[HeaderSize..GenerationStampSize]);
    }

    private static bool TryReadValidatedToc(
        Stream fs,
        out TocLayout layout,
        out bool damaged,
        Span<byte> generationStamp,
        out long fileLength)
    {
        layout = default;
        damaged = true;
        fileLength = fs.Length;
        Span<byte> rawHeader = generationStamp.IsEmpty ? Span<byte>.Empty : generationStamp[..HeaderSize];
        Span<byte> rawFooter = generationStamp.IsEmpty ? Span<byte>.Empty : generationStamp[HeaderSize..GenerationStampSize];
        if (fileLength < GenerationStampSize
            || !TryReadHeader(fs, (ulong)fileLength, out GpakHeaderInfo header, rawHeader)
            || !TryReadFooter(fs, header.FooterOffset, out GpakFooterInfo footer, rawFooter)
            || !ValidateFullLayoutBounds(header, footer))
            return false;

        ulong tocLength = header.FooterOffset - header.TocOffset;
        if (tocLength > MaxTocBytes)
            return false;

        var toc = new byte[tocLength];
        fs.Seek((long)header.TocOffset, SeekOrigin.Begin);
        if (!ReadExact(fs, toc) || ComputeCrc32(toc) != footer.TocCrc32)
            return false;

        damaged = false;
        layout = new TocLayout(toc, header, footer);
        return true;
    }

    private static bool TryReadHeader(Stream fs, ulong fileLength, out GpakHeaderInfo header, Span<byte> rawHeader)
    {
        header = default;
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
        uint mountPrefixOffset = BinaryPrimitives.ReadUInt32LittleEndian(buf[48..52]);
        uint mountPrefixLength = BinaryPrimitives.ReadUInt32LittleEndian(buf[52..56]);
        uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(buf[56..60]);
        uint headerCrc = BinaryPrimitives.ReadUInt32LittleEndian(buf[60..64]);

        if (magic != HeaderMagic || version != FormatVersionV1 || headerSize != HeaderSize) return false;
        if ((flags & HeaderFlagFinalized) == 0 || ComputeCrc32(buf[..60]) != headerCrc) return false;
        if (footerOffset != fileLength - FooterSize || tocOffset < HeaderSize || tocOffset > footerOffset) return false;
        if (blobCount > long.MaxValue || entryCount > long.MaxValue) return false;

        header = new GpakHeaderInfo(version, flags, chunkIndex, footerOffset, tocOffset, blobCount, entryCount, mountPrefixOffset, mountPrefixLength, reserved);
        if (!rawHeader.IsEmpty) buf.CopyTo(rawHeader);
        return true;
    }

    private static bool TryReadFooter(Stream fs, ulong footerOffset, out GpakFooterInfo footer, Span<byte> rawFooter)
    {
        footer = default;
        fs.Seek((long)footerOffset, SeekOrigin.Begin);
        Span<byte> buf = stackalloc byte[FooterSize];
        if (!ReadExact(fs, buf)) return false;

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(buf[52..56]);
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(buf[56..60]);
        uint footerCrc = BinaryPrimitives.ReadUInt32LittleEndian(buf[60..64]);
        if (magic != FooterMagic || version != FormatVersionV1 || ComputeCrc32(buf[..60]) != footerCrc) return false;

        footer = new GpakFooterInfo(
            BinaryPrimitives.ReadUInt64LittleEndian(buf[0..8]),
            BinaryPrimitives.ReadUInt64LittleEndian(buf[8..16]),
            BinaryPrimitives.ReadUInt64LittleEndian(buf[16..24]),
            BinaryPrimitives.ReadUInt64LittleEndian(buf[24..32]),
            BinaryPrimitives.ReadUInt64LittleEndian(buf[32..40]),
            BinaryPrimitives.ReadUInt64LittleEndian(buf[40..48]),
            BinaryPrimitives.ReadUInt32LittleEndian(buf[48..52]),
            version,
            magic);
        if (!rawFooter.IsEmpty) buf.CopyTo(rawFooter);
        return true;
    }

    private static bool ValidateHeaderFooterLayout(in GpakHeaderInfo header, in GpakFooterInfo footer)
    {
        if (footer.BlobTableOffset != header.TocOffset) return false;
        if (footer.EntryTableOffset < footer.BlobTableOffset) return false;
        if (footer.StringTableOffset < footer.EntryTableOffset) return false;
        if (footer.StringTableSize > header.FooterOffset - footer.StringTableOffset) return false;
        ulong stringTableEnd = footer.StringTableOffset + footer.StringTableSize;
        return footer.HashTableOffset >= stringTableEnd && footer.HashTableOffset <= header.FooterOffset;
    }

    private static bool ValidateFullLayoutBounds(in GpakHeaderInfo header, in GpakFooterInfo footer)
    {
        if ((header.Flags & ~HeaderFlagsKnownMask) != 0 || header.Reserved != 0) return false;
        if (header.BlobCount >= InvalidIndex || header.EntryCount >= InvalidIndex) return false;
        if (footer.Version != header.Version || footer.BlobTableOffset != header.TocOffset) return false;
        if (!ValidateTableSpan(footer.BlobTableOffset, header.BlobCount, BlobRecordSize, footer.EntryTableOffset)) return false;
        if (!ValidateTableSpan(footer.EntryTableOffset, header.EntryCount, EntryRecordSize, footer.StringTableOffset)) return false;
        if (!ValidateTableSpan(footer.StringTableOffset, footer.StringTableSize, 1UL, footer.HashTableOffset)) return false;
        bool bucketsOk = header.EntryCount == 0
            ? footer.HashBucketCount == 0
            : (IsPowerOfTwo(footer.HashBucketCount) && footer.HashBucketCount >= header.EntryCount);
        if (!bucketsOk || !ValidateTableSpan(footer.HashTableOffset, footer.HashBucketCount, HashBucketSize, header.FooterOffset))
            return false;
        return ValidateTableSpan(header.MountPrefixOffset, header.MountPrefixLength, 1UL, footer.StringTableSize);
    }

    private static bool ValidateTableSpan(ulong offset, ulong count, ulong elementSize, ulong limit) =>
        (count == 0 || elementSize <= ulong.MaxValue / count)
        && offset <= ulong.MaxValue - count * elementSize
        && offset + count * elementSize <= limit;

    internal static long FindBlobIndex(in TocLayout layout, ReadOnlySpan<byte> key)
    {
        ulong buckets = layout.Footer.HashBucketCount;
        if (buckets == 0 || !IsPowerOfTwo(buckets)) return -1;
        ulong hashStart = layout.Relative(layout.Footer.HashTableOffset);
        if (buckets > (ulong)layout.Toc.Length / HashBucketSize || hashStart + buckets * HashBucketSize > (ulong)layout.Toc.Length) return -1;
        ulong hash = Fnv1a64(key);
        for (ulong probe = 0; probe < buckets; probe++)
        {
            ReadOnlySpan<byte> bucket = layout.Toc.AsSpan((int)(hashStart + ((hash + probe) & (buckets - 1)) * HashBucketSize), HashBucketSize);
            uint entryIndex = BinaryPrimitives.ReadUInt32LittleEndian(bucket[8..12]);
            if (entryIndex == InvalidIndex) return -1;
            if (BinaryPrimitives.ReadUInt64LittleEndian(bucket[0..8]) != hash || entryIndex >= layout.Header.EntryCount) continue;
            long blob = MatchEntry(layout, entryIndex, key);
            if (blob != -2) return blob;
        }
        return -1;
    }

    private static long MatchEntry(in TocLayout layout, uint entryIndex, ReadOnlySpan<byte> key)
    {
        ulong at = layout.Relative(layout.Footer.EntryTableOffset) + (ulong)entryIndex * EntryRecordSize;
        if (at + EntryRecordSize > layout.Relative(layout.Footer.StringTableOffset)) return -1;
        ReadOnlySpan<byte> record = layout.Toc.AsSpan((int)at, EntryRecordSize);
        ulong pathOffset = BinaryPrimitives.ReadUInt64LittleEndian(record[8..16]);
        uint pathLength = BinaryPrimitives.ReadUInt32LittleEndian(record[16..20]);
        if (pathLength != key.Length || pathLength > layout.Footer.StringTableSize || pathOffset > layout.Footer.StringTableSize - pathLength) return -2;
        ulong pathStart = layout.Relative(layout.Footer.StringTableOffset) + pathOffset;
        if (!layout.Toc.AsSpan((int)pathStart, (int)pathLength).SequenceEqual(key)) return -2;
        uint blobIndex = BinaryPrimitives.ReadUInt32LittleEndian(record[20..24]);
        return blobIndex == InvalidIndex || blobIndex >= layout.Header.BlobCount ? -1 : blobIndex;
    }

    internal static byte[]? ReadBlob(Stream fs, in TocLayout layout, ulong blobIndex, Func<byte[], int, byte[]>? decompressZstd)
    {
        if (!TryReadBlobRecord(layout, blobIndex, out BlobRecord blob)) return null;
        if (blob.Size > MaxRawEntryBytes || blob.Stored > MaxRawEntryBytes) return null;
        if (blob.Codec == CodecRaw ? blob.Stored != blob.Size : (blob.Codec != CodecZstd || decompressZstd is null || blob.Stored == 0))
            return null;
        if (blob.Stored == 0)
            return blob.ExpectedCrc == 0u ? Array.Empty<byte>() : null;
        if (blob.DataOffset < HeaderSize || blob.Stored > layout.Header.TocOffset || blob.DataOffset > layout.Header.TocOffset - blob.Stored)
            return null;

        var payload = new byte[blob.Stored];
        fs.Seek((long)blob.DataOffset, SeekOrigin.Begin);
        if (!ReadExact(fs, payload) || ComputeCrc32(payload) != blob.ExpectedCrc) return null;
        if (blob.Codec == CodecRaw) return payload;
        byte[]? decompressed = decompressZstd!(payload, (int)blob.Size);
        return decompressed is not null && (ulong)decompressed.Length == blob.Size ? decompressed : null;
    }

    internal static void EncodeHeader(in GpakHeaderInfo h, Span<byte> buf)
    {
        buf.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(buf[0..4], HeaderMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(buf[4..6], h.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(buf[6..8], HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[8..12], h.Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[12..16], h.ChunkIndex);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[16..24], h.FooterOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[24..32], h.TocOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[32..40], h.BlobCount);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[40..48], h.EntryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[48..52], h.MountPrefixOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[52..56], h.MountPrefixLength);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[56..60], h.Reserved);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[60..64], ComputeCrc32(buf[..60]));
    }

    internal static void EncodeFooter(in GpakFooterInfo f, Span<byte> buf)
    {
        buf.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(buf[0..8], f.BlobTableOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[8..16], f.EntryTableOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[16..24], f.StringTableOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[24..32], f.StringTableSize);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[32..40], f.HashTableOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[40..48], f.HashBucketCount);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[48..52], f.TocCrc32);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[52..56], f.Version);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[56..60], f.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[60..64], ComputeCrc32(buf[..60]));
    }

    private static bool IsValidUtf8NoNul(ReadOnlySpan<byte> bytes) =>
        !bytes.Contains((byte)0) && Utf8.IsValid(bytes);

    private static bool IsPowerOfTwo(ulong value) => value != 0 && (value & (value - 1UL)) == 0;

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

    internal static uint UpdateCrc32State(uint crc, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
            crc = (crc >> 8) ^ Crc32Table[(crc ^ data[i]) & 0xFF];
        return crc;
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

public sealed class GpakArchiveIndex
{
    private readonly GpakArchiveFile.TocLayout _layout;
    private readonly byte[] _generationStamp;

    internal GpakArchiveIndex(
        string packPath,
        long fileLength,
        byte[] generationStamp,
        GpakArchiveFile.TocLayout layout)
    {
        PackPath = packPath;
        FileLength = fileLength;
        _generationStamp = generationStamp;
        _layout = layout;
    }

    public string PackPath { get; }
    public long FileLength { get; }
    public GpakHeaderInfo Header => _layout.Header;
    public GpakFooterInfo Footer => _layout.Footer;

    public bool MatchesGeneration(long fileLength, ReadOnlySpan<byte> generationStamp) =>
        FileLength == fileLength
        && generationStamp.Length == _generationStamp.Length
        && generationStamp.SequenceEqual(_generationStamp);

    public bool IsCurrent(string path)
    {
        if (string.IsNullOrWhiteSpace(PackPath)
            || !string.Equals(
                PackPath,
                path,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return false;
        try
        {
            using var fs = GpakArchiveFile.OpenPackReadStream(PackPath);
            Span<byte> stamp = stackalloc byte[GpakArchiveFile.GenerationStampSize];
            return GpakArchiveFile.TryReadGenerationStamp(fs, out long fileLength, stamp)
                && MatchesGeneration(fileLength, stamp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public byte[]? TryReadEntryBytes(string virtualPath, Func<byte[], int, byte[]>? decompressZstd, out bool stale)
    {
        stale = false;
        try
        {
            if (string.IsNullOrWhiteSpace(PackPath) || !File.Exists(PackPath))
            {
                stale = true;
                return null;
            }
            using var fs = GpakArchiveFile.OpenPackReadStream(PackPath);
            Span<byte> stamp = stackalloc byte[GpakArchiveFile.GenerationStampSize];
            if (!GpakArchiveFile.TryReadGenerationStamp(fs, out long fileLength, stamp)
                || !MatchesGeneration(fileLength, stamp))
            {
                stale = true;
                return null;
            }
            long blobIndex = GpakArchiveFile.FindBlobIndex(_layout, Encoding.UTF8.GetBytes(virtualPath));
            if (blobIndex < 0)
                return null;
            return GpakArchiveFile.ReadBlob(fs, _layout, (ulong)blobIndex, decompressZstd);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public byte[]?[]? TryReadEntriesBatch(IReadOnlyList<string> virtualPaths, Func<byte[], int, byte[]>? decompressZstd, out bool stale)
    {
        stale = false;
        ArgumentNullException.ThrowIfNull(virtualPaths);
        try
        {
            if (string.IsNullOrWhiteSpace(PackPath) || !File.Exists(PackPath))
            {
                stale = true;
                return null;
            }
            using var fs = GpakArchiveFile.OpenPackReadStream(PackPath);
            Span<byte> stamp = stackalloc byte[GpakArchiveFile.GenerationStampSize];
            if (!GpakArchiveFile.TryReadGenerationStamp(fs, out long fileLength, stamp)
                || !MatchesGeneration(fileLength, stamp))
            {
                stale = true;
                return null;
            }
            var results = new byte[]?[virtualPaths.Count];
            byte[] pathScratch = Array.Empty<byte>();
            for (int i = 0; i < virtualPaths.Count; i++)
            {
                string path = virtualPaths[i];
                int maxBytes = Encoding.UTF8.GetMaxByteCount(path.Length);
                if (pathScratch.Length < maxBytes)
                    pathScratch = new byte[Math.Max(maxBytes, 256)];
                int written = Encoding.UTF8.GetBytes(path, pathScratch);
                long blobIndex = GpakArchiveFile.FindBlobIndex(_layout, pathScratch.AsSpan(0, written));
                if (blobIndex >= 0)
                    results[i] = GpakArchiveFile.ReadBlob(fs, _layout, (ulong)blobIndex, decompressZstd);
            }
            return results;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool HasValidEntries => GpakArchiveFile.ListEntriesFromLayout(_layout) != null;

    public IReadOnlyList<string> ListEntries() =>
        GpakArchiveFile.ListEntriesFromLayout(_layout) ?? Array.Empty<string>();
}
