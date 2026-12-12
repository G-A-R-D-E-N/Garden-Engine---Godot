using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenCommonwealth.Services.Compression;

public enum SolidBlockCompressionAlgorithm : byte
{
    Brotli = 1,
    Zstd = 2,
}

public interface ISolidBlockCompressor
{
    SolidBlockCompressionAlgorithm Algorithm { get; }
    byte[] Compress(ReadOnlySpan<byte> uncompressed, ReadOnlySpan<byte> dictionary);
    byte[] Decompress(ReadOnlySpan<byte> compressed, int uncompressedLength, ReadOnlySpan<byte> dictionary);
}

public sealed class BrotliSolidBlockCompressor : ISolidBlockCompressor
{
    public static readonly BrotliSolidBlockCompressor Optimal = new(CompressionLevel.Optimal);
    public static readonly BrotliSolidBlockCompressor Fastest = new(CompressionLevel.Fastest);

    private readonly CompressionLevel _level;

    public BrotliSolidBlockCompressor(CompressionLevel level = CompressionLevel.Optimal)
    {
        _level = level;
    }

    public SolidBlockCompressionAlgorithm Algorithm => SolidBlockCompressionAlgorithm.Brotli;

    public byte[] Compress(ReadOnlySpan<byte> uncompressed, ReadOnlySpan<byte> dictionary)
    {
        if (!dictionary.IsEmpty)
            throw new NotSupportedException("Built-in Brotli does not support external preset dictionaries.");
        using var ms = new MemoryStream();
        using (var brotli = new BrotliStream(ms, _level, leaveOpen: true))
            brotli.Write(uncompressed);

        return ms.ToArray();
    }

    public byte[] Decompress(ReadOnlySpan<byte> compressed, int uncompressedLength, ReadOnlySpan<byte> dictionary)
    {
        if (!dictionary.IsEmpty)
            throw new NotSupportedException("Built-in Brotli does not support external preset dictionaries.");
        if (uncompressedLength < 0 || uncompressedLength > GardenSolidBlockCodec.MaxBlockPayloadBytes)
            throw new InvalidDataException($"Invalid GSB1 uncompressed block length {uncompressedLength}.");

        byte[] full = new byte[uncompressedLength];
        using var decoder = new BrotliDecoder();
        OperationStatus status = decoder.Decompress(compressed, full, out _, out int written);
        if (status == OperationStatus.DestinationTooSmall)
            throw new InvalidDataException($"GSB1 block decompressed output exceeds declared {uncompressedLength} bytes.");
        if (status == OperationStatus.NeedMoreData)
            throw new InvalidDataException($"GSB1 block decompressed length {written} is smaller than expected {uncompressedLength}.");
        if (status != OperationStatus.Done)
            throw new InvalidDataException("GSB1 block Brotli payload is corrupt.");
        if (written != uncompressedLength)
            throw new InvalidDataException($"GSB1 block decompressed length {written} is smaller than expected {uncompressedLength}.");
        return full;
    }
}

public readonly record struct SolidBlockEntryInput(string RelativePath, byte[] Payload);

public readonly record struct SolidBlockPackSummary(
    int EntryCount,
    int BlockCount,
    long UncompressedPayloadBytes,
    long ArchiveBytes);

public static class GardenSolidBlockCodec
{
    public const ushort FormatVersion = 1;
    public const int DefaultBlockBytes = 512 * 1024;
    public const long MaxBlockPayloadBytes = 64L * 1024L * 1024L;
    public const int HeaderSize = 32;
    private const byte FlagHasDictionary = 1;
    private static readonly byte[] Magic = [(byte)'G', (byte)'S', (byte)'B', (byte)'1'];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static byte[] PackToBytes(
        IReadOnlyList<SolidBlockEntryInput> entries,
        int targetBlockBytes = DefaultBlockBytes,
        ReadOnlySpan<byte> dictionary = default,
        ISolidBlockCompressor? compressor = null)
    {
        using var ms = new MemoryStream();
        PackToStream(ms, entries, targetBlockBytes, dictionary, compressor);
        return ms.ToArray();
    }

