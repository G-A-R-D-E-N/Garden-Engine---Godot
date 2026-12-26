using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenCommonwealth.Services.Compression;

public readonly record struct GardenPackEntry(
    ulong PathHash,
    long Offset,
    uint Size,
    uint Flags,
    string RelativePath);

public readonly record struct GardenPackSummary(
    int ShardCount,
    int FileCount,
    long TotalPayloadBytes);

public static class GardenPackWriter
{
    public const uint FormatVersion = 1u;
    public const int HeaderBytes = 32;
    public const int EntryRecordBytes = 28;
    public const int PayloadAlignment = 16;
    public const long DefaultMaxShardBytes = 2L << 30;
    private static readonly byte[] Magic = [(byte)'G', (byte)'P', (byte)'K', (byte)'1'];

    public static GardenPackSummary PackAssetClasses(string convertedRoot, long maxShardBytes = DefaultMaxShardBytes)
    {
        string packDir = Path.Combine(convertedRoot, "packs");
        int totalShards = 0;
        int totalFiles = 0;
        long totalBytes = 0;
        string[] classes = ["textures", "meshes", "hlod", "audio", "ui"];
        foreach (string assetClass in classes)
        {
            string classDir = Path.Combine(convertedRoot, assetClass);
            if (!Directory.Exists(classDir))
                continue;
            var summary = PackDirectory(classDir, packDir, assetClass, maxShardBytes, relativePrefix: assetClass);
            totalShards += summary.ShardCount;
            totalFiles += summary.FileCount;
            totalBytes += summary.TotalPayloadBytes;
        }
        return new GardenPackSummary(totalShards, totalFiles, totalBytes);
    }

