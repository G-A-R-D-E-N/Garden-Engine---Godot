using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.Materials;

public static class SpecularTintCompositor
{
    private const int MaxWrapImages = 4096;
    private const double WholeTileMargin = 1.0;
    private const long MaxWholeTileBands = 1 << 20;
    private const double MaxTexelCoordinate = 1L << 50;

    public sealed record Part
    {
        public required float[] Uvs { get; init; }
        public required int[] Tris { get; init; }
        public float[] UvScale { get; init; } = { 1f, 1f };
        public float[] UvOffset { get; init; } = { 0f, 0f };
        public bool Clamp { get; init; }
        public required double[] Tint { get; init; }
        public int DiffuseGroup { get; init; } = -1;
        public double[]? DiffuseWeight { get; init; }
    }

    public readonly record struct UvGuard(int NonFiniteTriangles, int WholeTileParts, int SpreadTriangles)
    {
        public bool Any => NonFiniteTriangles > 0 || WholeTileParts > 0 || SpreadTriangles > 0;
    }

    private struct GuardCounts
    {
        public int NonFinite, WholeTile, Spread;
    }

    public static double OwnPeak(double[] tint) => Math.Max(1.0, tint.Max());

    public static double GroupPeak(IEnumerable<double[]> tints)
    {
        double peak = 1.0;
        foreach (var tint in tints) peak = Math.Max(peak, OwnPeak(tint));
        return peak;
    }

    public static byte[] EncodeSpecular(double[] rgb, double peak)
    {
        var bytes = new byte[rgb.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            double l = Math.Clamp(rgb[i] / peak, 0.0, 1.0);
            double s = Srgb.FromLinear(l);
            bytes[i] = (byte)Math.Clamp(Math.Round(s * 255.0, MidpointRounding.ToEven), 0, 255);
        }
        return bytes;
    }

    public static double[] Compose(float[] sourceR, int w, int h, IReadOnlyList<Part> parts,
        int diffuseGroups, out double[][] diffuseLayers, out UvGuard guard)
    {
        var qSum = new double[w * h * 3];
        var owned = new double[w * h];
        var alpha = new double[w * h];
        var clip = new Clipper();
        var counts = new GuardCounts();
        var dSum = new double[diffuseGroups][];
        var dTot = new double[diffuseGroups][];
        for (int g = 0; g < diffuseGroups; g++) { dSum[g] = new double[w * h * 3]; dTot[g] = new double[w * h]; }

        foreach (var part in parts)
        {
            var touched = Coverage(part, w, h, alpha, clip, ref counts);
            if (touched.IsEmpty) continue;
            for (int y = touched.Y0; y < touched.Y1; y++)
            for (int x = touched.X0; x < touched.X1; x++)
            {
                int i = y * w + x;
                double a = Math.Min(alpha[i], 1.0);
                alpha[i] = 0;
                if (a <= 0) continue;
                qSum[i * 3] += a * part.Tint[0];
                qSum[i * 3 + 1] += a * part.Tint[1];
                qSum[i * 3 + 2] += a * part.Tint[2];
                owned[i] += a;
                if (part.DiffuseWeight is { } dw && part.DiffuseGroup >= 0 && part.DiffuseGroup < diffuseGroups)
                {
                    var ds = dSum[part.DiffuseGroup];
                    ds[i * 3] += a * dw[0];
                    ds[i * 3 + 1] += a * dw[1];
                    ds[i * 3 + 2] += a * dw[2];
                    dTot[part.DiffuseGroup][i] += a;
                }
            }
        }

        diffuseLayers = new double[diffuseGroups][];
        for (int g = 0; g < diffuseGroups; g++)
        {
            var layer = dSum[g];
            var tot = dTot[g];
            for (int i = 0; i < w * h; i++)
            {
                double k = sourceR[i] * (tot[i] > 1.0 ? 1.0 / tot[i] : 1.0);
                layer[i * 3] *= k; layer[i * 3 + 1] *= k; layer[i * 3 + 2] *= k;
            }
            diffuseLayers[g] = layer;
        }

        var rgb = new double[w * h * 3];
        for (int i = 0; i < w * h; i++)
        {
            double s = sourceR[i];
            if (owned[i] > 1e-12)
            {
                rgb[i * 3] = s * qSum[i * 3] / owned[i];
                rgb[i * 3 + 1] = s * qSum[i * 3 + 1] / owned[i];
                rgb[i * 3 + 2] = s * qSum[i * 3 + 2] / owned[i];
            }
            else
            {
                rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = s;
            }
        }
        guard = new UvGuard(counts.NonFinite, counts.WholeTile, counts.Spread);
        return rgb;
    }

