using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record ClusterTreeMergeResult(int Meshes, int Trees, long Bytes, int Parts);

public static partial class ClusterTreePack
{
    public const string PackFileName = "Fallout4 - Trees.gvp";
    public const string NamesRoot = "res://Converted/";
    public const string Extension = ".gvp";
    private const string NamesSuffix = "_names.txt";
    private const uint PackMagic = 0x31505647;
    private const uint TreeMagic = 0x31545647;
    private const int Version = 1;
    private const int HeadBytes = 32;
    private const int EntryBytes = 32;
    private const int KeyBytes = 16;
    private const int SetHashStart = 32;

    private sealed record Source(FileStream File, string Path);

    private readonly record struct Place(Source From, long Start, int Size, int Blocks);

    public static string PartFor(string meshPack) => Path.Combine(Path.GetDirectoryName(meshPack) ?? "", ChunkNumber().Replace(Path.GetFileNameWithoutExtension(meshPack), "") + Extension);

    public static string NamesFor(string pack) => Path.ChangeExtension(pack, null) + NamesSuffix;

    public static IReadOnlyList<string> CommittedParts(string outDir) =>
        [.. GpakCacheDiscovery.PackFamily(outDir, MeshesStageSupport.MeshesPackFileName).Select(PartFor).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).Order(StringComparer.OrdinalIgnoreCase)];

    [GeneratedRegex(@"_\d{2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChunkNumber();

    public static ClusterTreeMergeResult Merge(string outDir, bool keepOld)
    {
        string target = Path.Combine(outDir, PackFileName);
        var parts = CommittedParts(outDir);
        List<string> inputs = keepOld && File.Exists(target) && File.Exists(NamesFor(target)) ? [target, .. parts] : [.. parts];
        if (parts.Count == 0) return File.Exists(target) ? Describe(target) : new ClusterTreeMergeResult(0, 0, 0, 0);
        string packTemp = target + ".tmp", namesTemp = NamesFor(target) + ".tmp";
        var places = new Dictionary<UInt128, Place>();
        var names = new SortedDictionary<string, UInt128>(StringComparer.Ordinal);
        var sources = new List<Source>();
        int trees;
        long bytes;
        try
        {
            foreach (string input in inputs)
            {
                var source = new Source(File.OpenRead(input), input);
                sources.Add(source);
                foreach (var (key, place) in ReadIndex(source)) places[key] = place;
                foreach (string line in File.ReadLines(NamesFor(input)))
                    if (line.Length > 0) names[line] = KeyOf(line);
            }
            foreach (string gone in names.Where(name => !places.ContainsKey(name.Value)).Select(static name => name.Key).ToList()) names.Remove(gone);
            if (names.Count != places.Count) throw new InvalidDataException($"{PackFileName}: {places.Count} meshes but {names.Count} names");
            (trees, bytes) = Write(packTemp, places);
            File.WriteAllText(namesTemp, string.Concat(names.Keys.Select(static name => name + "\n")), new UTF8Encoding(false));
        }
        finally
        {
            foreach (var source in sources) source.File.Dispose();
        }
        File.Move(packTemp, target, overwrite: true);
        File.Move(namesTemp, NamesFor(target), overwrite: true);
        foreach (string part in parts)
        {
            File.Delete(part);
            File.Delete(NamesFor(part));
        }
        return new ClusterTreeMergeResult(places.Count, trees, bytes, parts.Count);
    }

    public static void DropPartsWithoutMeshes(string outDir)
    {
        string stem = Path.GetFileNameWithoutExtension(MeshesStageSupport.MeshesPackFileName);
        var kept = CommittedParts(outDir).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string part in Directory.EnumerateFiles(outDir, stem + "*" + Extension).Where(part => !kept.Contains(part)).ToList())
        {
            File.Delete(part);
            File.Delete(NamesFor(part));
        }
    }

    public static UInt128 KeyOf(string meshPath) => BinaryPrimitives.ReadUInt128BigEndian(MD5.HashData(Encoding.UTF8.GetBytes(meshPath)));

    private static ClusterTreeMergeResult Describe(string pack)
    {
        using var file = File.OpenRead(pack);
        return new ClusterTreeMergeResult(ReadIndex(new Source(file, pack)).Count, 0, file.Length, 0);
    }

    private static List<(UInt128 Key, Place Place)> ReadIndex(Source source)
    {
        var file = source.File;
        Span<byte> head = stackalloc byte[HeadBytes];
        file.ReadExactly(head);
        int count = BinaryPrimitives.ReadInt32LittleEndian(head[12..]);
        long start = BinaryPrimitives.ReadInt64LittleEndian(head[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != PackMagic
            || BinaryPrimitives.ReadInt32LittleEndian(head[4..]) != Version
            || BinaryPrimitives.ReadInt64LittleEndian(head[24..]) != file.Length
            || count < 0 || start < HeadBytes || start + (long)count * EntryBytes > file.Length)
            throw new InvalidDataException($"{source.Path} is not a whole tree pack");
        var entries = new byte[checked(count * EntryBytes)];
        file.Position = start;
        file.ReadExactly(entries);
        var index = new List<(UInt128, Place)>(count);
        for (int at = 0; at < entries.Length; at += EntryBytes)
        {
            var entry = entries.AsSpan(at, EntryBytes);
            var place = new Place(source, BinaryPrimitives.ReadInt64LittleEndian(entry[16..]), BinaryPrimitives.ReadInt32LittleEndian(entry[24..]), BinaryPrimitives.ReadInt32LittleEndian(entry[28..]));
            if (place.Start < HeadBytes || place.Size < SetHashStart + KeyBytes || place.Start + place.Size > file.Length)
                throw new InvalidDataException($"{source.Path} names a tree outside the file");
            index.Add((BinaryPrimitives.ReadUInt128BigEndian(entry), place));
        }
        return index;
    }

    private static (int Trees, long Bytes) Write(string path, Dictionary<UInt128, Place> places)
    {
        using var file = File.Create(path);
        long indexEnd = HeadBytes + (long)places.Count * EntryBytes;
        file.Position = indexEnd;
        var stored = new Dictionary<UInt128, long>();
        var starts = new Dictionary<UInt128, long>(places.Count);
        foreach (var (key, place) in places.OrderBy(static place => place.Value.From.Path, StringComparer.Ordinal).ThenBy(static place => place.Value.Start))
        {
            var blob = new byte[place.Size];
            place.From.File.Position = place.Start;
            place.From.File.ReadExactly(blob);
            if (BinaryPrimitives.ReadUInt32LittleEndian(blob) != TreeMagic) throw new InvalidDataException($"{place.From.Path} holds a damaged tree");
            var set = BinaryPrimitives.ReadUInt128BigEndian(blob.AsSpan(SetHashStart));
            if (!stored.TryGetValue(set, out long start))
            {
                stored[set] = start = file.Position;
                file.Write(blob);
            }
            starts[key] = start;
        }
        var entries = new byte[checked(places.Count * EntryBytes)];
        int at = 0;
        foreach (var (key, place) in places.OrderBy(static place => place.Key))
        {
            var entry = entries.AsSpan(at, EntryBytes);
            BinaryPrimitives.WriteUInt128BigEndian(entry, key);
            BinaryPrimitives.WriteInt64LittleEndian(entry[16..], starts[key]);
            BinaryPrimitives.WriteInt32LittleEndian(entry[24..], place.Size);
            BinaryPrimitives.WriteInt32LittleEndian(entry[28..], place.Blocks);
            at += EntryBytes;
        }
        long total = file.Position;
        Span<byte> head = stackalloc byte[HeadBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(head, PackMagic);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], Version);
        BinaryPrimitives.WriteInt32LittleEndian(head[8..], HeadBytes);
        BinaryPrimitives.WriteInt32LittleEndian(head[12..], places.Count);
        BinaryPrimitives.WriteInt64LittleEndian(head[16..], HeadBytes);
        BinaryPrimitives.WriteInt64LittleEndian(head[24..], total);
        file.Position = 0;
        file.Write(head);
        file.Write(entries);
        return (stored.Count, total);
    }
}