    public static GardenPackSummary PackDirectory(
        string sourceDir,
        string outputDir,
        string shardPrefix,
        long maxShardBytes = DefaultMaxShardBytes,
        string? relativePrefix = null)
    {
        if (!Directory.Exists(sourceDir))
            return new GardenPackSummary(0, 0, 0);

        long shardCap = Math.Max(4096L, maxShardBytes);
        var files = new List<(string RelPath, string AbsPath, long Length)>();
        foreach (string abs in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(abs);
            if (name.StartsWith('.') || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            string rel = Path.GetRelativePath(sourceDir, abs).Replace('\\', '/');
            if (!string.IsNullOrEmpty(relativePrefix))
                rel = $"{relativePrefix.Trim('/')}/{rel}";
            var info = new FileInfo(abs);
            if (info.Length > uint.MaxValue)
                throw new InvalidDataException($"File '{abs}' exceeds the 4 GiB GPK1 entry size limit ({info.Length} bytes).");
            files.Add((NormalizePath(rel), abs, info.Length));
        }

        if (files.Count == 0)
            return new GardenPackSummary(0, 0, 0);

        files.Sort((a, b) => string.CompareOrdinal(a.RelPath, b.RelPath));
        Directory.CreateDirectory(outputDir);

        int shardIndex = 0;
        int totalFiles = 0;
        long totalPayload = 0;
        var batch = new List<(string RelPath, string AbsPath, long Length)>();
        long batchBytes = 0;

        foreach (var item in files)
        {
            if (batch.Count > 0 && batchBytes + item.Length > shardCap)
            {
                string shardPath = Path.Combine(outputDir, $"{shardPrefix}_{shardIndex:D2}.gpk");
                totalPayload += WriteShard(shardPath, batch);
                totalFiles += batch.Count;
                shardIndex++;
                batch.Clear();
                batchBytes = 0;
            }
            batch.Add(item);
            batchBytes += item.Length;
        }

        if (batch.Count > 0)
        {
            string shardPath = Path.Combine(outputDir, $"{shardPrefix}_{shardIndex:D2}.gpk");
            totalPayload += WriteShard(shardPath, batch);
            totalFiles += batch.Count;
            shardIndex++;
        }

        return new GardenPackSummary(shardIndex, totalFiles, totalPayload);
    }

    private static long WriteShard(string shardPath, List<(string RelPath, string AbsPath, long Length)> items)
    {
        string tempPath = shardPath + ".tmp";
        var entries = new List<GardenPackEntry>(items.Count);
        long payloadBytes = 0;

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
        {
            Span<byte> header = stackalloc byte[HeaderBytes];
            fs.Write(header);
            Span<byte> zeroPad = stackalloc byte[PayloadAlignment];
            byte[] copyBuf = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                foreach (var item in items)
                {
                    long pos = fs.Position;
                    int pad = (int)((PayloadAlignment - (pos % PayloadAlignment)) % PayloadAlignment);
                    if (pad > 0)
                        fs.Write(zeroPad[..pad]);

                    long entryOffset = fs.Position;
                    long copied = 0;
                    using (var src = new FileStream(item.AbsPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0))
                    {
                        int read;
                        while ((read = src.Read(copyBuf, 0, copyBuf.Length)) > 0)
                        {
                            fs.Write(copyBuf, 0, read);
                            copied += read;
                        }
                    }
                    entries.Add(new GardenPackEntry(ComputePathHash(item.RelPath), entryOffset, (uint)copied, 0u, item.RelPath));
                    payloadBytes += copied;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(copyBuf);
            }

            entries.Sort(static (a, b) =>
            {
                int cmp = a.PathHash.CompareTo(b.PathHash);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.RelativePath, b.RelativePath);
            });

            long indexOffset = fs.Position;
            using var pathPool = new MemoryStream(entries.Count * 64);
            Span<byte> rec = stackalloc byte[EntryRecordBytes];
            Span<byte> lenBytes = stackalloc byte[2];
            Span<byte> pathStack = stackalloc byte[512];

            foreach (var entry in entries)
            {
                uint pathOffset = (uint)pathPool.Position;
                int maxUtf8 = Encoding.UTF8.GetMaxByteCount(entry.RelativePath.Length);
                if (maxUtf8 <= pathStack.Length)
                {
                    int written = Encoding.UTF8.GetBytes(entry.RelativePath, pathStack);
                    BinaryPrimitives.WriteUInt16LittleEndian(lenBytes, (ushort)written);
                    pathPool.Write(lenBytes);
                    pathPool.Write(pathStack[..written]);
                }
                else
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent(maxUtf8);
                    try
                    {
                        int written = Encoding.UTF8.GetBytes(entry.RelativePath, rented);
                        BinaryPrimitives.WriteUInt16LittleEndian(lenBytes, (ushort)written);
                        pathPool.Write(lenBytes);
                        pathPool.Write(rented, 0, written);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }

                BinaryPrimitives.WriteUInt64LittleEndian(rec, entry.PathHash);
                BinaryPrimitives.WriteInt64LittleEndian(rec.Slice(8), entry.Offset);
                BinaryPrimitives.WriteUInt32LittleEndian(rec.Slice(16), entry.Size);
                BinaryPrimitives.WriteUInt32LittleEndian(rec.Slice(20), entry.Flags);
                BinaryPrimitives.WriteUInt32LittleEndian(rec.Slice(24), pathOffset);
                fs.Write(rec);
            }

            fs.Write(pathPool.GetBuffer().AsSpan(0, (int)pathPool.Length));

            fs.Position = 0;
            Magic.CopyTo(header);
            BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(4), FormatVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(8), (uint)entries.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(header.Slice(12), 0u);
            BinaryPrimitives.WriteInt64LittleEndian(header.Slice(16), indexOffset);
            BinaryPrimitives.WriteInt64LittleEndian(header.Slice(24), payloadBytes);
            fs.Write(header);
        }

        File.Move(tempPath, shardPath, overwrite: true);
        return payloadBytes;
    }

    public static string NormalizePath(string path) =>
        path.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    public static ulong ComputePathHash(string normalizedPath)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char ch in normalizedPath)
        {
            hash ^= (byte)(ch & 0xFF);
            hash *= 1099511628211UL;
        }
        return hash;
    }
}

public sealed class GardenPackReader : IDisposable
{
    private sealed record ShardEntry(SafeFileHandle Handle, GardenPackEntry Entry);

    private readonly List<SafeFileHandle> _handles = new();
    private readonly Dictionary<string, ShardEntry> _byPath = new(StringComparer.Ordinal);
    private readonly string? _looseOverrideRoot;
    private readonly string? _looseOverridePrefix;
    private readonly Dictionary<string, string>? _looseCaseMap;