    private readonly record struct Rect(int X0, int Y0, int X1, int Y1)
    {
        public bool IsEmpty => X1 <= X0 || Y1 <= Y0;
        public Rect Union(Rect o) => IsEmpty ? o : o.IsEmpty ? this
            : new Rect(Math.Min(X0, o.X0), Math.Min(Y0, o.Y0), Math.Max(X1, o.X1), Math.Max(Y1, o.Y1));
    }

    private enum TriangleUv { Ok, BadIndex, NonFinite }

    private static TriangleUv TexelTriangle(Part part, int t, int w, int h, double[] tri)
    {
        int vertCount = part.Uvs.Length / 2;
        var state = TriangleUv.Ok;
        for (int k = 0; k < 3; k++)
        {
            int v = part.Tris[t + k];
            if (v < 0 || v >= vertCount) return TriangleUv.BadIndex;
            double u = part.Uvs[v * 2] * part.UvScale[0] + part.UvOffset[0];
            double vv = part.Uvs[v * 2 + 1] * part.UvScale[1] + part.UvOffset[1];
            tri[k * 2] = u * w;
            tri[k * 2 + 1] = vv * h;
            if (!double.IsFinite(tri[k * 2]) || !double.IsFinite(tri[k * 2 + 1])) state = TriangleUv.NonFinite;
        }
        return state;
    }

    private static Rect Coverage(Part part, int w, int h, double[] alpha, Clipper clip, ref GuardCounts counts)
    {
        var touched = new Rect(0, 0, 0, 0);
        var tri = new double[6];

        if (ScanTriangles(part, w, h, tri, ref counts))
        {
            Array.Fill(alpha, 1.0);
            counts.WholeTile++;
            return new Rect(0, 0, w, h);
        }

        double spread = 0;
        var near = new double[Clipper.MaxPoints * 2];
        for (int t = 0; t + 2 < part.Tris.Length; t += 3)
        {
            if (TexelTriangle(part, t, w, h, tri) != TriangleUv.Ok) continue;

            double minX = Math.Min(tri[0], Math.Min(tri[2], tri[4])), maxX = Math.Max(tri[0], Math.Max(tri[2], tri[4]));
            double minY = Math.Min(tri[1], Math.Min(tri[3], tri[5])), maxY = Math.Max(tri[1], Math.Max(tri[3], tri[5]));

            if (!part.Clamp)
            {
                double fx0 = Math.Floor(minX / w), fx1 = Math.Floor(maxX / w);
                double fy0 = Math.Floor(minY / h), fy1 = Math.Floor(maxY / h);
                if (!EnumerableImages(fx0, fx1, fy0, fy1, w, h))
                {
                    spread += Math.Abs(Clipper.Area(tri, 3)) / ((double)w * h);
                    counts.Spread++;
                    continue;
                }
                int kx0 = (int)fx0, kx1 = (int)fx1;
                int ky0 = (int)fy0, ky1 = (int)fy1;
                for (int kx = kx0; kx <= kx1; kx++)
                for (int ky = ky0; ky <= ky1; ky++)
                {
                    var img = new double[6];
                    for (int k = 0; k < 3; k++) { img[k * 2] = tri[k * 2] - kx * w; img[k * 2 + 1] = tri[k * 2 + 1] - ky * h; }
                    var window = NearTexels(img, w, h, clip, near);
                    if (!window.IsEmpty) touched = touched.Union(Rasterise(img, 3, w, h, alpha, clip, window));
                }
                continue;
            }

            if (minX >= 0 && minY >= 0 && maxX <= w && maxY <= h)
            {
                touched = touched.Union(Rasterise(tri, 3, w, h, alpha, clip));
                continue;
            }

            var inside = new double[Clipper.MaxPoints * 2];
            int n = clip.ClipToRect(tri, 3, 0, 0, w, h, inside);
            if (n >= 3 && Math.Abs(Clipper.Area(inside, n)) > 1e-18)
                touched = touched.Union(Rasterise(inside, n, w, h, alpha, clip));

            const double big = 1e9;
            touched = touched.Union(Strip(tri, clip, -big, 0, 0, h, axis: 0, far: false, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, w, 0, big, h, axis: 0, far: true, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, 0, -big, w, 0, axis: 1, far: false, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, 0, h, w, big, axis: 1, far: true, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, -big, -big, 0, 0, axis: 0, far: false, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, w, -big, big, 0, axis: 0, far: true, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, -big, h, 0, big, axis: 0, far: false, w, h, alpha));
            touched = touched.Union(Strip(tri, clip, w, h, big, big, axis: 0, far: true, w, h, alpha));
        }

        if (spread > 0)
        {
            for (int i = 0; i < alpha.Length; i++) alpha[i] += spread;
            touched = new Rect(0, 0, w, h);
        }
        return touched;
    }

