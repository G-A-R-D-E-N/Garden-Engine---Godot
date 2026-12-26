using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record HairBakedPartData
{
    public required string MeshName { get; init; }
    public required int SurfaceIndex { get; init; }
    public required string TexturePath { get; init; }
    public required int CardVertexCount { get; init; }
    public required int CardTriangleCount { get; init; }
    public required uint IndexCrc { get; init; }
    public required string StyleId { get; init; }
    public required GardenBakerHairBakeResult Bake { get; init; }
}

public sealed record HairCapBufferData(
    int SkinTriangleCount,
    byte[] Positions,
    byte[] Normals,
    byte[] Density,
    byte[] SkinTriangle,
    byte[] SkinBary)
{
    public int VertexCount => Density.Length / sizeof(float);
}

public sealed record HairManifestEntry
{
    public required string Style { get; init; }
    public required string Gender { get; init; }
    public required string Kind { get; init; }
    public required string MeshName { get; init; }
    public required int SurfaceIndex { get; init; }
    public required int CardVertexCount { get; init; }
    public required int CardTriangleCount { get; init; }
    public required uint IndexCrc { get; init; }
    public required string TexturePath { get; init; }
    public required long StrandCount { get; init; }
    public required string FileName { get; init; }
}

public sealed record HairContainerWriteRequest(
    string Style,
    string Gender,
    string FileName,
    byte[] SrcHash,
    byte[] RefHash,
    IReadOnlyList<HairBakedPartData> Parts,
    HairCapBufferData? Cap);

public static class HairBakeContainer
{
    public const string Magic = "GHCB";
    public const ushort FlagCap = 2;
    public const int StrandRecordBytes = 36;
    public const float GuideRootRadius = 0.00012f;
    public const float GuideTipRadius = 0.000040f;
    public const byte GenderMale = 0;
    public const byte GenderFemale = 1;
    public static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private static readonly Regex NodeSafe = new("[^A-Za-z0-9_-]", RegexOptions.CultureInvariant);

    public static bool IsChildStyle(string style) =>
        style.StartsWith("boy", StringComparison.Ordinal)
        || style.StartsWith("girl", StringComparison.Ordinal)
        || style.StartsWith("child", StringComparison.Ordinal);

    public static string SafeName(string s) => NodeSafe.Replace(s, "_");

    public static string NextWrapperName(string stem, string meshName, HashSet<string> taken)
    {
        string baseName = SafeName($"{stem}_{meshName}");
        string name = baseName;
        for (int n = 2; !taken.Add(name); n++) name = $"{baseName}_{n}";
        return name;
    }

    public static readonly string[] ManifestColumns =
        ["style", "g", "kind", "mesh", "surface", "card_vertices", "card_triangles", "index_crc", "texture", "strands", "file"];

    public static readonly string[] CoverageColumns =
        ["style", "g", "kind", "status", "reason", "file", "bytes", "surfaces", "skipped_surfaces", "strands", "cap_vertices", "cap_unbound", "kept_cards", "unbound", "unbound_strands", "on_skin", "ms", "peak_mb", "tags", "skip_reasons", "detail"];

    public static byte[] BuildGhcbBytes(HairContainerWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        bool hasCap = request.Cap is { VertexCount: >= 3 };
        var header = new HairGhcbHeader
        {
            ContainerVersion = HairBakeStamp.ContainerVersion,
            Flags = hasCap ? FlagCap : (ushort)0,
            StyleId = request.Style,
            Gender = request.Gender == "f" ? GenderFemale : GenderMale,
            ConverterVersion = HairBakeStamp.ConverterVersion,
            StrandFormatVersion = HairBakeStamp.StrandFormatVersion,
            SrcHash = request.SrcHash,
            OptsHash = HairBakeStamp.OptsHash,
            RefHeadHash = request.RefHash,
            HeadRotation = [0f, 0f, 0f, 1f],
            HeadOrigin = [0f, (float)HairBakeStamp.HeadLift, 0f],
        };
        var surfaces = new HairGhcbSurface[request.Parts.Count];
        for (int i = 0; i < request.Parts.Count; i++) surfaces[i] = ToGhcbSurface(request.Parts[i]);
        HairGhcbCap? cap = hasCap && request.Cap is { } c
            ? new HairGhcbCap
            {
                SkinTriangleCount = c.SkinTriangleCount,
                Positions = c.Positions,
                Normals = c.Normals,
                Density = c.Density,
                SkinTriangle = c.SkinTriangle,
                SkinBary = c.SkinBary,
            }
            : null;
        return HairGhcbSerializer.Serialize(new HairGhcbPayload { Header = header, Surfaces = surfaces, Cap = cap });
    }

