using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services.Compression;

public readonly record struct GpakWriteEntry(string VirtualPath, ReadOnlyMemory<byte> Bytes, bool Compress = false, string? SourcePath = null);

/// <summary>
/// Pure-C# writer for the Godot GPAK v1 archive format (zero GodotSharp dependency).
/// Format layout matches GardenCore/gpak/gpak_format.h byte-for-byte.
/// </summary>
public static class GpakArchiveWriter
{
    private static readonly byte[] ZeroPad = new byte[GpakArchiveFile.BlobAlignment];

    private readonly struct BlobKey : IEquatable<BlobKey>
    {
        private readonly ulong _h0;
        private readonly ulong _h1;
        private readonly ulong _h2;
        private readonly ulong _h3;
        private readonly ulong _uncompressedSize;
        private readonly byte _codec;

        public BlobKey(ReadOnlySpan<byte> sha256, ulong uncompressedSize, byte codec)
        {
            _h0 = BinaryPrimitives.ReadUInt64LittleEndian(sha256[0..8]);
            _h1 = BinaryPrimitives.ReadUInt64LittleEndian(sha256[8..16]);
            _h2 = BinaryPrimitives.ReadUInt64LittleEndian(sha256[16..24]);
            _h3 = BinaryPrimitives.ReadUInt64LittleEndian(sha256[24..32]);
            _uncompressedSize = uncompressedSize;
            _codec = codec;
        }

        public bool Equals(BlobKey other) =>
            _h0 == other._h0 && _h1 == other._h1 && _h2 == other._h2 && _h3 == other._h3
            && _uncompressedSize == other._uncompressedSize && _codec == other._codec;

        public override bool Equals(object? obj) => obj is BlobKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_h0, _h1, _h2, _h3, _uncompressedSize, _codec);
    }

    private sealed class PendingEntry
    {
        public required byte[] PathUtf8 { get; init; }
        public required ulong PathHash { get; init; }
        public required uint BlobIndex { get; set; }
    }

    public static void Write(
        string outputPath,
        IReadOnlyList<GpakWriteEntry> entries,
        string mountPrefix = "",
        uint chunkIndex = 0,
        bool isDelta = false,
        Func<ReadOnlyMemory<byte>, byte[]?>? compressZstd = null) =>
        WriteWithTocLimit(outputPath, entries, mountPrefix, chunkIndex, isDelta, compressZstd, GpakArchiveFile.MaxTocBytes);

    internal static void WriteWithTocLimit(
        string outputPath,
        IReadOnlyList<GpakWriteEntry> entries,
        string mountPrefix,
        uint chunkIndex,
        bool isDelta,
        Func<ReadOnlyMemory<byte>, byte[]?>? compressZstd,
        ulong maxTocBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(entries);

        string prefix = mountPrefix ?? string.Empty;
        byte[] prefixUtf8 = EncodeUtf8NoNul(prefix, nameof(mountPrefix));

        string fullPath = Path.GetFullPath(outputPath);
        string? parentDir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        string tempPath = $"{fullPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            WriteArchiveToStream(tempPath, entries, prefixUtf8, chunkIndex, isDelta, compressZstd, maxTocBytes);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    internal static ulong ComputeTocBytes(ulong blobCount, ulong entryCount, ulong totalStringBytes)
    {
        ulong bucketCount = ComputeHashBucketCount(entryCount);
        return checked(
            blobCount * GpakArchiveFile.BlobRecordSize
            + entryCount * GpakArchiveFile.EntryRecordSize
            + totalStringBytes
            + bucketCount * GpakArchiveFile.HashBucketSize);
    }

    internal static void ValidateTocSize(ulong blobCount, ulong entryCount, ulong totalStringBytes, ulong maxTocBytes)
    {
        ulong tocBytes;
        try
        {
            tocBytes = ComputeTocBytes(blobCount, entryCount, totalStringBytes);
        }
        catch (OverflowException ex)
        {
            throw new InvalidOperationException($"GPAK table of contents exceeds maximum size of {maxTocBytes} bytes.", ex);
        }
        if (tocBytes > maxTocBytes)
            throw new InvalidOperationException($"GPAK table of contents ({tocBytes} bytes) exceeds maximum size of {maxTocBytes} bytes.");
    }

    private static void WriteArchiveToStream(
        string tempPath,
        IReadOnlyList<GpakWriteEntry> entries,
        byte[] prefixUtf8,
        uint chunkIndex,
        bool isDelta,
        Func<ReadOnlyMemory<byte>, byte[]?>? compressZstd,
        ulong maxTocBytes)
    {
        var blobs = new List<byte[]>();
        var dedup = new Dictionary<BlobKey, uint>();
        var pendingEntries = new List<PendingEntry>(entries.Count);
        var pathToEntry = new Dictionary<string, int>(StringComparer.Ordinal);
        long stringBytes = prefixUtf8.Length;

        using var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        Span<byte> provisional = stackalloc byte[GpakArchiveFile.HeaderSize];
        GpakArchiveFile.EncodeHeader(
            new GpakHeaderInfo(GpakArchiveFile.FormatVersionV1, 0, chunkIndex, 0, 0, 0, 0, 0, 0, 0),
            provisional);
        fs.Write(provisional);

        ulong cursor = GpakArchiveFile.HeaderSize;
        for (int i = 0; i < entries.Count; i++)
        {
            GpakWriteEntry item = entries[i];
            byte[] pathUtf8 = EncodeUtf8NoNul(item.VirtualPath ?? string.Empty, nameof(entries));
            if (!GpakArchiveFile.IsValidVirtualPath(pathUtf8))
                throw new ArgumentException($"Invalid GPAK virtual path '{item.VirtualPath}'.", nameof(entries));
            ReadOnlyMemory<byte> bytes = item.Bytes;
            string? streamPath = item.SourcePath;
            if (streamPath is not null && item.Compress && (ulong)new FileInfo(streamPath).Length <= GpakArchiveFile.MaxRawEntryBytes)
            {
                bytes = File.ReadAllBytes(streamPath);
                streamPath = null;
            }
            if ((ulong)bytes.Length > GpakArchiveFile.MaxRawEntryBytes)
                throw new ArgumentException(
                    $"GPAK entry '{item.VirtualPath}' exceeds maximum raw size of {GpakArchiveFile.MaxRawEntryBytes} bytes.",
                    nameof(entries));

            uint blobIndex = streamPath is null
                ? WriteOrDedupBlob(fs, bytes, item.Compress, compressZstd, blobs, dedup, ref cursor)
                : StreamOrDedupBlob(fs, streamPath, blobs, dedup, ref cursor);
            if (pathToEntry.TryGetValue(item.VirtualPath!, out int existingIndex))
            {
                pendingEntries[existingIndex].BlobIndex = blobIndex;
            }
            else
            {
                pathToEntry[item.VirtualPath!] = pendingEntries.Count;
                pendingEntries.Add(new PendingEntry
                {
                    PathUtf8 = pathUtf8,
                    PathHash = GpakArchiveFile.Fnv1a64(pathUtf8),
                    BlobIndex = blobIndex,
                });
                stringBytes += pathUtf8.Length;
            }
        }

        if ((ulong)blobs.Count >= GpakArchiveFile.InvalidIndex || (ulong)pendingEntries.Count >= GpakArchiveFile.InvalidIndex)
            throw new InvalidDataException("GPAK archive exceeds the maximum blob or entry count.");
        ValidateTocSize((ulong)blobs.Count, (ulong)pendingEntries.Count, (ulong)stringBytes, maxTocBytes);

        cursor = WriteZeroPadding(fs, cursor);
        ulong tocOffset = cursor;
        ulong footerOffset = WriteTocAndFooter(fs, tocOffset, blobs, pendingEntries, prefixUtf8, stringBytes);

        uint flags = GpakArchiveFile.HeaderFlagFinalized | (isDelta ? GpakArchiveFile.HeaderFlagDelta : 0u);
        var header = new GpakHeaderInfo(
            GpakArchiveFile.FormatVersionV1,
            flags,
            chunkIndex,
            footerOffset,
            tocOffset,
            (ulong)blobs.Count,
            (ulong)pendingEntries.Count,
            0u,
            (uint)prefixUtf8.Length,
            0u);

        Span<byte> headerBuf = stackalloc byte[GpakArchiveFile.HeaderSize];
        GpakArchiveFile.EncodeHeader(header, headerBuf);
        fs.Seek(0, SeekOrigin.Begin);
        fs.Write(headerBuf);
        fs.Flush();
    }

    private static uint WriteOrDedupBlob(
        FileStream fs,
        ReadOnlyMemory<byte> payloadMemory,
        bool compress,
        Func<ReadOnlyMemory<byte>, byte[]?>? compressZstd,
        List<byte[]> blobs,
        Dictionary<BlobKey, uint> dedup,
        ref ulong cursor)
    {
        ReadOnlySpan<byte> raw = payloadMemory.Span;
        Span<byte> sha256 = stackalloc byte[32];
        SHA256.HashData(raw, sha256);

        bool tryCompress = compress && compressZstd is not null && !raw.IsEmpty;
        var rawKey = new BlobKey(sha256, (ulong)raw.Length, GpakArchiveFile.CodecRaw);
        BlobKey key = rawKey;
        ReadOnlySpan<byte> stored = raw;
        byte codec = GpakArchiveFile.CodecRaw;

        if (tryCompress)
        {
            var zstdKey = new BlobKey(sha256, (ulong)raw.Length, GpakArchiveFile.CodecZstd);
            if (dedup.TryGetValue(zstdKey, out uint existingZstd))
                return existingZstd;

            byte[]? compressed = compressZstd!(payloadMemory);
            if (compressed is { Length: > 0 } && compressed.Length < raw.Length)
            {
                key = zstdKey;
                stored = compressed;
                codec = GpakArchiveFile.CodecZstd;
            }
            else if (dedup.TryGetValue(rawKey, out uint existingRaw))
            {
                return existingRaw;
            }
        }
        else if (dedup.TryGetValue(rawKey, out uint existing))
        {
            return existing;
        }

        ulong dataOffset = GpakArchiveFile.HeaderSize;
        uint payloadCrc = 0;
        if (!stored.IsEmpty)
        {
            cursor = WriteZeroPadding(fs, cursor);
            dataOffset = cursor;
            fs.Write(stored);
            cursor += (ulong)stored.Length;
            payloadCrc = GpakArchiveFile.ComputeCrc32(stored);
        }

        return dedup[key] = AddBlobRecord(blobs, sha256, (dataOffset, (ulong)stored.Length, (ulong)raw.Length, codec, payloadCrc));
    }

    private static uint StreamOrDedupBlob(
        FileStream fs,
        string sourcePath,
        List<byte[]> blobs,
        Dictionary<BlobKey, uint> dedup,
        ref ulong cursor)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[1 << 20];
        ulong dataOffset = WriteZeroPadding(fs, cursor);
        ulong size = 0;
        uint crc = 0xFFFFFFFFu;
        for (int read; (read = source.Read(chunk)) > 0; size += (ulong)read)
        {
            hash.AppendData(chunk, 0, read);
            crc = GpakArchiveFile.UpdateCrc32State(crc, chunk.AsSpan(0, read));
            fs.Write(chunk, 0, read);
        }

        Span<byte> sha256 = stackalloc byte[32];
        hash.GetHashAndReset(sha256);
        var key = new BlobKey(sha256, size, GpakArchiveFile.CodecRaw);
        bool duplicate = dedup.TryGetValue(key, out uint existing);
        if (duplicate || size == 0)
        {
            fs.SetLength((long)cursor);
            fs.Position = (long)cursor;
            if (duplicate) return existing;
            dataOffset = GpakArchiveFile.HeaderSize;
        }
        else
        {
            cursor = dataOffset + size;
        }

        return dedup[key] = AddBlobRecord(blobs, sha256, (dataOffset, size, size, GpakArchiveFile.CodecRaw, crc ^ 0xFFFFFFFFu));
    }

    private static uint AddBlobRecord(
        List<byte[]> blobs,
        ReadOnlySpan<byte> sha256,
        (ulong Offset, ulong Stored, ulong Raw, byte Codec, uint Crc) blob)
    {
        var record = new byte[GpakArchiveFile.BlobRecordSize];
        sha256.CopyTo(record.AsSpan(0, 32));
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(32, 8), blob.Offset);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(40, 8), blob.Stored);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(48, 8), blob.Raw);
        record[56] = blob.Codec;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(60, 4), blob.Crc);
        blobs.Add(record);
        return (uint)(blobs.Count - 1);
    }

    private static ulong WriteTocAndFooter(
        FileStream fs,
        ulong tocOffset,
        List<byte[]> blobs,
        List<PendingEntry> entries,
        byte[] prefixUtf8,
        long totalStringBytes)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < blobs.Count; i++)
        {
            fs.Write(blobs[i]);
            crc = GpakArchiveFile.UpdateCrc32State(crc, blobs[i]);
        }

        ulong entryTableOffset = tocOffset + (ulong)blobs.Count * GpakArchiveFile.BlobRecordSize;
        Span<byte> entryBuf = stackalloc byte[GpakArchiveFile.EntryRecordSize];
        ulong strCursor = (ulong)prefixUtf8.Length;
        for (int i = 0; i < entries.Count; i++)
        {
            PendingEntry entry = entries[i];
            entryBuf.Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(entryBuf[0..8], entry.PathHash);
            BinaryPrimitives.WriteUInt64LittleEndian(entryBuf[8..16], strCursor);
            BinaryPrimitives.WriteUInt32LittleEndian(entryBuf[16..20], (uint)entry.PathUtf8.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(entryBuf[20..24], entry.BlobIndex);
            fs.Write(entryBuf);
            crc = GpakArchiveFile.UpdateCrc32State(crc, entryBuf);
            strCursor += (ulong)entry.PathUtf8.Length;
        }

        ulong stringTableOffset = entryTableOffset + (ulong)entries.Count * GpakArchiveFile.EntryRecordSize;
        if (prefixUtf8.Length > 0)
        {
            fs.Write(prefixUtf8);
            crc = GpakArchiveFile.UpdateCrc32State(crc, prefixUtf8);
        }
        for (int i = 0; i < entries.Count; i++)
        {
            fs.Write(entries[i].PathUtf8);
            crc = GpakArchiveFile.UpdateCrc32State(crc, entries[i].PathUtf8);
        }

        ulong hashTableOffset = stringTableOffset + (ulong)totalStringBytes;
        ulong bucketCount = ComputeHashBucketCount((ulong)entries.Count);
        if (bucketCount > 0)
        {
            byte[] buckets = BuildHashBuckets(entries, bucketCount);
            fs.Write(buckets);
            crc = GpakArchiveFile.UpdateCrc32State(crc, buckets);
        }

        ulong footerOffset = hashTableOffset + bucketCount * GpakArchiveFile.HashBucketSize;
        var footer = new GpakFooterInfo(
            tocOffset,
            entryTableOffset,
            stringTableOffset,
            (ulong)totalStringBytes,
            hashTableOffset,
            bucketCount,
            crc ^ 0xFFFFFFFFu,
            GpakArchiveFile.FormatVersionV1,
            GpakArchiveFile.FooterMagic);

        Span<byte> footerBuf = stackalloc byte[GpakArchiveFile.FooterSize];
        GpakArchiveFile.EncodeFooter(footer, footerBuf);
        fs.Write(footerBuf);
        return footerOffset;
    }

    private static byte[] BuildHashBuckets(List<PendingEntry> entries, ulong bucketCount)
    {
        var buckets = new byte[bucketCount * GpakArchiveFile.HashBucketSize];
        for (ulong i = 0; i < bucketCount; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(buckets.AsSpan((int)(i * GpakArchiveFile.HashBucketSize + 8), 4), GpakArchiveFile.InvalidIndex);

        ulong mask = bucketCount - 1UL;
        for (int i = 0; i < entries.Count; i++)
        {
            ulong hash = entries[i].PathHash;
            ulong slot = hash & mask;
            while (BinaryPrimitives.ReadUInt32LittleEndian(buckets.AsSpan((int)(slot * GpakArchiveFile.HashBucketSize + 8), 4)) != GpakArchiveFile.InvalidIndex)
                slot = (slot + 1UL) & mask;
            Span<byte> bucket = buckets.AsSpan((int)(slot * GpakArchiveFile.HashBucketSize), GpakArchiveFile.HashBucketSize);
            BinaryPrimitives.WriteUInt64LittleEndian(bucket[0..8], hash);
            BinaryPrimitives.WriteUInt32LittleEndian(bucket[8..12], (uint)i);
        }
        return buckets;
    }

    private static ulong WriteZeroPadding(FileStream fs, ulong cursor)
    {
        ulong aligned = (cursor + (GpakArchiveFile.BlobAlignment - 1UL)) & ~(GpakArchiveFile.BlobAlignment - 1UL);
        int pad = (int)(aligned - cursor);
        if (pad > 0)
            fs.Write(ZeroPad.AsSpan(0, pad));
        return aligned;
    }

    private static byte[] EncodeUtf8NoNul(string value, string paramName)
    {
        if (value.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("GPAK strings must not contain NUL bytes.", paramName);
        return Encoding.UTF8.GetBytes(value);
    }

    private static ulong ComputeHashBucketCount(ulong entryCount)
    {
        if (entryCount == 0) return 0;
        ulong target = Math.Max(16UL, checked(entryCount * 2UL));
        ulong pow2 = 16UL;
        while (pow2 < target)
        {
            if (pow2 > (ulong.MaxValue >> 1))
                throw new OverflowException("GPAK hash bucket count overflowed.");
            pow2 <<= 1;
        }
        return pow2;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Could not remove temporary GPAK file '{path}': {ex.Message}");
        }
    }
}