    public static SolidBlockPackSummary PackToFile(
        string outputPath,
        IReadOnlyList<SolidBlockEntryInput> entries,
        int targetBlockBytes = DefaultBlockBytes,
        ReadOnlySpan<byte> dictionary = default,
        ISolidBlockCompressor? compressor = null)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        string tmpPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            SolidBlockPackSummary summary;
            using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
            {
                summary = PackToStream(fs, entries, targetBlockBytes, dictionary, compressor);
            }

            File.Move(tmpPath, outputPath, overwrite: true);
            return summary;
        }
        catch
        {
            if (File.Exists(tmpPath))
                File.Delete(tmpPath);
            throw;
        }
    }

    public static SolidBlockPackSummary PackToStream(
        Stream output,
        IReadOnlyList<SolidBlockEntryInput> entries,
        int targetBlockBytes = DefaultBlockBytes,
        ReadOnlySpan<byte> dictionary = default,
        ISolidBlockCompressor? compressor = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(entries);
        if (!output.CanSeek)
            throw new ArgumentException("Output stream must be seekable.", nameof(output));
        if (targetBlockBytes < 4096)
            throw new ArgumentOutOfRangeException(nameof(targetBlockBytes), "Target block size must be >= 4096 bytes.");

        ISolidBlockCompressor codec = compressor ?? BrotliSolidBlockCompressor.Optimal;
        if (!dictionary.IsEmpty && codec.Algorithm == SolidBlockCompressionAlgorithm.Brotli)
            throw new NotSupportedException("Built-in Brotli does not support external preset dictionaries; supply a dictionary-capable ISolidBlockCompressor.");
        long startPos = output.Position;
        Span<byte> emptyHdr = stackalloc byte[HeaderSize];
        output.Write(emptyHdr);

        bool hasDict = dictionary.Length > 0;
        if (hasDict)
        {
            Span<byte> dLen = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(dLen, dictionary.Length);
            output.Write(dLen);
            output.Write(dictionary);
        }

        List<BlockDescriptor> blocks = new();
        List<EntryDescriptor> index = new(entries.Count);
        HashSet<string> seenPaths = new(StringComparer.Ordinal);
        long totalPayload = 0;

        using var blockBuf = new MemoryStream(targetBlockBytes);
        int currentBlockIndex = 0;

        void FlushBlock(ReadOnlySpan<byte> dict)
        {
            if (blockBuf.Length == 0)
                return;

            int rawLen = checked((int)blockBuf.Length);
            if (rawLen > MaxBlockPayloadBytes)
                throw new ArgumentException($"GSB1 block of {rawLen} bytes exceeds the {MaxBlockPayloadBytes}-byte cap.", nameof(entries));
            ReadOnlySpan<byte> raw = blockBuf.GetBuffer().AsSpan(0, rawLen);
            byte[] compressed = codec.Compress(raw, dict);
            uint crc = ComputeCrc32(compressed);
            long blockOffset = output.Position - startPos;
            output.Write(compressed, 0, compressed.Length);
            blocks.Add(new BlockDescriptor(blockOffset, compressed.Length, rawLen, crc));
            blockBuf.SetLength(0);
            currentBlockIndex++;
        }

        for (int i = 0; i < entries.Count; i++)
        {
            SolidBlockEntryInput item = entries[i];
            string normPath = NormalizePath(item.RelativePath);
            if (string.IsNullOrEmpty(normPath))
                throw new ArgumentException("Entry path must not be empty.", nameof(entries));
            if (!seenPaths.Add(normPath))
                throw new ArgumentException($"Duplicate entry path '{normPath}'.", nameof(entries));

            byte[] payload = item.Payload ?? Array.Empty<byte>();
            if (blockBuf.Length > 0 && blockBuf.Length + payload.Length > targetBlockBytes)
                FlushBlock(dictionary);

            int offsetInBlock = (int)blockBuf.Length;
            blockBuf.Write(payload, 0, payload.Length);
            index.Add(new EntryDescriptor(HashPathFnv1a64(normPath), currentBlockIndex, offsetInBlock, payload.Length, normPath));
            totalPayload += payload.Length;

            if (blockBuf.Length >= targetBlockBytes)
                FlushBlock(dictionary);
        }

        FlushBlock(dictionary);

        index.Sort(static (a, b) =>
        {
            int cmp = a.PathHash.CompareTo(b.PathHash);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Path, b.Path);
        });

        byte[] indexBytes = SerializeIndex(blocks, index);
        uint indexCrc = ComputeCrc32(indexBytes);
        long indexOffset = output.Position - startPos;
        output.Write(indexBytes, 0, indexBytes.Length);
        long endPos = output.Position;

        Span<byte> hdr = stackalloc byte[HeaderSize];
        Magic.CopyTo(hdr);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(4, 2), FormatVersion);
        hdr[6] = (byte)codec.Algorithm;
        hdr[7] = hasDict ? FlagHasDictionary : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(hdr.Slice(8, 4), targetBlockBytes);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.Slice(12, 4), blocks.Count);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.Slice(16, 4), index.Count);
        BinaryPrimitives.WriteInt64LittleEndian(hdr.Slice(20, 8), indexOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(28, 4), indexCrc);

        output.Position = startPos;
        output.Write(hdr);
        output.Position = endPos;

        return new SolidBlockPackSummary(index.Count, blocks.Count, totalPayload, endPos - startPos);
    }

    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        return path.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
    }

    internal static ulong HashPathFnv1a64(string normalizedPath)
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < normalizedPath.Length; i++)
        {
            hash ^= (byte)normalizedPath[i];
            hash *= 1099511628211UL;
        }

        return hash;
    }

    internal static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = Crc32Table[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
        return ~crc;
    }

    private static byte[] SerializeIndex(List<BlockDescriptor> blocks, List<EntryDescriptor> entries)
    {
        using var ms = new MemoryStream(blocks.Count * 20 + entries.Count * 48);
        Span<byte> tmp20 = stackalloc byte[20];
        for (int i = 0; i < blocks.Count; i++)
        {
            BlockDescriptor b = blocks[i];
            BinaryPrimitives.WriteInt64LittleEndian(tmp20.Slice(0, 8), b.CompressedOffset);
            BinaryPrimitives.WriteInt32LittleEndian(tmp20.Slice(8, 4), b.CompressedLength);
            BinaryPrimitives.WriteInt32LittleEndian(tmp20.Slice(12, 4), b.UncompressedLength);
            BinaryPrimitives.WriteUInt32LittleEndian(tmp20.Slice(16, 4), b.CompressedCrc32);
            ms.Write(tmp20);
        }

        Span<byte> tmp22 = stackalloc byte[22];
        Span<byte> pathStack = stackalloc byte[512];
        for (int i = 0; i < entries.Count; i++)
        {
            EntryDescriptor e = entries[i];
            int maxBytes = Encoding.UTF8.GetMaxByteCount(e.Path.Length);
            byte[]? rented = maxBytes > pathStack.Length ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
            try
            {
                Span<byte> pathBuf = rented != null ? rented.AsSpan(0, maxBytes) : pathStack;
                int pathLen = Encoding.UTF8.GetBytes(e.Path.AsSpan(), pathBuf);
                BinaryPrimitives.WriteUInt64LittleEndian(tmp22.Slice(0, 8), e.PathHash);
                BinaryPrimitives.WriteInt32LittleEndian(tmp22.Slice(8, 4), e.BlockIndex);
                BinaryPrimitives.WriteInt32LittleEndian(tmp22.Slice(12, 4), e.OffsetInBlock);
                BinaryPrimitives.WriteInt32LittleEndian(tmp22.Slice(16, 4), e.Length);
                BinaryPrimitives.WriteUInt16LittleEndian(tmp22.Slice(20, 2), checked((ushort)pathLen));
                ms.Write(tmp22);
                ms.Write(pathBuf.Slice(0, pathLen));
            }
            finally
            {
                if (rented != null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        }

        return ms.ToArray();
    }

    private static uint[] BuildCrc32Table()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1u) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }

        return table;
    }

    internal readonly record struct BlockDescriptor(
        long CompressedOffset,
        int CompressedLength,
        int UncompressedLength,
        uint CompressedCrc32);

    internal readonly record struct EntryDescriptor(
        ulong PathHash,
        int BlockIndex,
        int OffsetInBlock,
        int Length,
        string Path);
}