    public static IReadOnlyList<string> BuildManifestLines(
        string bakesRoot,
        IEnumerable<(string FileName, string Line)> built,
        IReadOnlySet<string>? replaceFiles = null)
    {
        var lines = new List<string> { string.Join('\t', ManifestColumns) };
        var rows = new List<(string FileName, string Line)>();
        if (replaceFiles != null) AddPreservedManifestRows(bakesRoot, replaceFiles, rows);
        rows.AddRange(built.Where(r => File.Exists(Path.Combine(bakesRoot, "styles", r.FileName))));
        foreach (var row in rows.OrderBy(r => r.FileName, StringComparer.Ordinal)) lines.Add(row.Line);
        return lines;
    }

    private static void AddPreservedManifestRows(
        string bakesRoot,
        IReadOnlySet<string> replaceFiles,
        List<(string FileName, string Line)> rows) =>
        rows.AddRange(PreviousManifestRows(bakesRoot).Where(r =>
            !replaceFiles.Contains(r.FileName) && File.Exists(Path.Combine(bakesRoot, "styles", r.FileName))));

    public static IEnumerable<(string FileName, string Line)> PreviousManifestRows(string bakesRoot)
    {
        string manifestPath = HairBakeLayout.ManifestPath(bakesRoot);
        if (!File.Exists(manifestPath)) yield break;
        foreach (string line in File.ReadAllLines(manifestPath).Skip(1))
        {
            string[] cols = line.Split('\t');
            if (cols.Length > 10) yield return (cols[10], line);
        }
    }

    public static void KeepPreviousCoverage(string coveragePath, List<string> rows, IReadOnlySet<string> keys)
    {
        if (keys.Count == 0) return;
        // The catalog reads a missing row as OK, so a kept bake never keeps this run's row.
        rows.RemoveAll(line => keys.Contains(CoverageKey(line)));
        if (File.Exists(coveragePath))
            rows.AddRange(File.ReadAllLines(coveragePath).Skip(1).Where(line => keys.Contains(CoverageKey(line))));
    }

    private static string CoverageKey(string row)
    {
        string[] cols = row.Split('\t');
        return cols.Length < 2 ? "" : $"{cols[0]}_{cols[1]}";
    }

    public static IReadOnlyList<string> MergeCoverageLines(
        string coveragePath,
        IReadOnlyList<string> newRows,
        IReadOnlySet<string>? replaceKeys)
    {
        var lines = new List<string> { CoverageHeaderLine() };
        if (replaceKeys != null && File.Exists(coveragePath))
        {
            foreach (string line in File.ReadAllLines(coveragePath).Skip(1))
            {
                if (line.Length == 0) continue;
                string key = CoverageKey(line);
                if (key.Length == 0 || replaceKeys.Contains(key)) continue;
                lines.Add(line);
            }
        }
        lines.AddRange(newRows.Select(row => row.Replace('\r', ' ').Replace('\n', ' ')));
        return lines;
    }

