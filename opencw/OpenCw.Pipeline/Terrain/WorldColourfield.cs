using System.Numerics;

namespace OpenCommonwealth.Services.Terrain;

public sealed class WorldColourfield
{
    private const int Q = TerrainLodConstants.PatchQuads;
    private const int V = TerrainLodConstants.PatchVerts;
    public const int CellBytes = V * V * 3;
    public const int CellAngleBytes = V * V;
    public const int CellSurfaceBytes = V * V * TerrainFarSurface.Channels;

    private static readonly byte[] DefaultAngle = { TerrainSurfaceClass.EncodeAngle(TerrainSurfaceClass.DefaultAngle) };
    private static readonly byte[] DefaultSurface = MakeDefaultSurface();

    private readonly Dictionary<(int X, int Y), byte[]> _cells = new();
    private readonly Dictionary<(int X, int Y), byte[]> _angles = new();
    private readonly Dictionary<(int X, int Y), byte[]> _surfaces = new();
    private readonly HashSet<(int X, int Y)> _textured = new();
    private readonly byte[] _default;

    public const float NoLayerGrey = 0.5f;

    public WorldColourfield() : this(new Vector3(NoLayerGrey)) { }

    public WorldColourfield(Vector3 defaultColour)
    {
        _default = new[] { Srgb.LinearToByte(defaultColour.X), Srgb.LinearToByte(defaultColour.Y), Srgb.LinearToByte(defaultColour.Z) };
    }

    private static byte[] MakeDefaultSurface()
    {
        var packed = new byte[TerrainFarSurface.Channels];
        TerrainFarSurface.Default.Write(packed);
        return packed;
    }

    public int CellCount => _cells.Count;
    public IEnumerable<(int X, int Y)> CellCoords => _cells.Keys;
    public bool HasSurface => _surfaces.Count > 0;
    public string MaterialStamp { get; set; } = "";

    public static byte[] Encode(ReadOnlySpan<Vector3> linear)
    {
        if (linear.Length != V * V)
            throw new ArgumentException($"expected {V * V} colours, got {linear.Length}", nameof(linear));
        var rgb = new byte[CellBytes];
        for (int n = 0; n < V * V; n++)
        {
            rgb[n * 3] = Srgb.LinearToByte(linear[n].X);
            rgb[n * 3 + 1] = Srgb.LinearToByte(linear[n].Y);
            rgb[n * 3 + 2] = Srgb.LinearToByte(linear[n].Z);
        }
        return rgb;
    }

    public static byte[] EncodeAngles(ReadOnlySpan<float> degrees)
    {
        if (degrees.Length != V * V)
            throw new ArgumentException($"expected {V * V} angles, got {degrees.Length}", nameof(degrees));
        var encoded = new byte[CellAngleBytes];
        for (int n = 0; n < encoded.Length; n++) encoded[n] = TerrainSurfaceClass.EncodeAngle(degrees[n]);
        return encoded;
    }

    public void SetCellSrgb(int gx, int gy, byte[] srgb, bool textured = false, byte[]? angles = null)
    {
        if (srgb.Length != CellBytes)
            throw new ArgumentException($"expected {CellBytes} bytes, got {srgb.Length}", nameof(srgb));
        if (angles != null && angles.Length != CellAngleBytes)
            throw new ArgumentException($"expected {CellAngleBytes} angles, got {angles.Length}", nameof(angles));
        _cells[(gx, gy)] = (byte[])srgb.Clone();
        if (angles != null) _angles[(gx, gy)] = (byte[])angles.Clone();
        else _angles.Remove((gx, gy));
        if (textured) _textured.Add((gx, gy));
        else _textured.Remove((gx, gy));
    }

    public void ReplaceColours(int gx, int gy, byte[] srgb)
    {
        if (srgb.Length != CellBytes)
            throw new ArgumentException($"expected {CellBytes} bytes, got {srgb.Length}", nameof(srgb));
        if (!_cells.ContainsKey((gx, gy))) throw new KeyNotFoundException($"no colours for cell ({gx}, {gy})");
        _cells[(gx, gy)] = (byte[])srgb.Clone();
    }