    public GardenPackReader(IEnumerable<string> shardPaths, string? looseOverrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(looseOverrideRoot))
        {
            string fullRoot = Path.GetFullPath(looseOverrideRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _looseOverrideRoot = fullRoot;
            _looseOverridePrefix = fullRoot + Path.DirectorySeparatorChar;
            if (Directory.Exists(fullRoot))
            {
                _looseCaseMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string abs in Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories))
                {
                    string rel = GardenPackWriter.NormalizePath(Path.GetRelativePath(fullRoot, abs));
                    _looseCaseMap[rel] = abs;
                }
            }
        }

        try
        {
            foreach (string shardPath in shardPaths)
                MountShard(shardPath);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int EntryCount => _byPath.Count;

    public int ShardCount => _handles.Count;

    public bool Contains(string relativePath)
    {
        string norm = GardenPackWriter.NormalizePath(relativePath);
        if (ResolveLooseOverride(norm) is { } loose && File.Exists(loose))
            return true;
        return _byPath.ContainsKey(norm);
    }

    public bool TryReadAll(string relativePath, out byte[] data)
    {
        string norm = GardenPackWriter.NormalizePath(relativePath);
        if (ResolveLooseOverride(norm) is { } loose && File.Exists(loose))
        {
#pragma warning disable GRD004 // own GPK1 loose override under the converted cache root, not game data
            data = File.ReadAllBytes(loose);
#pragma warning restore GRD004
            return true;
        }
        if (!_byPath.TryGetValue(norm, out var found))
        {
            data = Array.Empty<byte>();
            return false;
        }
        data = new byte[found.Entry.Size];
        int total = 0;
        while (total < data.Length)
        {
            int read = RandomAccess.Read(found.Handle, data.AsSpan(total), found.Entry.Offset + total);
            if (read <= 0)
                throw new EndOfStreamException($"Truncated GPK entry '{norm}'.");
            total += read;
        }
        return true;
    }

    public bool TryReadRange(string relativePath, long rangeOffset, Span<byte> destination, out int bytesRead)
    {
        bytesRead = 0;
        if (rangeOffset < 0)
            return false;
        string norm = GardenPackWriter.NormalizePath(relativePath);
        if (ResolveLooseOverride(norm) is { } loose && File.Exists(loose))
        {
#pragma warning disable GRD004 // own GPK1 loose override under the converted cache root, not game data
            using var fs = new FileStream(loose, FileMode.Open, FileAccess.Read, FileShare.Read);
#pragma warning restore GRD004
            if (rangeOffset > fs.Length)
                return false;
            fs.Position = rangeOffset;
            int want = (int)Math.Min(destination.Length, fs.Length - rangeOffset);
            while (bytesRead < want)
            {
                int n = fs.Read(destination.Slice(bytesRead, want - bytesRead));
                if (n <= 0) break;
                bytesRead += n;
            }
            return true;
        }
        if (!_byPath.TryGetValue(norm, out var found) || rangeOffset > found.Entry.Size)
            return false;
        int toRead = (int)Math.Min(destination.Length, found.Entry.Size - rangeOffset);
        while (bytesRead < toRead)
        {
            int n = RandomAccess.Read(found.Handle, destination.Slice(bytesRead, toRead - bytesRead), found.Entry.Offset + rangeOffset + bytesRead);
            if (n <= 0) break;
            bytesRead += n;
        }
        return true;
    }

    public void Dispose()
    {
        foreach (var handle in _handles)
            handle.Dispose();
        _handles.Clear();
        _byPath.Clear();
    }

    private string? ResolveLooseOverride(string normalizedRelPath)
    {
        if (_looseOverrideRoot == null || _looseOverridePrefix == null || string.IsNullOrEmpty(normalizedRelPath))
            return null;
        if (Path.IsPathRooted(normalizedRelPath))
            return null;

        string candidate = Path.GetFullPath(Path.Combine(_looseOverrideRoot, normalizedRelPath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(_looseOverridePrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        if (_looseCaseMap != null && _looseCaseMap.TryGetValue(normalizedRelPath, out string? mapped))
            return mapped;

        return candidate;
    }

    private void MountShard(string shardPath)
    {
        var handle = File.OpenHandle(shardPath, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            ReadShardHeader(handle, shardPath, out uint count, out long indexOffset, out int tableBytes, out int tailLen);
            byte[] tail = ArrayPool<byte>.Shared.Rent(tailLen);
            try
            {
                ReadExact(handle, indexOffset, tail.AsSpan(0, tailLen));
                ParseIndexEntries(handle, shardPath, tail, tailLen, count, indexOffset, tableBytes);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(tail);
            }
            _handles.Add(handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void ReadShardHeader(
        SafeFileHandle handle, string shardPath, out uint count, out long indexOffset, out int tableBytes, out int tailLen)
    {
        long fileLen = RandomAccess.GetLength(handle);
        if (fileLen < GardenPackWriter.HeaderBytes)
            throw new InvalidDataException($"GPK shard '{shardPath}' is truncated.");

        Span<byte> header = stackalloc byte[GardenPackWriter.HeaderBytes];
        ReadExact(handle, 0, header);
        if (header[0] != (byte)'G' || header[1] != (byte)'P' || header[2] != (byte)'K' || header[3] != (byte)'1')
            throw new InvalidDataException($"GPK shard '{shardPath}' has invalid magic.");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4));
        if (version != GardenPackWriter.FormatVersion)
            throw new InvalidDataException($"Unsupported GPK version {version}.");
        count = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8));
        indexOffset = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(16));
        if (indexOffset < GardenPackWriter.HeaderBytes || indexOffset > fileLen)
            throw new InvalidDataException($"Invalid GPK index offset {indexOffset}.");

        long tableBytesLong = (long)count * GardenPackWriter.EntryRecordBytes;
        long tailBytes = fileLen - indexOffset;
        if (tailBytes > int.MaxValue || tableBytesLong > tailBytes)
            throw new InvalidDataException($"Truncated or oversized GPK index table in '{shardPath}'.");
        tableBytes = (int)tableBytesLong;
        tailLen = (int)tailBytes;
    }

    private void ParseIndexEntries(
        SafeFileHandle handle, string shardPath, byte[] tail, int tailLen, uint count, long indexOffset, int pathPoolStart)
    {
        _byPath.EnsureCapacity(_byPath.Count + (int)count);
        for (uint i = 0; i < count; i++)
        {
            int off = (int)(i * GardenPackWriter.EntryRecordBytes);
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(tail.AsSpan(off));
            long entryOffset = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(off + 8));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(off + 16));
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(off + 20));
            uint pathOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(off + 24));

            long pOffLong = pathPoolStart + (long)pathOffset;
            if (pOffLong < pathPoolStart || pOffLong + 2 > tailLen)
                throw new InvalidDataException($"Corrupt GPK path offset in '{shardPath}'.");
            int pOff = (int)pOffLong;
            ushort pathLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(pOff));
            if (pathLen == 0 || pOff + 2 + pathLen > tailLen)
                throw new InvalidDataException($"Corrupt GPK path length in '{shardPath}'.");
            if (entryOffset < GardenPackWriter.HeaderBytes || entryOffset > indexOffset - size)
                throw new InvalidDataException($"Corrupt GPK entry bounds in '{shardPath}'.");
            string relPath = Encoding.UTF8.GetString(tail, pOff + 2, pathLen);
            if (!IsSafeRelativeEntryPath(relPath) || hash != GardenPackWriter.ComputePathHash(relPath))
                throw new InvalidDataException($"Invalid GPK index entry path or hash in '{shardPath}'.");
            _byPath[relPath] = new ShardEntry(handle, new GardenPackEntry(hash, entryOffset, size, flags, relPath));
        }
    }

    private static bool IsSafeRelativeEntryPath(string relPath)
    {
        if (string.IsNullOrEmpty(relPath) || Path.IsPathRooted(relPath) || relPath.Contains('\0', StringComparison.Ordinal))
            return false;
        if (relPath.Length >= 2 && relPath[1] == ':')
            return false;
        if (relPath[0] == '/' || relPath[0] == '\\')
            return false;
        ReadOnlySpan<char> span = relPath.AsSpan();
        while (!span.IsEmpty)
        {
            int sep = span.IndexOfAny('/', '\\');
            ReadOnlySpan<char> seg = sep < 0 ? span : span.Slice(0, sep);
            if (seg.IsEmpty || seg.SequenceEqual(".") || seg.SequenceEqual(".."))
                return false;
            if (sep < 0)
                break;
            span = span.Slice(sep + 1);
        }
        return true;
    }

    private static void ReadExact(SafeFileHandle handle, long offset, Span<byte> dest)
    {
        int total = 0;
        while (total < dest.Length)
        {
            int n = RandomAccess.Read(handle, dest.Slice(total), offset + total);
            if (n <= 0)
                throw new EndOfStreamException("Unexpected end of GPK shard.");
            total += n;
        }
    }
}