    private static bool EnumerableImages(double fx0, double fx1, double fy0, double fy1, int w, int h)
        => (fx1 - fx0 + 1) * (fy1 - fy0 + 1) <= MaxWrapImages
           && Math.Max(-fx0, fx1) * w <= int.MaxValue && Math.Max(-fy0, fy1) * h <= int.MaxValue;

    private static bool ScanTriangles(Part part, int w, int h, double[] tri, ref GuardCounts counts)
    {
        bool whole = false;
        for (int t = 0; t + 2 < part.Tris.Length; t += 3)
        {
            var state = TexelTriangle(part, t, w, h, tri);
            if (state == TriangleUv.NonFinite) counts.NonFinite++;
            if (state == TriangleUv.Ok && !whole && !part.Clamp) whole = HasWholeTile(tri, w, h);
        }
        return whole;
    }

    private static bool HasWholeTile(double[] tri, int w, int h)
    {
        double minX = Math.Min(tri[0], Math.Min(tri[2], tri[4])), maxX = Math.Max(tri[0], Math.Max(tri[2], tri[4]));
        double minY = Math.Min(tri[1], Math.Min(tri[3], tri[5])), maxY = Math.Max(tri[1], Math.Max(tri[3], tri[5]));
        if (Math.Max(Math.Max(-minX, maxX), Math.Max(-minY, maxY)) > MaxTexelCoordinate) return false;
        double tilesX = Math.Floor(maxX / w) - Math.Floor(minX / w) + 1;
        double tilesY = Math.Floor(maxY / h) - Math.Floor(minY / h) + 1;
        if (tilesX < 3 || tilesY < 3) return false;
        if (tilesY <= tilesX) return ContainsWholeTile(tri, w, h);
        var swapped = new double[6];
        for (int k = 0; k < 3; k++) { swapped[k * 2] = tri[k * 2 + 1]; swapped[k * 2 + 1] = tri[k * 2]; }
        return ContainsWholeTile(swapped, h, w);
    }

    private static bool ContainsWholeTile(double[] t, int w, int h)
    {
        const double m = WholeTileMargin;
        double minY = Math.Min(t[1], Math.Min(t[3], t[5])), maxY = Math.Max(t[1], Math.Max(t[3], t[5]));
        double midY = t[1] + t[3] + t[5] - minY - maxY;
        long first = (long)Math.Ceiling((minY + m) / h), last = (long)Math.Floor((maxY - m) / h) - 1;
        if (last < first) return false;
        long start = Math.Clamp((long)Math.Floor(midY / h), first, last);
        for (long i = 0; i < MaxWholeTileBands; i++)
        {
            long off = (i + 1) / 2;
            if (start - off < first && start + off > last) break;
            long ky = (i & 1) == 1 ? start - off : start + off;
            if (ky < first || ky > last) continue;
            double y0 = (double)ky * h - m, y1 = (double)(ky + 1) * h + m;
            if (!Span(t, y0, out double l0, out double r0) || !Span(t, y1, out double l1, out double r1)) continue;
            double lo = Math.Max(l0, l1) + m, hi = Math.Min(r0, r1) - m;
            double kx = Math.Ceiling(lo / w);
            if ((kx + 1) * w <= hi) return true;
        }
        return false;
    }

