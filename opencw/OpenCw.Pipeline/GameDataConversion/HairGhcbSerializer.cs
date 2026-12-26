using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct HairBindingShape(long Points, int Triangles, string What);

public sealed class HairGhcbHeader
{
    public ushort ContainerVersion { get; init; }
    public ushort Flags { get; init; }
    public string StyleId { get; init; } = "";
    public byte Gender { get; init; }
    public ushort ConverterVersion { get; init; }
    public ushort StrandFormatVersion { get; init; }
    public byte[] SrcHash { get; init; } = [];
    public byte[] OptsHash { get; init; } = [];
    public byte[] RefHeadHash { get; init; } = [];
    public float[] HeadRotation { get; init; } = [0f, 0f, 0f, 1f];
    public float[] HeadOrigin { get; init; } = [0f, 0f, 0f];
    public bool HasCap => (Flags & HairBakeContainer.FlagCap) != 0;
}

public sealed class HairGhcbSurface
{
    public string MeshName { get; init; } = "";
    public int SurfaceIndex { get; init; }
    public string TexturePath { get; init; } = "";
    public int Natural { get; init; }
    public float[] MeanColor { get; init; } = [1f, 1f, 1f];
    public string GroomPath { get; init; } = "";
    public string GroomStyleId { get; init; } = "";
    public ushort GroomVersion { get; init; }
    public ushort GroomFlags { get; init; }
    public ushort GroomToolVersion { get; init; }
    public bool GroomFitted { get; init; }
    public int GuideCount { get; init; }
    public int GuidePointCount { get; init; }
    public int StrandCount { get; init; }
    public int StrandPointCount { get; init; }
    public double[] Bounds { get; init; } = new double[6];
    public byte[] GuideRadii { get; init; } = [];
    public byte[] GuideRest { get; init; } = [];
    public byte[] GuideFrames { get; init; } = [];
    public byte[] Stiffness { get; init; } = [];
    public byte[] Strands { get; init; } = [];
    public byte[] StrandRest { get; init; } = [];
    public int CardVertexCount { get; init; }
    public int CardTriangleCount { get; init; }
    public byte[] PointAttributes { get; init; } = [];
    public byte[] StrandTriangle { get; init; } = [];
    public byte[] StrandBary { get; init; } = [];
    public byte[] GuideTriangle { get; init; } = [];
    public byte[] GuideBary { get; init; } = [];
}

public sealed class HairGhcbCap
{
    public int SkinTriangleCount { get; init; }
    public byte[] Positions { get; init; } = [];
    public byte[] Normals { get; init; } = [];
    public byte[] Density { get; init; } = [];
    public byte[] SkinTriangle { get; init; } = [];
    public byte[] SkinBary { get; init; } = [];
    public int VertexCount => Density.Length / sizeof(float);
}

public sealed class HairGhcbPayload
{
    public required HairGhcbHeader Header { get; init; }
    public required IReadOnlyList<HairGhcbSurface> Surfaces { get; init; }
    public HairGhcbCap? Cap { get; init; }
}

public static class HairGhcbSerializer
{
    public const int HashBytes = 32;
    public const int GuideRecordBytes = 8;
    public const int StrandRecordBytes = HairBakeContainer.StrandRecordBytes;
    public const int BindingBytes = 12;
    public const int AttributeFloats = 8;
    public const ushort FlagCurl = 1;
    public const double UnitTolerance = 1e-3;
    public const double WeightTolerance = 1e-3;
    public const double BaryTolerance = 1e-4;
    public const int MaxSurfaces = 64;
    public const int MinGuides = 1;
    public const int MaxGuides = 65535;
    public const int MinStrands = 1;
    public const int MaxStrands = 262144;
    public const int MinPoints = 2;
    public const int MaxPoints = 64;
    public const int MinCardVertices = 3;
    public const int MaxCardVertices = 1 << 20;
    public const int MinCardTriangles = 1;
    public const int MaxCardTriangles = 1 << 21;
    public const int MinCapVertices = 3;
    public const int MaxCapVertices = 1 << 24;
    public const int MaxCapSkinTriangles = 1 << 21;
    public const int MaxTextBytes = 4096;

