using System.Buffers.Binary;
using System.Text;
using OpenCommonwealth.Services.Compression;
using OpenCommonwealth.Services.Papyrus;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class FileGpakScriptCacheStoreTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"gpak-script-store-{Guid.NewGuid():N}");

    public FileGpakScriptCacheStoreTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void CommitReadListAndTryReadManifest_RoundTripCleanly()
    {
        var store = new FileGpakScriptCacheStore(_tempRoot);
        Assert.Equal(ScriptCacheLayout.PackPath(Path.GetFullPath(_tempRoot)), store.Location);
        Assert.Null(store.Read(ScriptCacheLayout.ManifestEntry));
        Assert.Empty(store.ListEntries());
        Assert.Null(FileGpakScriptCacheStore.TryReadManifest(_tempRoot));

        var manifest = new ScriptCacheManifest(
            ScriptCacheManifest.CurrentFormatVersion,
            RadiclePin.Repository,
            RadiclePin.Commit,
            RadiclePin.AbiVersion,
            @"C:\Data",
            ScriptCount: 1,
            LooseCount: 1,
            ArchiveCount: 0,
            ReplacedCount: 0,
            Unsupported: Array.Empty<string>(),
            Entries: new[]
            {
                new ScriptCacheEntry("foo", "loose", @"C:\Data\Scripts", 0, 4, "abcd", "scripts/foo.pex", "abcd"),
            });
        byte[] manifestBytes = new UTF8Encoding(false).GetBytes(manifest.ToJson());
        byte[] pexBytes = [0xFA, 0x57, 0xC0, 0xDE];
        byte[] questBytes = Encoding.UTF8.GetBytes("{\"Inputs\":[]}");

        store.Commit(new[]
        {
            new ScriptCacheFile("scripts/foo.pex", pexBytes, Compress: true),
            new ScriptCacheFile(ScriptCacheLayout.QuestStartupEntry, questBytes, Compress: true),
            new ScriptCacheFile(ScriptCacheLayout.ManifestEntry, manifestBytes, Compress: false),
        });

        Assert.Equal(pexBytes, store.Read("scripts/foo.pex"));
        Assert.Equal(questBytes, store.Read(ScriptCacheLayout.QuestStartupEntry));
        Assert.Equal(manifestBytes, store.Read(ScriptCacheLayout.ManifestEntry));
        Assert.Null(store.Read("scripts/missing.pex"));
        Assert.Equal(
            new[] { "scripts/foo.pex", ScriptCacheLayout.QuestStartupEntry, ScriptCacheLayout.ManifestEntry },
            store.ListEntries());

        ScriptCacheManifest? loaded = FileGpakScriptCacheStore.TryReadManifest(_tempRoot);
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.ScriptCount);
        Assert.Equal("foo", loaded.Entries[0].Name);

        Assert.True(GpakArchiveFile.TryReadInfo(store.Location, out GpakArchiveInfo? info));
        Assert.Equal(ScriptCacheLayout.MountPrefix, info!.MountPrefix);
        Assert.Equal(GpakArchiveFile.HeaderFlagFinalized, info.Header.Flags);
        Assert.Equal(3UL, info.Header.EntryCount);

        byte[] updatedPex = [0xFA, 0x57, 0xC0, 0xDF, 0x01];
        store.Commit(new[]
        {
            new ScriptCacheFile("scripts/foo.pex", updatedPex, Compress: true),
            new ScriptCacheFile(ScriptCacheLayout.ManifestEntry, manifestBytes, Compress: false),
        });
        Assert.Equal(updatedPex, store.Read("scripts/foo.pex"));
        Assert.Null(store.Read(ScriptCacheLayout.QuestStartupEntry));
    }

    [Fact]
    public void Read_HandlesCorruptPackAndZstdDecoderHook()
    {
        var store = new FileGpakScriptCacheStore(_tempRoot);
        File.WriteAllBytes(store.Location, new byte[48]);
        Assert.Null(store.Read(ScriptCacheLayout.ManifestEntry));
        Assert.Empty(store.ListEntries());
        Assert.Null(FileGpakScriptCacheStore.TryReadManifest(_tempRoot));

        byte[] plain = Encoding.UTF8.GetBytes("{\"Inputs\":[\"MQ101\"]}");
        byte[] encoded = plain.Select(b => (byte)(b ^ 0x33)).ToArray();
        WriteSingleZstdEntryGpak(store.Location, ScriptCacheLayout.QuestStartupEntry, encoded, (ulong)plain.Length);

        Assert.Null(store.Read(ScriptCacheLayout.QuestStartupEntry));
        var withDecoder = new FileGpakScriptCacheStore(
            _tempRoot,
            decompressZstd: (data, _) => data.Select(b => (byte)(b ^ 0x33)).ToArray());
        Assert.Equal(plain, withDecoder.Read(ScriptCacheLayout.QuestStartupEntry));
        Assert.Equal(new[] { ScriptCacheLayout.QuestStartupEntry }, withDecoder.ListEntries());
    }

    [Fact]
    public void GpakArchiveWriter_RejectsOversizedTocBeforeReplacingDestination()
    {
        ulong oversized = GpakArchiveWriter.ComputeTocBytes(1UL, 65536UL, 65536UL * 4096UL);
        Assert.Equal(272629824UL, oversized);
        Assert.True(oversized > GpakArchiveFile.MaxTocBytes);
        Assert.Throws<InvalidOperationException>(() =>
            GpakArchiveWriter.ValidateTocSize(1UL, 65536UL, 65536UL * 4096UL, GpakArchiveFile.MaxTocBytes));
        Assert.Throws<InvalidOperationException>(() =>
            GpakArchiveWriter.ValidateTocSize(ulong.MaxValue, 1UL, 1UL, GpakArchiveFile.MaxTocBytes));

        string pack = Path.Combine(_tempRoot, "toc_limit.gpak");
        byte[] originalPayload = [1, 2, 3, 4];
        GpakArchiveWriter.Write(pack, new[] { new GpakWriteEntry("scripts/orig.pex", originalPayload) });
        byte[] originalArchive = File.ReadAllBytes(pack);

        Assert.Throws<InvalidOperationException>(() =>
            GpakArchiveWriter.WriteWithTocLimit(
                pack,
                new[] { new GpakWriteEntry("scripts/next.pex", new byte[] { 9, 8, 7 }) },
                "",
                0u,
                false,
                null,
                maxTocBytes: 64UL));

        Assert.Equal(originalArchive, File.ReadAllBytes(pack));
        Assert.Equal(originalPayload, GpakArchiveFile.TryReadEntryBytes(pack, "scripts/orig.pex"));
        Assert.Empty(Directory.EnumerateFiles(_tempRoot, "*.tmp"));
    }

    [Fact]
    public void Read_ReusesCachedIndexAcrossReadsAndInvalidatesOnCommitOrChange()
    {
        var store = new FileGpakScriptCacheStore(_tempRoot);
        byte[] pexA = [1, 2, 3];
        byte[] pexB = [4, 5, 6];
        store.Commit(new[]
        {
            new ScriptCacheFile("scripts/a.pex", pexA, Compress: false),
            new ScriptCacheFile("scripts/b.pex", pexB, Compress: false),
        });
        Assert.Null(store.CachedIndex);

        Assert.Equal(pexA, store.Read("scripts/a.pex"));
        GpakArchiveIndex? firstIndex = store.CachedIndex;
        Assert.NotNull(firstIndex);
        Assert.Equal(pexB, store.Read("scripts/b.pex"));
        Assert.Same(firstIndex, store.CachedIndex);
        Assert.Equal(new[] { "scripts/a.pex", "scripts/b.pex" }, store.ListEntries());
        Assert.Same(firstIndex, store.CachedIndex);

        byte[] pexC = [7, 8, 9, 10];
        store.Commit(new[]
        {
            new ScriptCacheFile("scripts/a.pex", pexA, Compress: false),
            new ScriptCacheFile("scripts/b.pex", pexB, Compress: false),
            new ScriptCacheFile("scripts/c.pex", pexC, Compress: false),
        });
        Assert.Null(store.CachedIndex);
        Assert.Equal(pexC, store.Read("scripts/c.pex"));
        GpakArchiveIndex? secondIndex = store.CachedIndex;
        Assert.NotNull(secondIndex);
        Assert.NotSame(firstIndex, secondIndex);

        byte[] pexD = [11, 12, 13, 14, 15];
        GpakArchiveWriter.Write(store.Location, new[] { new GpakWriteEntry("scripts/d.pex", pexD) });
        Assert.Equal(pexD, store.Read("scripts/d.pex"));
        GpakArchiveIndex? thirdIndex = store.CachedIndex;
        Assert.NotNull(thirdIndex);
        Assert.NotSame(secondIndex, thirdIndex);

        File.WriteAllBytes(store.Location, new byte[12]);
        Assert.Null(store.Read("scripts/d.pex"));
        Assert.Null(store.CachedIndex);
    }

    [Fact]
    public void EqualLengthTimestampPreservingReplacement_RefreshesListAndReadAndMarksIndexStale()
    {
        var store = new FileGpakScriptCacheStore(_tempRoot);
        byte[] payloadOne = [1, 2, 3];
        byte[] payloadTwo = [4, 5, 6];

        GpakArchiveWriter.Write(
            store.Location,
            new[] { new GpakWriteEntry("scripts/a.pex", payloadOne) },
            ScriptCacheLayout.MountPrefix);
        long originalLength = new FileInfo(store.Location).Length;
        DateTime preservedWriteTime = File.GetLastWriteTimeUtc(store.Location);

        Assert.Equal(new[] { "scripts/a.pex" }, store.ListEntries());
        Assert.Equal(payloadOne, store.Read("scripts/a.pex"));
        GpakArchiveIndex? firstIndex = store.CachedIndex;
        Assert.NotNull(firstIndex);

        GpakArchiveWriter.Write(
            store.Location,
            new[] { new GpakWriteEntry("scripts/b.pex", payloadOne) },
            ScriptCacheLayout.MountPrefix);
        File.SetLastWriteTimeUtc(store.Location, preservedWriteTime);
        Assert.Equal(originalLength, new FileInfo(store.Location).Length);
        Assert.Equal(preservedWriteTime, File.GetLastWriteTimeUtc(store.Location));

        Assert.Equal(new[] { "scripts/b.pex" }, store.ListEntries());
        GpakArchiveIndex? secondIndex = store.CachedIndex;
        Assert.NotNull(secondIndex);
        Assert.NotSame(firstIndex, secondIndex);
        Assert.Null(store.Read("scripts/a.pex"));
        Assert.Equal(payloadOne, store.Read("scripts/b.pex"));
        Assert.Same(secondIndex, store.CachedIndex);

        GpakArchiveWriter.Write(
            store.Location,
            new[] { new GpakWriteEntry("scripts/b.pex", payloadTwo) },
            ScriptCacheLayout.MountPrefix);
        File.SetLastWriteTimeUtc(store.Location, preservedWriteTime);
        Assert.Equal(originalLength, new FileInfo(store.Location).Length);
        Assert.Equal(preservedWriteTime, File.GetLastWriteTimeUtc(store.Location));

        Assert.Null(secondIndex!.TryReadEntryBytes("scripts/b.pex", decompressZstd: null, out bool stale));
        Assert.True(stale);
        Assert.Equal(payloadTwo, store.Read("scripts/b.pex"));
        Assert.NotSame(secondIndex, store.CachedIndex);
    }

    [Fact]
    public void CompressionPairingAndManifestReadability_Enforced()
    {
        Assert.Throws<ArgumentException>(() =>
            new FileGpakScriptCacheStore(_tempRoot, compressZstd: static raw => raw.ToArray()));

        int compressCalls = 0;
        var store = new FileGpakScriptCacheStore(
            _tempRoot,
            decompressZstd: static (data, _) => data.Select(b => (byte)(b ^ 0x5A)).ToArray(),
            compressZstd: raw =>
            {
                compressCalls++;
                return raw.Span.ToArray().Select(b => (byte)(b ^ 0x5A)).ToArray();
            });

        var manifest = new ScriptCacheManifest(
            ScriptCacheManifest.CurrentFormatVersion,
            RadiclePin.Repository,
            RadiclePin.Commit,
            RadiclePin.AbiVersion,
            @"C:\Data",
            ScriptCount: 0,
            LooseCount: 0,
            ArchiveCount: 0,
            ReplacedCount: 0,
            Unsupported: Array.Empty<string>(),
            Entries: Array.Empty<ScriptCacheEntry>());
        byte[] manifestBytes = new UTF8Encoding(false).GetBytes(manifest.ToJson());

        store.Commit(new[] { new ScriptCacheFile(ScriptCacheLayout.ManifestEntry, manifestBytes, Compress: true) });

        Assert.Equal(0, compressCalls);
        Assert.NotNull(FileGpakScriptCacheStore.TryReadManifest(_tempRoot));
    }

    private static void WriteSingleZstdEntryGpak(string path, string virtualPath, byte[] stored, ulong uncompressedSize)
    {
        byte[] pathUtf8 = Encoding.UTF8.GetBytes(virtualPath);
        byte[] blob = new byte[GpakArchiveFile.BlobRecordSize];
        BinaryPrimitives.WriteUInt64LittleEndian(blob.AsSpan(32, 8), GpakArchiveFile.HeaderSize);
        BinaryPrimitives.WriteUInt64LittleEndian(blob.AsSpan(40, 8), (ulong)stored.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(blob.AsSpan(48, 8), uncompressedSize);
        blob[56] = GpakArchiveFile.CodecZstd;
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(60, 4), GpakArchiveFile.ComputeCrc32(stored));

        byte[] entry = new byte[GpakArchiveFile.EntryRecordSize];
        ulong hash = GpakArchiveFile.Fnv1a64(pathUtf8);
        BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(0, 8), hash);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(16, 4), (uint)pathUtf8.Length);

        const ulong bucketCount = 16;
        byte[] buckets = new byte[bucketCount * GpakArchiveFile.HashBucketSize];
        for (int i = 0; i < (int)bucketCount; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(buckets.AsSpan(i * 16 + 8, 4), GpakArchiveFile.InvalidIndex);
        int slot = (int)(hash & (bucketCount - 1));
        BinaryPrimitives.WriteUInt64LittleEndian(buckets.AsSpan(slot * 16, 8), hash);
        BinaryPrimitives.WriteUInt32LittleEndian(buckets.AsSpan(slot * 16 + 8, 4), 0u);

        int pad = (int)((8 - (stored.Length % 8)) % 8);
        ulong tocOffset = GpakArchiveFile.HeaderSize + (ulong)(stored.Length + pad);
        byte[] toc = [.. blob, .. entry, .. pathUtf8, .. buckets];
        ulong footerOffset = tocOffset + (ulong)toc.Length;

        byte[] header = new byte[GpakArchiveFile.HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), GpakArchiveFile.HeaderMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), GpakArchiveFile.FormatVersionV1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), GpakArchiveFile.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), GpakArchiveFile.HeaderFlagFinalized);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16, 8), footerOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24, 8), tocOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32, 8), 1UL);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40, 8), 1UL);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60, 4), GpakArchiveFile.ComputeCrc32(header.AsSpan(0, 60)));

        byte[] footer = new byte[GpakArchiveFile.FooterSize];
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(0, 8), tocOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(8, 8), tocOffset + (ulong)blob.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(16, 8), tocOffset + (ulong)(blob.Length + entry.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(24, 8), (ulong)pathUtf8.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(32, 8), tocOffset + (ulong)(blob.Length + entry.Length + pathUtf8.Length));
        BinaryPrimitives.WriteUInt64LittleEndian(footer.AsSpan(40, 8), bucketCount);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(48, 4), GpakArchiveFile.ComputeCrc32(toc));
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(52, 4), GpakArchiveFile.FormatVersionV1);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(56, 4), GpakArchiveFile.FooterMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(60, 4), GpakArchiveFile.ComputeCrc32(footer.AsSpan(0, 60)));

        File.WriteAllBytes(path, [.. header, .. stored, .. new byte[pad], .. toc, .. footer]);
    }

    [Fact]
    public void ReadMany_ReturnsExpectedEntriesAndHandlesMissingOrReplacedArchive()
    {
        var store = new FileGpakScriptCacheStore(_tempRoot);
        byte[] alpha = [10, 20, 30];
        byte[] beta = [40, 50, 60, 70];
        byte[] alphaV2 = [11, 22, 33];

        GpakArchiveWriter.Write(
            store.Location,
            new[]
            {
                new GpakWriteEntry("scripts/alpha.pex", alpha),
                new GpakWriteEntry("scripts/beta.pex", beta),
            },
            ScriptCacheLayout.MountPrefix);

        byte[]?[] first = store.ReadMany(["scripts/beta.pex", "scripts/missing.pex", "scripts/alpha.pex"]);
        Assert.Equal(3, first.Length);
        Assert.Equal(beta, first[0]);
        Assert.Null(first[1]);
        Assert.Equal(alpha, first[2]);

        GpakArchiveWriter.Write(
            store.Location,
            new[] { new GpakWriteEntry("scripts/alpha.pex", alphaV2) },
            ScriptCacheLayout.MountPrefix);

        byte[]?[] second = store.ReadMany(["scripts/alpha.pex", "scripts/beta.pex"]);
        Assert.Equal(2, second.Length);
        Assert.Equal(alphaV2, second[0]);
        Assert.Null(second[1]);
    }
}
