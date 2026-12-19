using System.Buffers.Binary;
using OpenCommonwealth.Services.GameDataConversion;

namespace OpenCommonwealth.Tests.Gpak;

internal static class RawGpakTestWriter
{
    internal static void Write(string path, IReadOnlyList<(string Path, byte[] Bytes)> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new MemoryStream();
        file.Write(new byte[GpakArchiveInspector.HeaderSize]);
        var blobs = new byte[entries.Count * 64];
        for (int i = 0; i < entries.Count; i++)
        {
            byte[] data = entries[i].Bytes;
            file.Write(new byte[(int)((8 - file.Position % 8) % 8)]);
            var record = blobs.AsSpan(i * 64, 64);
            System.Security.Cryptography.SHA256.HashData(data, record[..32]);
            BinaryPrimitives.WriteUInt64LittleEndian(record[32..40], data.Length == 0 ? GpakArchiveInspector.HeaderSize : (ulong)file.Position);
            BinaryPrimitives.WriteUInt64LittleEndian(record[40..48], (ulong)data.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(record[48..56], (ulong)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(record[60..64], data.Length == 0 ? 0 : GpakArchiveInspector.ComputeCrc32(data));
            file.Write(data);
        }
        file.Write(new byte[(int)((8 - file.Position % 8) % 8)]);
        ulong toc = (ulong)file.Position;
        var (table, strings, hashes, buckets) = BuildRawToc(entries);
        foreach (var part in new[] { blobs, table, strings, hashes }) file.Write(part);
        ulong footerOffset = (ulong)file.Position;
        file.Write(new byte[GpakArchiveInspector.FooterSize]);
        var bytes = file.ToArray();
        var header = bytes.AsSpan(0, GpakArchiveInspector.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..4], GpakArchiveInspector.HeaderMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], GpakArchiveInspector.FormatVersionV1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..8], GpakArchiveInspector.HeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..12], GpakArchiveInspector.HeaderFlagFinalized);
        BinaryPrimitives.WriteUInt64LittleEndian(header[16..24], footerOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(header[24..32], toc);
        BinaryPrimitives.WriteUInt64LittleEndian(header[32..40], (ulong)entries.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(header[40..48], (ulong)entries.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header[60..64], GpakArchiveInspector.ComputeCrc32(header[..60]));
        var footer = bytes.AsSpan((int)footerOffset, GpakArchiveInspector.FooterSize);
        ulong stringTable = toc + (ulong)(blobs.Length + table.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(footer[0..8], toc);
        BinaryPrimitives.WriteUInt64LittleEndian(footer[8..16], toc + (ulong)blobs.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(footer[16..24], stringTable);
        BinaryPrimitives.WriteUInt64LittleEndian(footer[24..32], (ulong)strings.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(footer[32..40], stringTable + (ulong)strings.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(footer[40..48], buckets);
        BinaryPrimitives.WriteUInt32LittleEndian(footer[48..52], GpakArchiveInspector.ComputeCrc32(bytes.AsSpan((int)toc, (int)(footerOffset - toc))));
        BinaryPrimitives.WriteUInt32LittleEndian(footer[52..56], GpakArchiveInspector.FormatVersionV1);
        BinaryPrimitives.WriteUInt32LittleEndian(footer[56..60], GpakArchiveInspector.FooterMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(footer[60..64], GpakArchiveInspector.ComputeCrc32(footer[..60]));
        File.WriteAllBytes(path, bytes);
    }

    private static (byte[] Table, byte[] Strings, byte[] Hashes, ulong Buckets) BuildRawToc(IReadOnlyList<(string Path, byte[] Bytes)> entries)
    {
        using var strings = new MemoryStream();
        var table = new byte[entries.Count * 32];
        int buckets = 16;
        while (buckets < entries.Count * 2) buckets *= 2;
        var hashes = new byte[buckets * 16];
        for (int b = 0; b < buckets; b++) BinaryPrimitives.WriteUInt32LittleEndian(hashes.AsSpan(b * 16 + 8, 4), 0xFFFFFFFFu);
        for (int i = 0; i < entries.Count; i++)
        {
            byte[] key = System.Text.Encoding.UTF8.GetBytes(entries[i].Path);
            ulong hash = GpakArchiveInspector.Fnv1a64(key);
            var record = table.AsSpan(i * 32, 32);
            BinaryPrimitives.WriteUInt64LittleEndian(record[0..8], hash);
            BinaryPrimitives.WriteUInt64LittleEndian(record[8..16], (ulong)strings.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(record[16..20], (uint)key.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(record[20..24], (uint)i);
            strings.Write(key);
            int slot = (int)(hash & (ulong)(buckets - 1));
            while (BinaryPrimitives.ReadUInt32LittleEndian(hashes.AsSpan(slot * 16 + 8, 4)) != 0xFFFFFFFFu) slot = (slot + 1) % buckets;
            BinaryPrimitives.WriteUInt64LittleEndian(hashes.AsSpan(slot * 16, 8), hash);
            BinaryPrimitives.WriteUInt32LittleEndian(hashes.AsSpan(slot * 16 + 8, 4), (uint)i);
        }
        return (table, strings.ToArray(), hashes, (ulong)buckets);
    }
}