public static class PictureColor
{
    private const int HeaderBytes = 128;
    private const int ColorBlockBytes = 8;
    private const int PixelsPerBlock = 16;

    public static float[]? Average(ReadOnlySpan<byte> dds)
    {
        if (dds.Length < HeaderBytes + ColorBlockBytes || !dds.StartsWith("DDS "u8)) return null;
        int height = Number(dds, 12), width = Number(dds, 16), levels = Math.Max(1, Number(dds, 28));
        if (Math.Max(width, height) >> Math.Min(levels - 1, 30) != 1) return null;
        var kind = dds.Slice(84, 4);
        if (kind.SequenceEqual("DXT1"u8)) return BlockAverage(dds[^ColorBlockBytes..], fourColors: false);
        if (kind.SequenceEqual("DXT3"u8) || kind.SequenceEqual("DXT5"u8)) return BlockAverage(dds[^ColorBlockBytes..], fourColors: true);
        bool plain = Number(dds, 84) == 0 && Number(dds, 88) == 32 && Number(dds, 92) == 0x00FF0000;
        return plain ? [Linear(dds[^2]), Linear(dds[^3]), Linear(dds[^4])] : null;
    }

    private static int Number(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);

    private static float[] BlockAverage(ReadOnlySpan<byte> block, bool fourColors)
    {
        int first = BinaryPrimitives.ReadUInt16LittleEndian(block), second = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
        uint picks = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
        Span<double> sums = stackalloc double[3];
        for (int pixel = 0; pixel < PixelsPerBlock; pixel++, picks >>= 2)
            for (int channel = 0; channel < 3; channel++)
                sums[channel] += Linear(Pick(Expand(first, channel), Expand(second, channel), (int)(picks & 3), fourColors || first > second));
        return [(float)(sums[0] / PixelsPerBlock), (float)(sums[1] / PixelsPerBlock), (float)(sums[2] / PixelsPerBlock)];
    }

    private static int Expand(int color, int channel)
    {
        int bits = channel == 1 ? 6 : 5, value = (color >> (channel == 0 ? 11 : channel == 1 ? 5 : 0)) & ((1 << bits) - 1);
        return (value << (8 - bits)) | (value >> (2 * bits - 8));
    }

    private static int Pick(int first, int second, int number, bool fourColors) => number switch
    {
        0 => first,
        1 => second,
        2 => fourColors ? (2 * first + second) / 3 : (first + second) / 2,
        _ => fourColors ? (first + 2 * second) / 3 : 0,
    };

    private static float Linear(int value)
    {
        double part = value / 255.0;
        return (float)(part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4));
    }
}