    public static string CleanCell(string value) =>
        value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    public static string BuildManifestRow(HairManifestEntry entry)
    {
        var inv = CultureInfo.InvariantCulture;
        return string.Join('\t',
        [
            CleanCell(entry.Style), CleanCell(entry.Gender), CleanCell(entry.Kind), CleanCell(entry.MeshName),
            entry.SurfaceIndex.ToString(inv),
            entry.CardVertexCount.ToString(inv),
            entry.CardTriangleCount.ToString(inv),
            entry.IndexCrc.ToString("x8", inv),
            CleanCell(entry.TexturePath),
            entry.StrandCount.ToString(inv),
            CleanCell(entry.FileName),
        ]);
    }

    public static IEnumerable<string> BuildManifestRows(IEnumerable<HairManifestEntry> entries) =>
        entries.Select(BuildManifestRow);

    public static IEnumerable<string> BuildManifestRows(HairContainerWriteRequest req) =>
        req.Parts.Select(part => BuildManifestRow(new HairManifestEntry
        {
            Style = req.Style,
            Gender = req.Gender,
            Kind = "hair",
            MeshName = part.MeshName,
            SurfaceIndex = part.SurfaceIndex,
            CardVertexCount = part.CardVertexCount,
            CardTriangleCount = part.CardTriangleCount,
            IndexCrc = part.IndexCrc,
            TexturePath = part.TexturePath,
            StrandCount = Decode(part.Bake.RootsBase64).Length / StrandRecordBytes,
            FileName = req.FileName,
        }));

    public static string SidecarPath(string bakesRoot, string key) =>
        Path.Combine(bakesRoot, "state", key + ".surfaces.tsv");

    public static string ComputeExpectKey(byte[] srcHash, byte[] optsHash, byte[] refHash)
    {
        byte[] combined = new byte[srcHash.Length + optsHash.Length + refHash.Length];
        Buffer.BlockCopy(srcHash, 0, combined, 0, srcHash.Length);
        Buffer.BlockCopy(optsHash, 0, combined, srcHash.Length, optsHash.Length);
        Buffer.BlockCopy(refHash, 0, combined, srcHash.Length + optsHash.Length, refHash.Length);
        return HairBakeStamp.Hex(SHA256.HashData(combined), 8);
    }

    public static void WriteSidecar(string bakesRoot, string key, string expectKey, IEnumerable<string> manifestRows) =>
        WriteAtomicLines(SidecarPath(bakesRoot, key), new[] { "key=" + expectKey }.Concat(manifestRows));

    public static bool BakedFrom(string bakesRoot, string key, HairContainerWriteRequest request) =>
        ReadSidecar(bakesRoot, key).Key == ComputeExpectKey(request.SrcHash, HairBakeStamp.OptsHash, request.RefHash);

