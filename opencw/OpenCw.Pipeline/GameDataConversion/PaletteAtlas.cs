using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services.Materials;

public sealed record PaletteAtlasPackRequest(
    int[] Tris,
    Vector3[] Positions,
    double[] TexUvs,
    float[] Rows,
    int DiffuseWidth,
    int DiffuseHeight,
    float[]? AlphaRows,
    int Cap,
    int Pad,
    int PackAttempts,
    double Shrink,
    double MaxOutsideShare);

public sealed record PaletteUvRows(int[] Tris, float[] Uvs, float[] Reds);

public readonly record struct PaletteAtlasGrid(int Width, int Height, double Scale);

public sealed class PaletteAtlasGeometry
{
    public required int[] Vertex { get; init; }
    public required float[] Uv { get; init; }
    public required int[] Tris { get; init; }
    public required float[] Rows { get; init; }
    public required int[] TriChart { get; init; }
    public required double[] Affine { get; init; }
    public required bool[] Outside { get; init; }
    public float[]? AlphaRows { get; init; }
}

public sealed class PaletteAtlas
{
    private const int Cap = 4096;
    private const int PackAttempts = 64;
    private const double Shrink = 0.95;
    private const double MaxOutsideShare = 0.1;

    private readonly int[] _triChart;
    private readonly double[] _affine;

    public int Width { get; }
    public int Height { get; }
    public double Scale { get; }
    public int[] Vertex { get; }
    public float[] Uv { get; }
    public int[] Tris { get; }
    public float[] Rows { get; }
    public float[]? AlphaRows { get; }
    public bool[] Outside { get; }

    public PaletteAtlas(PaletteAtlasGrid grid, PaletteAtlasGeometry geometry)
    {
        Width = grid.Width;
        Height = grid.Height;
        Scale = grid.Scale;
        Vertex = geometry.Vertex;
        Uv = geometry.Uv;
        Tris = geometry.Tris;
        Rows = geometry.Rows;
        _triChart = geometry.TriChart;
        _affine = geometry.Affine;
        Outside = geometry.Outside;
        AlphaRows = geometry.AlphaRows;
    }

    public static Func<PaletteAtlasPackRequest, PaletteAtlas?>? NativeAtlasPacker { get; set; }