    public static byte[] Serialize(HairGhcbPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(payload.Header);
        ArgumentNullException.ThrowIfNull(payload.Surfaces);
        if (HeaderFault(payload.Header, payload.Surfaces.Count) is { } hf)
            throw new ArgumentException($"hair bake: {hf}", nameof(payload));
        for (int i = 0; i < payload.Surfaces.Count; i++)
            if (SurfaceFault(payload.Surfaces[i]) is { } sf)
                throw new ArgumentException($"hair bake surface {i}: {sf}", nameof(payload));
        if (payload.Header.HasCap != (payload.Cap != null))
            throw new ArgumentException(payload.Cap == null
                ? "hair bake: the cap flag is set but the bake has no cap"
                : "hair bake: the bake has a cap but the cap flag is not set", nameof(payload));
        if (payload.Cap != null && CapFault(payload.Cap) is { } cf)
            throw new ArgumentException($"hair bake cap: {cf}", nameof(payload));

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes(HairBakeContainer.Magic));
            WriteHeader(w, payload.Header, payload.Surfaces.Count);
            foreach (var s in payload.Surfaces) WriteSurface(w, s);
            if (payload.Cap != null) WriteCap(w, payload.Cap);
        }
        return ms.ToArray();
    }

    public static string? HeaderFault(HairGhcbHeader h, int surfaceCount)
    {
        if (h.ContainerVersion != HairBakeStamp.ContainerVersion)
            return $"container version {h.ContainerVersion} is not {HairBakeStamp.ContainerVersion}";
        if ((h.Flags & ~HairBakeContainer.FlagCap) != 0)
            return $"flags 0x{h.Flags:X4} set bits other than cap";
        if (TextFault(h.StyleId, "style id", false) is { } t) return t;
        if (h.Gender > HairBakeContainer.GenderFemale) return $"gender {h.Gender} is not 0 (male) or 1 (female)";
        if (h.SrcHash is not { Length: HashBytes }) return $"source hash is not {HashBytes} bytes";
        if (h.OptsHash is not { Length: HashBytes }) return $"options hash is not {HashBytes} bytes";
        if (h.RefHeadHash is not { Length: HashBytes }) return $"reference head hash is not {HashBytes} bytes";
        if (h.HeadRotation is not { Length: 4 } || FirstNonFinite(h.HeadRotation) >= 0)
            return "head frame rotation is not finite";
        double len = QuatLength(h.HeadRotation[0], h.HeadRotation[1], h.HeadRotation[2], h.HeadRotation[3]);
        if (!(Math.Abs(len - 1.0) <= UnitTolerance))
            return $"head frame rotation is not unit length (length {len})";
        if (h.HeadOrigin is not { Length: 3 } || FirstNonFinite(h.HeadOrigin) >= 0)
            return "head frame origin is not finite";
        if (surfaceCount < 1 || surfaceCount > MaxSurfaces)
            return $"surface count {surfaceCount} is outside 1 to {MaxSurfaces}";
        return null;
    }

    public static string? SurfaceFault(HairGhcbSurface s) =>
        MissingSurfaceData(s)
        ?? SurfaceMetaFault(s)
        ?? GroomFault(s)
        ?? SurfaceGeometryFault(s);

    private static string? MissingSurfaceData(HairGhcbSurface s) =>
        s.MeanColor == null || s.Bounds == null || s.GuideRadii == null || s.GuideRest == null
        || s.GuideFrames == null || s.Stiffness == null || s.Strands == null || s.StrandRest == null
        || s.PointAttributes == null || s.StrandTriangle == null || s.StrandBary == null
        || s.GuideTriangle == null || s.GuideBary == null
            ? "a data array or the groom is missing"
            : null;

    private static string? SurfaceMetaFault(HairGhcbSurface s)
    {
        if (TextFault(s.MeshName, "mesh name", false) is { } t1) return t1;
        if (TextFault(s.TexturePath, "texture path", true) is { } t2) return t2;
        if (s.SurfaceIndex < 0 || s.SurfaceIndex > 255) return $"surface index {s.SurfaceIndex} is outside 0 to 255";
        if (s.Natural < 0) return $"natural strand count {s.Natural} is negative";
        return s.MeanColor.Length != 3 || FirstNonFinite(s.MeanColor) >= 0 ? "mean colour is not finite" : null;
    }

    private static string? SurfaceGeometryFault(HairGhcbSurface s)
    {
        long strandPoints = (long)s.StrandCount * s.StrandPointCount;
        long guidePoints = (long)s.GuideCount * s.GuidePointCount;
        long attributes = strandPoints * AttributeFloats;
        long attrActual = s.PointAttributes.LongLength / sizeof(float);
        if (s.PointAttributes.LongLength % sizeof(float) != 0 || attrActual != attributes)
            return $"point attributes hold {attrActual} floats, expected {attributes} ({s.StrandCount} strands x {s.StrandPointCount} points x {AttributeFloats})";
        if (FirstNonFinite(s.PointAttributes) is int a and >= 0) return $"point attribute {a} is not finite";
        if (s.CardVertexCount < MinCardVertices || s.CardVertexCount > MaxCardVertices)
            return $"card vertex count {s.CardVertexCount} is outside {MinCardVertices} to {MaxCardVertices}";
        if (s.CardTriangleCount < MinCardTriangles || s.CardTriangleCount > MaxCardTriangles)
            return $"card triangle count {s.CardTriangleCount} is outside {MinCardTriangles} to {MaxCardTriangles}";
        return BindingFault(s.StrandTriangle, s.StrandBary, new(strandPoints, s.CardTriangleCount, "strand"))
            ?? BindingFault(s.GuideTriangle, s.GuideBary, new(guidePoints, s.CardTriangleCount, "guide"));
    }

    public static string? CapFault(HairGhcbCap c) =>
        CapCountsFault(c) ?? CapArraysFault(c);

    private static string? CapCountsFault(HairGhcbCap c)
    {
        if (c.Positions == null || c.Normals == null || c.Density == null || c.SkinTriangle == null || c.SkinBary == null)
            return "a cap array is missing";
        if (c.Density.Length % sizeof(float) != 0) return "cap density byte length is not a multiple of 4";
        int n = c.VertexCount;
        if (n < MinCapVertices || n > MaxCapVertices) return $"cap vertex count {n} is outside {MinCapVertices} to {MaxCapVertices}";
        if (n % 3 != 0) return $"cap vertex count {n} is not a multiple of 3";
        return c.SkinTriangleCount < 1 || c.SkinTriangleCount > MaxCapSkinTriangles
            ? $"cap skin triangle count {c.SkinTriangleCount} is outside 1 to {MaxCapSkinTriangles}"
            : null;
    }

    private static string? CapArraysFault(HairGhcbCap c)
    {
        int n = c.VertexCount;
        if (c.Positions.LongLength != (long)n * 12) return $"cap positions hold {c.Positions.LongLength / 4} floats, expected {(long)n * 3}";
        if (c.Normals.LongLength != (long)n * 12) return $"cap normals hold {c.Normals.LongLength / 4} floats, expected {(long)n * 3}";
        if (FirstNonFinite(c.Positions) is int p and >= 0) return $"cap position value {p} is not finite";
        if (FirstNonFinite(c.Normals) is int q and >= 0) return $"cap normal value {q} is not finite";
        var density = MemoryMarshal.Cast<byte, float>(c.Density);
        for (int i = 0; i < n; i++)
            if (!(density[i] >= 0f && density[i] <= 1f)) return $"cap density {i} is {density[i]}, not in 0 to 1";
        return BindingFault(c.SkinTriangle, c.SkinBary, new(n, c.SkinTriangleCount, "cap"));
    }

    public static string? TextFault(string? text, string what, bool allowEmpty)
    {
        if (text == null) return $"{what} is missing";
        if (text.Length == 0 && !allowEmpty) return $"{what} is empty";
        foreach (char c in text)
            if (c < 0x20 || c == 0x7F) return $"{what} holds a control character";
        int bytes;
        try { bytes = HairBakeContainer.StrictUtf8.GetByteCount(text); }
        catch (EncoderFallbackException) { return $"{what} is not valid UTF-16 text"; }
        return bytes > MaxTextBytes ? $"{what} is {bytes} bytes, over {MaxTextBytes}" : null;
    }

    public static bool InTriangle(double u, double v) =>
        double.IsFinite(u) && double.IsFinite(v) && u >= -BaryTolerance && v >= -BaryTolerance && u + v <= 1.0 + BaryTolerance;

    public static double[] ComputeBounds(ReadOnlySpan<byte> strandRestBytes)
    {
        var floats = MemoryMarshal.Cast<byte, float>(strandRestBytes);
        if (floats.Length < 3) return new double[6];
        float minX = floats[0], minY = floats[1], minZ = floats[2];
        float maxX = minX, maxY = minY, maxZ = minZ;
        for (int i = 3; i + 2 < floats.Length; i += 3)
        {
            minX = Math.Min(minX, floats[i]); maxX = Math.Max(maxX, floats[i]);
            minY = Math.Min(minY, floats[i + 1]); maxY = Math.Max(maxY, floats[i + 1]);
            minZ = Math.Min(minZ, floats[i + 2]); maxZ = Math.Max(maxZ, floats[i + 2]);
        }
        return [minX, minY, minZ, maxX - minX, maxY - minY, maxZ - minZ];
    }

    private static string? GroomFault(HairGhcbSurface s)
    {
        if (s.GuideCount < MinGuides || s.GuideCount > MaxGuides)
            return $"guide count {s.GuideCount} is outside {MinGuides} to {MaxGuides}";
        if (s.GuidePointCount < MinPoints || s.GuidePointCount > MaxPoints)
            return $"points per guide {s.GuidePointCount} is outside {MinPoints} to {MaxPoints}";
        if (s.StrandCount < MinStrands || s.StrandCount > MaxStrands)
            return $"strand count {s.StrandCount} is outside {MinStrands} to {MaxStrands}";
        if (s.StrandPointCount < MinPoints || s.StrandPointCount > MaxPoints)
            return $"points per strand {s.StrandPointCount} is outside {MinPoints} to {MaxPoints}";
        if (TextFault(s.GroomPath, "groom path", false) is { } t1) return t1;
        if (TextFault(s.GroomStyleId, "groom style id", false) is { } t2) return t2;
        if ((s.GroomFlags & ~FlagCurl) != 0) return $"groom flags 0x{s.GroomFlags:X4} set bits other than curl";
        if (s.Bounds.Length != 6 || !AllFinite(s.Bounds) || s.Bounds[3] < 0.0 || s.Bounds[4] < 0.0 || s.Bounds[5] < 0.0)
            return "groom bounds are not finite with a non-negative size";
        if (CheckGuides(s) is { } gf) return gf;
        if (CheckStrands(s) is { } sf) return sf;
        return null;
    }

    private static string? CheckGuides(HairGhcbSurface s)
    {
        int segs = s.GuidePointCount - 1;
        if (s.GuideRadii.LongLength != (long)s.GuideCount * GuideRecordBytes) return "guide radii length mismatch";
        if (s.GuideRest.LongLength != (long)s.GuideCount * s.GuidePointCount * 12) return "guide rest length mismatch";
        if (s.GuideFrames.LongLength != (long)s.GuideCount * segs * 16) return "guide frames length mismatch";
        if (s.Stiffness.LongLength != (long)s.GuideCount * segs) return "guide stiffness length mismatch";
        var radii = MemoryMarshal.Cast<byte, float>(s.GuideRadii);
        for (int i = 0; i < s.GuideCount; i++)
        {
            float rr = radii[i * 2], tr = radii[i * 2 + 1];
            if (!float.IsFinite(rr) || rr < 0f || !float.IsFinite(tr) || tr < 0f)
                return $"guide {i} radii {rr}, {tr} are not finite and non-negative";
        }
        if (FirstNonFinite(s.GuideRest) is int gr and >= 0) return $"guide rest value {gr} is not finite";
        if (FirstNonFinite(s.GuideFrames) is int gf and >= 0) return $"guide frame value {gf} is not finite";
        var f = MemoryMarshal.Cast<byte, float>(s.GuideFrames);
        for (int i = 0; i + 3 < f.Length; i += 4)
        {
            double len = QuatLength(f[i], f[i + 1], f[i + 2], f[i + 3]);
            if (!(Math.Abs(len - 1.0) <= UnitTolerance)) return $"guide frame {i / 4} is not unit length (length {len})";
        }
        return null;
    }

    private static string? CheckStrands(HairGhcbSurface s)
    {
        if (s.Strands.LongLength != (long)s.StrandCount * StrandRecordBytes) return "strand roots length mismatch";
        if (s.StrandRest.LongLength != (long)s.StrandCount * s.StrandPointCount * 12) return "strand rest length mismatch";
        ReadOnlySpan<byte> roots = s.Strands;
        for (int i = 0; i < s.StrandCount; i++)
        {
            if (StrandGuideFault(roots, i, s.GuideCount) is { } gf) return gf;
            int o = i * StrandRecordBytes;
            float w0 = BinaryPrimitives.ReadSingleLittleEndian(roots.Slice(o + 12, 4));
            float w1 = BinaryPrimitives.ReadSingleLittleEndian(roots.Slice(o + 16, 4));
            float w2 = BinaryPrimitives.ReadSingleLittleEndian(roots.Slice(o + 20, 4));
            if (!float.IsFinite(w0) || !float.IsFinite(w1) || !float.IsFinite(w2) || w0 < 0f || w1 < 0f || w2 < 0f)
                return $"strand {i} weights are not finite and non-negative";
            double sum = (double)w0 + w1 + w2;
            if (!(Math.Abs(sum - 1.0) <= WeightTolerance)) return $"strand {i} weights sum to {sum}, not 1";
            float rw = BinaryPrimitives.ReadSingleLittleEndian(roots.Slice(o + 24, 4));
            float tw = BinaryPrimitives.ReadSingleLittleEndian(roots.Slice(o + 28, 4));
            if (!float.IsFinite(rw) || rw < 0f || !float.IsFinite(tw) || tw < 0f)
                return $"strand {i} widths {rw}, {tw} are not finite and non-negative";
        }
        if (FirstNonFinite(s.StrandRest) is int sr and >= 0) return $"strand rest value {sr} is not finite";
        return null;
    }

    private static string? StrandGuideFault(ReadOnlySpan<byte> roots, int strandIndex, int guideCount)
    {
        int o = strandIndex * StrandRecordBytes;
        uint g0 = BinaryPrimitives.ReadUInt32LittleEndian(roots.Slice(o, 4));
        uint g1 = BinaryPrimitives.ReadUInt32LittleEndian(roots.Slice(o + 4, 4));
        uint g2 = BinaryPrimitives.ReadUInt32LittleEndian(roots.Slice(o + 8, 4));
        uint limit = (uint)guideCount;
        return g0 >= limit || g1 >= limit || g2 >= limit
            ? $"strand {strandIndex} guide index ({g0}, {g1}, {g2}) is outside 0 to {guideCount - 1}"
            : null;
    }

    private static string? BindingFault(ReadOnlySpan<byte> triBytes, ReadOnlySpan<byte> baryBytes, HairBindingShape shape)
    {
        if (triBytes.Length % sizeof(int) != 0 || triBytes.Length / sizeof(int) != shape.Points)
            return $"{shape.What} binding holds {triBytes.Length / sizeof(int)} triangles, expected {shape.Points}";
        if (baryBytes.Length % sizeof(float) != 0 || baryBytes.Length / sizeof(float) != shape.Points * 2)
            return $"{shape.What} binding holds {baryBytes.Length / sizeof(float)} barycentric values, expected {shape.Points * 2}";
        var tri = MemoryMarshal.Cast<byte, int>(triBytes);
        var bary = MemoryMarshal.Cast<byte, float>(baryBytes);
        for (int i = 0; i < tri.Length; i++)
        {
            int t = tri[i];
            if (t < -1 || t >= shape.Triangles) return $"{shape.What} point {i} card triangle {t} is outside -1 to {shape.Triangles - 1}";
            float u = bary[i * 2], v = bary[i * 2 + 1];
            if (!float.IsFinite(u) || !float.IsFinite(v)) return $"{shape.What} point {i} barycentric is not finite";
            if (t >= 0 && !InTriangle(u, v)) return $"{shape.What} point {i} barycentric ({u}, {v}) is not inside card triangle {t}";
        }
        return null;
    }

    private static void WriteHeader(BinaryWriter w, HairGhcbHeader h, int surfaceCount)
    {
        w.Write(h.ContainerVersion);
        w.Write(h.Flags);
        HairBakeContainer.WriteText(w, h.StyleId);
        w.Write(h.Gender);
        w.Write(h.ConverterVersion);
        w.Write(h.StrandFormatVersion);
        w.Write(h.SrcHash);
        w.Write(h.OptsHash);
        w.Write(h.RefHeadHash);
        for (int i = 0; i < 4; i++) w.Write(h.HeadRotation[i]);
        for (int i = 0; i < 3; i++) w.Write(h.HeadOrigin[i]);
        w.Write((ushort)surfaceCount);
    }

    private static void WriteSurface(BinaryWriter w, HairGhcbSurface s)
    {
        HairBakeContainer.WriteText(w, s.MeshName);
        w.Write((byte)s.SurfaceIndex);
        HairBakeContainer.WriteText(w, s.TexturePath);
        w.Write((uint)s.Natural);
        w.Write(s.MeanColor[0]); w.Write(s.MeanColor[1]); w.Write(s.MeanColor[2]);
        HairBakeContainer.WriteText(w, s.GroomPath);
        HairBakeContainer.WriteText(w, s.GroomStyleId);
        w.Write(s.GroomVersion);
        w.Write(s.GroomFlags);
        w.Write(s.GroomToolVersion);
        w.Write((byte)(s.GroomFitted ? 1 : 0));
        w.Write((uint)s.GuideCount);
        w.Write((ushort)s.GuidePointCount);
        w.Write((uint)s.StrandCount);
        w.Write((ushort)s.StrandPointCount);
        for (int i = 0; i < 6; i++) w.Write(s.Bounds[i]);
        w.Write(s.GuideRadii);
        w.Write(s.GuideRest);
        w.Write(s.GuideFrames);
        w.Write(s.Stiffness);
        w.Write(s.Strands);
        w.Write(s.StrandRest);
        w.Write((uint)s.CardVertexCount);
        w.Write((uint)s.CardTriangleCount);
        w.Write((uint)(s.PointAttributes.Length / sizeof(float)));
        w.Write(s.PointAttributes);
        HairBakeContainer.WriteInterleavedBindings(w, s.StrandTriangle, s.StrandBary);
        HairBakeContainer.WriteInterleavedBindings(w, s.GuideTriangle, s.GuideBary);
    }

    private static void WriteCap(BinaryWriter w, HairGhcbCap cap)
    {
        w.Write((uint)cap.VertexCount);
        w.Write((uint)cap.SkinTriangleCount);
        w.Write(cap.Positions);
        w.Write(cap.Normals);
        w.Write(cap.Density);
        HairBakeContainer.WriteInterleavedBindings(w, cap.SkinTriangle, cap.SkinBary);
    }

    private static double QuatLength(float x, float y, float z, float w) =>
        Math.Sqrt((double)x * x + (double)y * y + (double)z * z + (double)w * w);

    private static bool AllFinite(double[] values)
    {
        for (int i = 0; i < values.Length; i++)
            if (!double.IsFinite(values[i])) return false;
        return true;
    }

    private static int FirstNonFinite(float[] values) => Array.FindIndex(values, static v => !float.IsFinite(v));

    private static int FirstNonFinite(ReadOnlySpan<byte> bytes)
    {
        var floats = MemoryMarshal.Cast<byte, float>(bytes);
        for (int i = 0; i < floats.Length; i++)
            if (!float.IsFinite(floats[i])) return i;
        return -1;
    }
}