    private static bool Span(double[] t, double y, out double lo, out double hi)
    {
        lo = double.MaxValue;
        hi = double.MinValue;
        for (int a = 0; a < 3; a++)
        {
            int b = (a + 1) % 3;
            double xa = t[a * 2], ya = t[a * 2 + 1], xb = t[b * 2], yb = t[b * 2 + 1];
            if (y < Math.Min(ya, yb) || y > Math.Max(ya, yb)) continue;
            double x0 = xa, x1 = xb;
            if (ya != yb) x0 = x1 = xa + (y - ya) / (yb - ya) * (xb - xa);
            lo = Math.Min(lo, Math.Min(x0, x1));
            hi = Math.Max(hi, Math.Max(x0, x1));
        }
        return lo <= hi;
    }

    private static Rect Strip(double[] tri, Clipper clip, double x0, double y0, double x1, double y1,
        int axis, bool far, int w, int h, double[] alpha)
    {
        var piece = new double[Clipper.MaxPoints * 2];
        int n = clip.ClipToRect(tri, 3, x0, y0, x1, y1, piece);
        if (n < 3) return default;
        double area = Math.Abs(Clipper.Area(piece, n));
        if (area <= 1e-15) return default;

        int along = axis == 0 ? h : w;
        int fixedIdx = far ? (axis == 0 ? w - 1 : h - 1) : 0;
        double lo = double.MaxValue, hi = double.MinValue, centre = 0;
        for (int k = 0; k < n; k++)
        {
            double c = piece[k * 2 + (axis == 0 ? 1 : 0)];
            lo = Math.Min(lo, c); hi = Math.Max(hi, c); centre += c;
        }
        centre /= n;
        double spanLo = Math.Max(lo, 0), spanHi = Math.Min(hi, along), span = spanHi - spanLo;

        void Add(int alongIdx, double a)
        {
            int x = axis == 0 ? fixedIdx : alongIdx, y = axis == 0 ? alongIdx : fixedIdx;
            alpha[y * w + x] += a;
        }

        if (span <= 1e-12)
        {
            int corner = centre < 0 ? 0 : along - 1;
            Add(corner, area);
            return axis == 0 ? new Rect(fixedIdx, corner, fixedIdx + 1, corner + 1)
                             : new Rect(corner, fixedIdx, corner + 1, fixedIdx + 1);
        }

        int k0 = Math.Max((int)Math.Floor(spanLo), 0), k1 = Math.Min((int)Math.Ceiling(spanHi), along);
        for (int k = k0; k < k1; k++)
        {
            double ov = Math.Min(k + 1, spanHi) - Math.Max(k, spanLo);
            if (ov > 1e-12) Add(k, area * (ov / span));
        }
        return axis == 0 ? new Rect(fixedIdx, k0, fixedIdx + 1, k1) : new Rect(k0, fixedIdx, k1, fixedIdx + 1);
    }