    public static PaletteAtlas? CreateAtlas(Func<int, (double U, double V)> textureUv, int[] tris, float[] uvs, float[] vertexRows,
        Vector3[] positions, int diffuseW, int diffuseH, float[]? vertexAlphaRows = null)
    {
        int vertexCount = uvs.Length / 2;
        if (NativeAtlasPacker is { } packer && vertexCount > 0 && tris.Length >= 3)
        {
            var texUvs = new double[vertexCount * 2];
            for (int v = 0; v < vertexCount; v++)
            {
                var (tu, tv) = textureUv(v);
                texUvs[v * 2] = double.IsFinite(tu) ? tu : 0.0;
                texUvs[v * 2 + 1] = double.IsFinite(tv) ? tv : 0.0;
            }
            var req = new PaletteAtlasPackRequest(
                Tris: tris,
                Positions: positions,
                TexUvs: texUvs,
                Rows: vertexRows,
                DiffuseWidth: diffuseW,
                DiffuseHeight: diffuseH,
                AlphaRows: vertexAlphaRows,
                Cap: Cap,
                Pad: PaletteAtlasPacker.Pad,
                PackAttempts: PackAttempts,
                Shrink: Shrink,
                MaxOutsideShare: MaxOutsideShare);
            if (packer(req) is { } native)
                return native;
        }
        var x = new double[vertexCount];
        var y = new double[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            var (tu, tv) = textureUv(v);
            x[v] = double.IsFinite(tu) ? tu * diffuseW : 0;
            y[v] = double.IsFinite(tv) ? tv * diffuseH : 0;
        }

        double area = 0;
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            int a = tris[i], b = tris[i + 1], c = tris[i + 2];
            area += Math.Abs((x[b] - x[a]) * (y[c] - y[a]) - (x[c] - x[a]) * (y[b] - y[a])) * 0.5;
        }
        if (!(area > 0) || !double.IsFinite(area)) return null;
        double density = Math.Min(1, Cap / Math.Sqrt(area));
        double limit = 2 * Cap / density;
        var outside = new bool[tris.Length / 3];
        double surface = 0, outsideSurface = 0;
        for (int t = 0; t < outside.Length; t++)
        {
            int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
            outside[t] = PaletteRaster.Max3(x[a], x[b], x[c]) - PaletteRaster.Min3(x[a], x[b], x[c]) > limit
                         || PaletteRaster.Max3(y[a], y[b], y[c]) - PaletteRaster.Min3(y[a], y[b], y[c]) > limit;
            double patch = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).Length();
            surface += patch;
            if (outside[t]) outsideSurface += patch;
        }
        if (outsideSurface > surface * MaxOutsideShare) Array.Clear(outside);
        tris = tris.Where((_, i) => !outside[i / 3]).ToArray();
        if (tris.Length == 0) return null;
        double span = Math.Min(limit, Math.Max(tris.Max(v => x[v]) - tris.Min(v => x[v]),
            tris.Max(v => y[v]) - tris.Min(v => y[v])));
        double cell = Math.Min(density, (Cap - 2) / Math.Max(1, span));
        int grid = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Ceiling(span * cell + 2));
        var (chartOf, box, charts) = PaletteAtlasPacker.Charts(tris, x, y, cell, grid, limit);

        var bx = new double[charts];
        var by = new double[charts];
        var bw = new double[charts];
        var bh = new double[charts];
        double maxDim = 1, boxArea = 0;
        for (int c = 0; c < charts; c++)
        {
            bx[c] = Math.Floor(box[c * 4]);
            by[c] = Math.Floor(box[c * 4 + 1]);
            bw[c] = Math.Ceiling(box[c * 4 + 2]) - bx[c];
            bh[c] = Math.Ceiling(box[c * 4 + 3]) - by[c];
            maxDim = Math.Max(maxDim, Math.Max(bw[c], bh[c]));
            boxArea += bw[c] * bh[c];
        }
        var order = Enumerable.Range(0, charts).OrderByDescending(c => bh[c]).ToArray();
        double s = Math.Min(1, Math.Min((Cap - 2 * PaletteAtlasPacker.Pad) / maxDim, Cap / Math.Sqrt(Math.Max(1, boxArea))));
        for (int attempt = 0; attempt < PackAttempts; attempt++, s *= Shrink)
        {
            if (PaletteAtlasPacker.Pack(order, bw, bh, s) is not { } fit) continue;
            var affine = new double[charts * 4];
            for (int c = 0; c < charts; c++)
            {
                affine[c * 4] = fit.W / (s * diffuseW);
                affine[c * 4 + 1] = (bx[c] - fit.X[c] / s) / diffuseW - Math.Floor(bx[c] / diffuseW);
                affine[c * 4 + 2] = fit.H / (s * diffuseH);
                affine[c * 4 + 3] = (by[c] - fit.Y[c] / s) / diffuseH - Math.Floor(by[c] / diffuseH);
            }

            var index = new Dictionary<long, int>();
            var vertex = new List<int>();
            var vertexChart = new List<int>();
            var atlasTris = new int[tris.Length];
            for (int i = 0; i < atlasTris.Length; i++)
            {
                int c = chartOf[i / 3];
                long key = ((long)c << 32) | (uint)tris[i];
                if (!index.TryGetValue(key, out int a))
                {
                    a = vertex.Count;
                    index.Add(key, a);
                    vertex.Add(tris[i]);
                    vertexChart.Add(c);
                }
                atlasTris[i] = a;
            }

            var uv = new float[vertex.Count * 2];
            var rows = new float[vertex.Count];
            var alphaRows = vertexAlphaRows == null ? null : new float[vertex.Count];
            for (int a = 0; a < vertex.Count; a++)
            {
                int v = vertex[a], c = vertexChart[a];
                uv[a * 2] = (float)(((x[v] - bx[c]) * s + fit.X[c]) / fit.W);
                uv[a * 2 + 1] = (float)(((y[v] - by[c]) * s + fit.Y[c]) / fit.H);
                rows[a] = vertexRows[v];
                if (alphaRows != null) alphaRows[a] = vertexAlphaRows![v];
            }
            return new PaletteAtlas(
                new PaletteAtlasGrid(fit.W, fit.H, s),
                new PaletteAtlasGeometry
                {
                    Vertex = vertex.ToArray(),
                    Uv = uv,
                    Tris = atlasTris,
                    Rows = rows,
                    TriChart = chartOf,
                    Affine = affine,
                    Outside = outside,
                    AlphaRows = alphaRows,
                });
        }
        return null;
    }

    public LevelMap Map(int level)
    {
        int w = Math.Max(1, Width >> level), h = Math.Max(1, Height >> level);
        var (source, rows) = Paint(w, h, Rows);
        var alphaRows = AlphaRows == null ? null : Paint(w, h, AlphaRows).Rows;

        var around = new int[8];
        var frontier = new List<int>();
        for (int i = 0; i < source.Length; i++)
            if (source[i] >= 0) Spread(i);
        while (frontier.Count > 0)
        {
            var current = frontier;
            frontier = new List<int>();
            foreach (var i in current) Spread(i);
        }
        return new LevelMap(w, h, rows, source, _affine, alphaRows);

        void Spread(int i)
        {
            PaletteRaster.Neighbours(i, w, h, around);
            foreach (var j in around)
            {
                if (source[j] != -1) continue;
                source[j] = source[i] >= 0 ? -2 - i : source[i];
                rows[j] = rows[i];
                if (alphaRows != null) alphaRows[j] = alphaRows[i];
                frontier.Add(j);
            }
        }
    }

    private (int[] Source, float[] Rows) Paint(int w, int h, float[] vertexRows)
    {
        var source = new int[w * h];
        Array.Fill(source, -1);
        var rows = new float[w * h];
        int t = 0;
        Func<int, double, bool> paint = (i, v) =>
        {
            source[i] = _triChart[t];
            rows[i] = (float)v;
            return true;
        };
        Func<int, double, bool> outline = (i, v) => source[i] >= 0 || paint(i, v);
        for (t = 0; t < _triChart.Length; t++) PaletteRaster.Raster(paint, w, h, Tri(t, vertexRows));
        for (t = 0; t < _triChart.Length; t++) PaletteRaster.Edges(outline, w, h, Tri(t, vertexRows));
        return (source, rows);
    }

    public sealed class LevelMap(int width, int height, float[] rows, int[] source, double[] affine,
        float[]? alphaRows = null)
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public float[] Rows { get; } = rows;
        public float[]? AlphaRows { get; } = alphaRows;
        public int[] Source => source;
        public double[] Affine => affine;

        public (float U, float V) SourceUv(int texel)
        {
            int from = source[texel] <= -2 ? -2 - source[texel] : texel;
            if (source[from] < 0) return (0f, 0f);
            int c = source[from] * 4;
            return ((float)((from % Width + 0.5) / Width * affine[c] + affine[c + 1]),
                (float)((from / Width + 0.5) / Height * affine[c + 2] + affine[c + 3]));
        }
    }

    public int SourceLevel(int level) => Math.Max(0, (int)Math.Round(Math.Log2(1 / Scale)) + level);

    public string Hash() => AlphaRows == null
        ? PaletteHash.Sha256(
            $"{Width},{Height},{Scale.ToString("R", CultureInfo.InvariantCulture)},{Tris.Length},{Rows.Length}|",
            Tris, Uv, _affine, _triChart, Rows)
        : PaletteHash.Sha256(
            $"{Width},{Height},{Scale.ToString("R", CultureInfo.InvariantCulture)},{Tris.Length},{Rows.Length},alpha|",
            Tris, Uv, _affine, _triChart, Rows, AlphaRows);

    private PaletteRaster.UvTri Tri(int t, float[] rows)
    {
        int a = Tris[t * 3], b = Tris[t * 3 + 1], c = Tris[t * 3 + 2];
        return new PaletteRaster.UvTri(Uv[a * 2], Uv[a * 2 + 1], rows[a], Uv[b * 2], Uv[b * 2 + 1], rows[b],
            Uv[c * 2], Uv[c * 2 + 1], rows[c]);
    }
}

internal static class PaletteHash
{
    internal static string Sha256(string head, params Array[] arrays)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(head));
        foreach (var array in arrays)
            hash.AppendData(MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(array),
                Buffer.ByteLength(array)));
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