    public void SetCellSurface(int gx, int gy, byte[] surface)
    {
        if (surface.Length != CellSurfaceBytes)
            throw new ArgumentException($"expected {CellSurfaceBytes} bytes, got {surface.Length}", nameof(surface));
        _surfaces[(gx, gy)] = (byte[])surface.Clone();
    }

    public void RemoveCell(int gx, int gy)
    {
        _cells.Remove((gx, gy));
        _angles.Remove((gx, gy));
        _surfaces.Remove((gx, gy));
        _textured.Remove((gx, gy));
    }

    public bool IsTextured(int gx, int gy) => _textured.Contains((gx, gy));

    public bool TryGetCell(int gx, int gy, out byte[] srgb) => _cells.TryGetValue((gx, gy), out srgb!);

    public void Sample(long i, long j, Span<byte> rgb)
    {
        if (!TrySample(i, j, rgb)) _default.CopyTo(rgb);
    }

    public bool TrySample(long i, long j, Span<byte> rgb) => TrySample(_cells, 3, i, j, rgb);

    public void SampleRow(long i0, long j, Span<byte> rgb) => SampleRow(_cells, 3, _default, i0, j, rgb);

    public void SampleAngleRow(long i0, long j, Span<byte> angles) => SampleRow(_angles, 1, DefaultAngle, i0, j, angles);

    public void SampleSurfaceRow(long i0, long j, Span<byte> surface) => SampleRow(_surfaces, TerrainFarSurface.Channels, DefaultSurface, i0, j, surface);

    private static bool TrySample(Dictionary<(int X, int Y), byte[]> cells, int stride, long i, long j, Span<byte> dst)
    {
        int gx = (int)TerrainLodConstants.FloorDiv(i, Q), gy = (int)TerrainLodConstants.FloorDiv(j, Q);
        int x = (int)(i - (long)gx * Q), y = (int)(j - (long)gy * Q);

        if (cells.TryGetValue((gx, gy), out var c)) return Copy(c, stride, x, y, dst);
        if (x == 0 && cells.TryGetValue((gx - 1, gy), out c)) return Copy(c, stride, Q, y, dst);
        if (y == 0 && cells.TryGetValue((gx, gy - 1), out c)) return Copy(c, stride, x, Q, dst);
        if (x == 0 && y == 0 && cells.TryGetValue((gx - 1, gy - 1), out c)) return Copy(c, stride, Q, Q, dst);
        return false;
    }

    private static void SampleRow(Dictionary<(int X, int Y), byte[]> cells, int stride, byte[] fallback, long i0, long j, Span<byte> dst)
    {
        int count = dst.Length / stride;
        int gy = (int)TerrainLodConstants.FloorDiv(j, Q);
        int y = (int)(j - (long)gy * Q);
        int n = 0;
        while (n < count)
        {
            long i = i0 + n;
            int gx = (int)TerrainLodConstants.FloorDiv(i, Q);
            int x = (int)(i - (long)gx * Q);
            int run = Math.Min(Q - x, count - n);
            if (cells.TryGetValue((gx, gy), out var own))
            {
                own.AsSpan((y * V + x) * stride, run * stride).CopyTo(dst.Slice(n * stride, run * stride));
            }
            else
            {
                byte[]? south = null;
                if (y == 0) cells.TryGetValue((gx, gy - 1), out south);
                for (int k = 0; k < run; k++)
                {
                    var one = dst.Slice((n + k) * stride, stride);
                    if (x + k == 0 && TrySample(cells, stride, i, j, one)) continue;
                    if (south != null) Copy(south, stride, x + k, Q, one);
                    else fallback.CopyTo(one);
                }
            }
            n += run;
        }
    }

    private static bool Copy(byte[] cell, int stride, int x, int y, Span<byte> dst)
    {
        cell.AsSpan((y * V + x) * stride, stride).CopyTo(dst);
        return true;
    }
}