    private static Rect NearTexels(double[] img, int w, int h, Clipper clip, double[] piece)
    {
        int n = clip.ClipToRect(img, 3, -1, -1, w + 1, h + 1, piece);
        if (n < 3) return default;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int k = 0; k < n; k++)
        {
            minX = Math.Min(minX, piece[k * 2]); maxX = Math.Max(maxX, piece[k * 2]);
            minY = Math.Min(minY, piece[k * 2 + 1]); maxY = Math.Max(maxY, piece[k * 2 + 1]);
        }
        return new Rect(Math.Max((int)Math.Floor(minX) - 1, 0), Math.Max((int)Math.Floor(minY) - 1, 0),
            Math.Min((int)Math.Ceiling(maxX) + 1, w), Math.Min((int)Math.Ceiling(maxY) + 1, h));
    }

    private static Rect Rasterise(double[] poly, int n, int w, int h, double[] alpha, Clipper clip)
        => Rasterise(poly, n, w, h, alpha, clip, new Rect(0, 0, w, h));

    private static Rect Rasterise(double[] poly, int n, int w, int h, double[] alpha, Clipper clip, Rect window)
    {
        if (Math.Abs(Clipper.Area(poly, n)) < 1e-18) return default;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int k = 0; k < n; k++)
        {
            minX = Math.Min(minX, poly[k * 2]); maxX = Math.Max(maxX, poly[k * 2]);
            minY = Math.Min(minY, poly[k * 2 + 1]); maxY = Math.Max(maxY, poly[k * 2 + 1]);
        }
        int x0 = Math.Max((int)Math.Floor(minX), window.X0), x1 = Math.Min((int)Math.Ceiling(maxX), window.X1);
        int y0 = Math.Max((int)Math.Floor(minY), window.Y0), y1 = Math.Min((int)Math.Ceiling(maxY), window.Y1);
        if (x1 <= x0 || y1 <= y0) return default;

        var piece = new double[Clipper.MaxPoints * 2];
        for (int py = y0; py < y1; py++)
        for (int px = x0; px < x1; px++)
        {
            if (Clipper.ContainsSquare(poly, n, px, py)) { alpha[py * w + px] += 1.0; continue; }
            int m = clip.ClipToRect(poly, n, px, py, px + 1, py + 1, piece);
            if (m >= 3) alpha[py * w + px] += Math.Abs(Clipper.Area(piece, m));
        }
        return new Rect(x0, y0, x1, y1);
    }

    private sealed class Clipper
    {
        public const int MaxPoints = 16;
        private readonly double[] _a = new double[MaxPoints * 2];
        private readonly double[] _b = new double[MaxPoints * 2];

        public int ClipToRect(double[] poly, int n, double x0, double y0, double x1, double y1, double[] output)
        {
            Array.Copy(poly, _a, n * 2);
            n = Edge(_a, n, _b, 0, x0, lower: true);
            n = Edge(_b, n, _a, 0, x1, lower: false);
            n = Edge(_a, n, _b, 1, y0, lower: true);
            n = Edge(_b, n, _a, 1, y1, lower: false);
            Array.Copy(_a, output, n * 2);
            return n;
        }

        private static int Edge(double[] src, int n, double[] dst, int axis, double bound, bool lower)
        {
            if (n == 0) return 0;
            int m = 0;
            int prev = n - 1;
            bool prevIn = Inside(src, prev, axis, bound, lower);
            for (int cur = 0; cur < n; cur++)
            {
                bool curIn = Inside(src, cur, axis, bound, lower);
                if (curIn != prevIn && m < MaxPoints) m = Intersect(src, prev, cur, axis, bound, dst, m);
                if (curIn && m < MaxPoints) { dst[m * 2] = src[cur * 2]; dst[m * 2 + 1] = src[cur * 2 + 1]; m++; }
                prev = cur; prevIn = curIn;
            }
            return m;
        }

        private static bool Inside(double[] p, int i, int axis, double bound, bool lower) =>
            lower ? p[i * 2 + axis] >= bound : p[i * 2 + axis] <= bound;

        private static int Intersect(double[] p, int a, int b, int axis, double bound, double[] dst, int m)
        {
            int other = 1 - axis;
            double da = p[b * 2 + axis] - p[a * 2 + axis];
            double t = da != 0 ? (bound - p[a * 2 + axis]) / da : 0.0;
            dst[m * 2 + axis] = bound;
            dst[m * 2 + other] = p[a * 2 + other] + t * (p[b * 2 + other] - p[a * 2 + other]);
            return m + 1;
        }

        public static double Area(double[] p, int n)
        {
            double s = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                s += p[i * 2] * p[j * 2 + 1] - p[j * 2] * p[i * 2 + 1];
            }
            return 0.5 * s;
        }

        public static bool ContainsSquare(double[] p, int n, int px, int py)
        {
            double orient = Math.Sign(Area(p, n));
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                double ex = p[j * 2] - p[i * 2], ey = p[j * 2 + 1] - p[i * 2 + 1];
                for (int c = 0; c < 4; c++)
                {
                    double cx = px + (c & 1) - p[i * 2], cy = py + (c >> 1) - p[i * 2 + 1];
                    if ((ex * cy - ey * cx) * orient < 0) return false;
                }
            }
            return true;
        }
    }
}