public sealed class GardenSolidBlockReader : IDisposable
{
    private readonly ReadOnlyMemory<byte> _memory;
    private readonly SafeFileHandle? _fileHandle;
    private readonly long _totalLength;
    private readonly byte[] _dictionary;
    private readonly ISolidBlockCompressor _compressor;
    private readonly GardenSolidBlockCodec.BlockDescriptor[] _blocks;
    private readonly GardenSolidBlockCodec.EntryDescriptor[] _entries;

    public SolidBlockCompressionAlgorithm Algorithm { get; }
    public int TargetBlockBytes { get; }
    public int BlockCount => _blocks.Length;
    public int EntryCount => _entries.Length;
    public bool HasDictionary => _dictionary.Length > 0;

    public GardenSolidBlockReader(ReadOnlyMemory<byte> archiveBytes, ISolidBlockCompressor? compressor = null)
    {
        _memory = archiveBytes;
        _totalLength = archiveBytes.Length;
        (Algorithm, TargetBlockBytes, _dictionary, _blocks, _entries) = LoadMetadata(out SolidBlockCompressionAlgorithm alg);
        _compressor = ResolveCompressor(alg, compressor);
    }

    public GardenSolidBlockReader(string archivePath, ISolidBlockCompressor? compressor = null)
    {
        _fileHandle = File.OpenHandle(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            _totalLength = RandomAccess.GetLength(_fileHandle);
            (Algorithm, TargetBlockBytes, _dictionary, _blocks, _entries) = LoadMetadata(out SolidBlockCompressionAlgorithm alg);
            _compressor = ResolveCompressor(alg, compressor);
        }
        catch
        {
            _fileHandle.Dispose();
            throw;
        }
    }