    public static (string? Key, long Strands) ReadSidecar(string bakesRoot, string key)
    {
        try
        {
            var lines = File.ReadAllLines(SidecarPath(bakesRoot, key));
            if (lines.Length == 0 || !lines[0].StartsWith("key=", StringComparison.Ordinal)) return (null, 0);
            long strands = 0;
            foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
            {
                var c = line.Split('\t');
                if (c.Length > 9 && long.TryParse(c[9], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n)) strands += n;
            }
            return (lines[0][4..], strands);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, 0); }
    }

    public static void HashText(IncrementalHash h, string text)
    {
        byte[] raw = Encoding.UTF8.GetBytes(text);
        HashInt(h, raw.Length);
        h.AppendData(raw);
    }

    public static void HashInt(IncrementalHash h, long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        h.AppendData(buf);
    }

    public static void HashFloat(IncrementalHash h, float value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(buf, value);
        h.AppendData(buf);
    }

    public static void HashFloat3(IncrementalHash h, float x, float y, float z)
    {
        HashFloat(h, x);
        HashFloat(h, y);
        HashFloat(h, z);
    }

    public static void HashHeadFrame(IncrementalHash h, double headLift)
    {
        HashFloat3(h, 1f, 0f, 0f);
        HashFloat3(h, 0f, 1f, 0f);
        HashFloat3(h, 0f, 0f, 1f);
        HashFloat3(h, 0f, (float)headLift, 0f);
    }

    public static void HashRefHeadSurface(IncrementalHash h, int surfaceIndex, ReadOnlySpan<float> positions, ReadOnlySpan<int> indices)
    {
        HashInt(h, surfaceIndex);
        HashInt(h, positions.Length / 3);
        HashInt(h, indices.Length);
        for (int i = 0; i < positions.Length; i++) HashFloat(h, positions[i]);
        h.AppendData(MemoryMarshal.AsBytes(indices));
    }

    public static void HashSrcFile(IncrementalHash h, string normalizedPath, byte[] bytes)
    {
        HashText(h, normalizedPath);
        HashInt(h, bytes.LongLength);
        h.AppendData(bytes);
    }

    public static void HashSrcTexture(IncrementalHash h, string? texturePath, byte[]? digest)
    {
        if (string.IsNullOrEmpty(texturePath))
        {
            HashText(h, "no-texture");
            return;
        }
        HashText(h, texturePath);
        HashInt(h, digest?.Length ?? 0);
        if (digest != null) h.AppendData(digest);
    }

    public static string CoverageHeaderLine() => string.Join('\t', CoverageColumns);

    // The catalog rejects the whole coverage file on a broken row, so a diagnostic stays inside its cell.
    public static string CoverageText(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ');

    public static string CoverageRowLine(HairContainerWriteRequest req, long bytes, int skippedSurfaces, string skipDetail)
    {
        skipDetail = CoverageText(skipDetail);
        long strands = req.Parts.Sum(p => Decode(p.Bake.RootsBase64).Length / StrandRecordBytes);
        string status = bytes <= 0 ? "FAILED" : skippedSurfaces > 0 ? "PARTIAL" : "OK";
        string detail = CleanCell(skipDetail);
        string reason = status == "OK" ? "" : detail;
        string inv = bytes > 0 ? bytes.ToString(CultureInfo.InvariantCulture) : "";
        int capVerts = req.Cap?.VertexCount ?? 0;
        return string.Join('\t',
        [
            CleanCell(req.Style), CleanCell(req.Gender), "hair", status, reason,
            bytes > 0 ? CleanCell(req.FileName) : "", inv, req.Parts.Count.ToString(CultureInfo.InvariantCulture),
            skippedSurfaces.ToString(CultureInfo.InvariantCulture), strands.ToString(CultureInfo.InvariantCulture),
            capVerts.ToString(CultureInfo.InvariantCulture), "0", "0",
            "", "", "", "", "", "", detail, reason,
        ]);
    }

    public static void WriteAtomic(string path, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + $".tmp_{Environment.ProcessId}_{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            OpenCommonwealth.Services.ProcessTemp.MoveWithRetry(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public static void WriteAtomicLines(string path, IEnumerable<string> lines) =>
        WriteAtomic(path, Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));

    public static float[] CapCoverage(ReadOnlySpan<float> uvs)
    {
        var coverage = new float[uvs.Length / 2];
        for (int i = 0; i < coverage.Length; i++) coverage[i] = Math.Clamp(uvs[i * 2 + 1], 0f, 1f);
        return coverage;
    }

    public static HairCapBufferData CapFromNative(GardenBakerScalpCapResult res, int skinTriangleCount)
    {
        var coverage = CapCoverage(MemoryMarshal.Cast<byte, float>(Decode(res.UvsBase64)));
        var uvw = MemoryMarshal.Cast<byte, float>(Decode(res.SkinBaryBase64));
        var bary = new float[uvw.Length / 3 * 2];
        for (int i = 0; i < bary.Length; i++) bary[i] = uvw[i / 2 * 3 + i % 2];
        return new HairCapBufferData(
            skinTriangleCount,
            Decode(res.PositionsBase64),
            Decode(res.NormalsBase64),
            MemoryMarshal.AsBytes<float>(coverage).ToArray(),
            Decode(res.SkinTriangleBase64),
            MemoryMarshal.AsBytes<float>(bary).ToArray());
    }

    public static uint IndexCrc(ReadOnlySpan<int> indices) => Crc32(MemoryMarshal.AsBytes(indices));

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data) crc = Crc32Table[(crc ^ b) & 0xFFu] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1u) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    public static byte[] Decode(string? b64) =>
        string.IsNullOrEmpty(b64) ? [] : Convert.FromBase64String(b64);

    public static void WriteText(BinaryWriter w, string text)
    {
        byte[] raw = StrictUtf8.GetBytes(text);
        w.Write((ushort)raw.Length);
        w.Write(raw);
    }

    public static void WriteBindings(BinaryWriter w, int[] tri, float[] bary)
    {
        for (int i = 0; i < tri.Length; i++)
        {
            w.Write(tri[i]);
            w.Write(bary[i * 2]);
            w.Write(bary[i * 2 + 1]);
        }
    }

    public static void WriteInterleavedBindings(BinaryWriter w, byte[] triBytes, byte[] baryBytes)
    {
        var tris = MemoryMarshal.Cast<byte, int>(triBytes);
        var bary = MemoryMarshal.Cast<byte, float>(baryBytes);
        for (int i = 0; i < tris.Length; i++)
        {
            w.Write(tris[i]);
            w.Write(i * 2 < bary.Length ? bary[i * 2] : 0f);
            w.Write(i * 2 + 1 < bary.Length ? bary[i * 2 + 1] : 0f);
        }
    }

    private static HairGhcbSurface ToGhcbSurface(HairBakedPartData part)
    {
        var b = part.Bake;
        byte[] guideRest = Decode(b.GuideRestBase64);
        byte[] roots = Decode(b.RootsBase64);
        byte[] strandRest = Decode(b.StrandRestBase64);
        int gnv = HairBakeStamp.GuidePoints;
        int nv = HairBakeStamp.StrandPoints;
        int guideCount = guideRest.Length / (gnv * 3 * sizeof(float));
        int strandCount = roots.Length / StrandRecordBytes;
        var radii = new byte[guideCount * HairGhcbSerializer.GuideRecordBytes];
        for (int g = 0; g < guideCount; g++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(radii.AsSpan(g * 8, 4), GuideRootRadius);
            BinaryPrimitives.WriteSingleLittleEndian(radii.AsSpan(g * 8 + 4, 4), GuideTipRadius);
        }
        return new HairGhcbSurface
        {
            MeshName = part.MeshName,
            SurfaceIndex = part.SurfaceIndex,
            TexturePath = part.TexturePath,
            Natural = b.Natural,
            MeanColor = b.MeanColor is { Length: >= 3 } ? [b.MeanColor[0], b.MeanColor[1], b.MeanColor[2]] : [1f, 1f, 1f],
            GroomPath = part.StyleId,
            GroomStyleId = part.StyleId,
            GroomVersion = HairBakeStamp.StrandFormatVersion,
            GroomFlags = HairGhcbSerializer.FlagCurl,
            GroomToolVersion = HairBakeStamp.ConverterVersion,
            GroomFitted = true,
            GuideCount = guideCount,
            GuidePointCount = gnv,
            StrandCount = strandCount,
            StrandPointCount = nv,
            Bounds = HairGhcbSerializer.ComputeBounds(strandRest),
            GuideRadii = radii,
            GuideRest = guideRest,
            GuideFrames = Decode(b.GuideFramesBase64),
            Stiffness = Decode(b.StiffnessBase64),
            Strands = roots,
            StrandRest = strandRest,
            CardVertexCount = part.CardVertexCount,
            CardTriangleCount = part.CardTriangleCount,
            PointAttributes = Decode(b.PointAttributesBase64),
            StrandTriangle = Decode(b.StrandTriangleBase64),
            StrandBary = Decode(b.StrandBaryBase64),
            GuideTriangle = Decode(b.GuideTriangleBase64),
            GuideBary = Decode(b.GuideBaryBase64),
        };
    }
}