    public bool TryReadEntry(string relativePath, out byte[] payload)
    {
        string norm = GardenSolidBlockCodec.NormalizePath(relativePath);
        if (string.IsNullOrEmpty(norm) || _entries.Length == 0)
        {
            payload = Array.Empty<byte>();
            return false;
        }

        ulong targetHash = GardenSolidBlockCodec.HashPathFnv1a64(norm);
        int lo = 0;
        int hi = _entries.Length - 1;
        int foundIdx = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            ulong h = _entries[mid].PathHash;
            if (h < targetHash)
            {
                lo = mid + 1;
            }
            else if (h > targetHash)
            {
                hi = mid - 1;
            }
            else
            {
                foundIdx = mid;
                break;
            }
        }

        if (foundIdx < 0)
        {
            payload = Array.Empty<byte>();
            return false;
        }

        int scan = foundIdx;
        while (scan > 0 && _entries[scan - 1].PathHash == targetHash)
            scan--;

        while (scan < _entries.Length && _entries[scan].PathHash == targetHash)
        {
            if (string.Equals(_entries[scan].Path, norm, StringComparison.Ordinal))
            {
                payload = ReadEntryPayload(_entries[scan]);
                return true;
            }

            scan++;
        }

        payload = Array.Empty<byte>();
        return false;
    }

    public void Dispose()
    {
        _fileHandle?.Dispose();
    }

    private byte[] ReadEntryPayload(GardenSolidBlockCodec.EntryDescriptor entry)
    {
        if (entry.Length == 0)
            return Array.Empty<byte>();
        if (entry.BlockIndex < 0 || entry.BlockIndex >= _blocks.Length)
            throw new InvalidDataException($"GSB1 invalid block index {entry.BlockIndex}.");

        GardenSolidBlockCodec.BlockDescriptor blk = _blocks[entry.BlockIndex];
        byte[]? rented = null;
        try
        {
            ReadOnlySpan<byte> compressed;
            if (_fileHandle != null)
            {
                rented = ArrayPool<byte>.Shared.Rent(blk.CompressedLength);
                Span<byte> slice = rented.AsSpan(0, blk.CompressedLength);
                ReadExact(blk.CompressedOffset, slice);
                compressed = slice;
            }
            else
            {
                if (blk.CompressedOffset < 0 || blk.CompressedOffset + blk.CompressedLength > _totalLength)
                    throw new InvalidDataException("GSB1 read exceeds archive bounds.");
                compressed = _memory.Span.Slice((int)blk.CompressedOffset, blk.CompressedLength);
            }

            uint actualCrc = GardenSolidBlockCodec.ComputeCrc32(compressed);
            if (actualCrc != blk.CompressedCrc32)
                throw new InvalidDataException($"GSB1 block {entry.BlockIndex} CRC32 mismatch.");

            byte[] uncompressed = _compressor.Decompress(compressed, blk.UncompressedLength, _dictionary);
            if (entry.OffsetInBlock < 0 || entry.OffsetInBlock + entry.Length > uncompressed.Length)
                throw new InvalidDataException("GSB1 entry slice exceeds decompressed block bounds.");

            return uncompressed.AsSpan(entry.OffsetInBlock, entry.Length).ToArray();
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private void ReadExact(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset + destination.Length > _totalLength)
            throw new InvalidDataException("GSB1 read exceeds archive bounds.");

        if (_fileHandle != null)
        {
            int total = 0;
            while (total < destination.Length)
            {
                int n = RandomAccess.Read(_fileHandle, destination.Slice(total), offset + total);
                if (n <= 0)
                    throw new InvalidDataException("Unexpected EOF while reading GSB1 archive.");
                total += n;
            }
        }
        else
        {
            _memory.Span.Slice((int)offset, destination.Length).CopyTo(destination);
        }
    }

    private static ISolidBlockCompressor ResolveCompressor(
        SolidBlockCompressionAlgorithm algorithm,
        ISolidBlockCompressor? provided)
    {
        if (provided != null)
        {
            if (provided.Algorithm != algorithm)
                throw new InvalidDataException($"GSB1 archive uses algorithm {algorithm}, but compressor provides {provided.Algorithm}.");
            return provided;
        }

        if (algorithm == SolidBlockCompressionAlgorithm.Brotli)
            return BrotliSolidBlockCompressor.Optimal;

        throw new InvalidDataException($"GSB1 archive uses algorithm {algorithm}; supply a matching ISolidBlockCompressor.");
    }

    private (
        SolidBlockCompressionAlgorithm Alg,
        int TargetBlockBytes,
        byte[] Dictionary,
        GardenSolidBlockCodec.BlockDescriptor[] Blocks,
        GardenSolidBlockCodec.EntryDescriptor[] Entries) LoadMetadata(out SolidBlockCompressionAlgorithm algorithm)
    {
        if (_totalLength < GardenSolidBlockCodec.HeaderSize)
            throw new InvalidDataException("GSB1 archive is smaller than header size.");

        Span<byte> hdr = stackalloc byte[GardenSolidBlockCodec.HeaderSize];
        ReadExact(0, hdr);
        if (hdr[0] != (byte)'G' || hdr[1] != (byte)'S' || hdr[2] != (byte)'B' || hdr[3] != (byte)'1')
            throw new InvalidDataException("Invalid GSB1 magic.");

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(hdr.Slice(4, 2));
        if (version != GardenSolidBlockCodec.FormatVersion)
            throw new InvalidDataException($"Unsupported GSB1 version {version}.");

        algorithm = (SolidBlockCompressionAlgorithm)hdr[6];
        byte flags = hdr[7];
        int targetBlockBytes = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(8, 4));
        int blockCount = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(12, 4));
        int entryCount = BinaryPrimitives.ReadInt32LittleEndian(hdr.Slice(16, 4));
        long indexOffset = BinaryPrimitives.ReadInt64LittleEndian(hdr.Slice(20, 8));
        uint indexCrc = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(28, 4));

        if (blockCount < 0 || entryCount < 0 || indexOffset < GardenSolidBlockCodec.HeaderSize || indexOffset > _totalLength)
            throw new InvalidDataException("Malformed GSB1 header bounds.");

        byte[] dict = Array.Empty<byte>();
        if ((flags & 1) != 0)
        {
            Span<byte> dLenBytes = stackalloc byte[4];
            ReadExact(GardenSolidBlockCodec.HeaderSize, dLenBytes);
            int dLen = BinaryPrimitives.ReadInt32LittleEndian(dLenBytes);
            if (dLen <= 0 || GardenSolidBlockCodec.HeaderSize + 4L + dLen > indexOffset)
                throw new InvalidDataException("Malformed GSB1 dictionary section.");
            dict = new byte[dLen];
            ReadExact(GardenSolidBlockCodec.HeaderSize + 4L, dict);
        }

        int indexLen = checked((int)(_totalLength - indexOffset));
        byte[] indexRented = ArrayPool<byte>.Shared.Rent(indexLen);
        try
        {
            Span<byte> indexSpan = indexRented.AsSpan(0, indexLen);
            ReadExact(indexOffset, indexSpan);
            if (GardenSolidBlockCodec.ComputeCrc32(indexSpan) != indexCrc)
                throw new InvalidDataException("GSB1 index CRC32 mismatch.");

            int pos = 0;
            var blocks = ParseBlocks(indexSpan, blockCount, indexOffset, dict.Length, ref pos);
            var entries = ParseEntries(indexSpan, entryCount, ref pos);
            return (algorithm, targetBlockBytes, dict, blocks, entries);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(indexRented);
        }
    }

    private static GardenSolidBlockCodec.BlockDescriptor[] ParseBlocks(
        ReadOnlySpan<byte> indexBytes, int blockCount, long indexOffset, int dictLen, scoped ref int pos)
    {
        var blocks = new GardenSolidBlockCodec.BlockDescriptor[blockCount];
        for (int i = 0; i < blockCount; i++)
        {
            if (pos + 20 > indexBytes.Length)
                throw new InvalidDataException("Truncated GSB1 block table.");
            long cOff = BinaryPrimitives.ReadInt64LittleEndian(indexBytes.Slice(pos, 8));
            int cLen = BinaryPrimitives.ReadInt32LittleEndian(indexBytes.Slice(pos + 8, 4));
            int uLen = BinaryPrimitives.ReadInt32LittleEndian(indexBytes.Slice(pos + 12, 4));
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(indexBytes.Slice(pos + 16, 4));
            if (cOff < GardenSolidBlockCodec.HeaderSize || cLen < 0 || cOff + cLen > indexOffset
                || uLen < 0 || (long)uLen + dictLen > GardenSolidBlockCodec.MaxBlockPayloadBytes)
                throw new InvalidDataException("Malformed GSB1 block descriptor bounds.");
            blocks[i] = new GardenSolidBlockCodec.BlockDescriptor(cOff, cLen, uLen, crc);
            pos += 20;
        }
        return blocks;
    }

    private static GardenSolidBlockCodec.EntryDescriptor[] ParseEntries(
        ReadOnlySpan<byte> indexBytes, int entryCount, scoped ref int pos)
    {
        var entries = new GardenSolidBlockCodec.EntryDescriptor[entryCount];
        for (int i = 0; i < entryCount; i++)
        {
            if (pos + 22 > indexBytes.Length)
                throw new InvalidDataException("Truncated GSB1 entry table.");
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(indexBytes.Slice(pos, 8));
            int bIdx = BinaryPrimitives.ReadInt32LittleEndian(indexBytes.Slice(pos + 8, 4));
            int bOff = BinaryPrimitives.ReadInt32LittleEndian(indexBytes.Slice(pos + 12, 4));
            int eLen = BinaryPrimitives.ReadInt32LittleEndian(indexBytes.Slice(pos + 16, 4));
            ushort pLen = BinaryPrimitives.ReadUInt16LittleEndian(indexBytes.Slice(pos + 20, 2));
            pos += 22;
            if (pos + pLen > indexBytes.Length)
                throw new InvalidDataException("Truncated GSB1 entry path.");
            string path = Encoding.UTF8.GetString(indexBytes.Slice(pos, pLen));
            pos += pLen;
            entries[i] = new GardenSolidBlockCodec.EntryDescriptor(hash, bIdx, bOff, eLen, path);
        }
        return entries;
    }
}
