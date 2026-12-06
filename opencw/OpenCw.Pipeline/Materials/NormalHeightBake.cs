using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.Materials.OpenPbr;

public sealed record NormalHeightResult(float[] Heights, int Width, int Height, double Scale, double ReferenceOffset,
    double SlopeResidual)
{
    public double ReliefTexels => Scale * Math.Max(Width, Height);

    public float HeightReference => Scale > 0 ? (float)Math.Clamp(0.5 - ReferenceOffset / Scale, 0.0, 1.0) : 0.5f;

    public NormalHeightResult Clipped(double tail)
    {
        var sorted = (float[])Heights.Clone();
        Array.Sort(sorted);
        int last = sorted.Length - 1;
        double low = sorted[(int)Math.Floor(tail * last)], high = sorted[(int)Math.Ceiling((1 - tail) * last)];
        return this with { Scale = high - low, ReferenceOffset = (high + low) / 2 };
    }

    public float[] Encoded()
    {
        var e = new float[Heights.Length];
        if (!(Scale > 0)) return e;
        double low = ReferenceOffset - Scale / 2;
        for (int i = 0; i < e.Length; i++) e[i] = (float)Math.Clamp((Heights[i] - low) / Scale, 0.0, 1.0);
        return e;
    }
}

public static class NormalHeightBake
{
    public static NormalHeightResult Bake(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel,
        bool greenDown = true, int maxSide = 1024, double lowCutFraction = 1.0 / 64)
    {
        if (!int.IsPow2(width) || !int.IsPow2(height))
            throw new ArgumentException($"normal map is {width}x{height}; both sides must be powers of two");
        if (bytesPerPixel < 2) throw new ArgumentOutOfRangeException(nameof(bytesPerPixel), "need X and Y channels");
        if (pixels.Length < (long)width * height * bytesPerPixel)
            throw new ArgumentException($"expected {(long)width * height * bytesPerPixel} bytes, got {pixels.Length}", nameof(pixels));
        if (!int.IsPow2(maxSide)) throw new ArgumentOutOfRangeException(nameof(maxSide), "must be a power of two");

        int factor = Math.Max(1, Math.Max(width, height) / maxSide);
        factor = Math.Min(factor, Math.Min(width, height));
        int w = width / factor, h = height / factor;
        var p = new double[w * h];
        var q = new double[w * h];
        double ySign = greenDown ? -1.0 : 1.0;
        for (int r = 0; r < height; r++)
        {
            int row = r / factor * w;
            for (int c = 0; c < width; c++)
            {
                int o = (r * width + c) * bytesPerPixel;
                double nx = 2.0 * (pixels[o] / 255.0) - 1.0, ny = 2.0 * (pixels[o + 1] / 255.0) - 1.0;
                double nz = Math.Sqrt(Math.Max(0.0, 1.0 - nx * nx - ny * ny));
                if (nz <= NormalToHeight.MinNz) continue;
                int i = row + c / factor;
                p[i] -= nx / nz;
                q[i] += ySign * ny / nz;
            }
        }
        double inv = 1.0 / ((double)factor * factor);
        for (int i = 0; i < p.Length; i++) { p[i] *= inv; q[i] *= inv; }

        var heights = Integrate(p, q, w, h, lowCutFraction * Math.Max(w, h), out double residual);
        double min = double.MaxValue, max = double.MinValue;
        foreach (double v in heights) { min = Math.Min(min, v); max = Math.Max(max, v); }
        if (!(max > min)) { min = max = 0; }
        return new NormalHeightResult(Array.ConvertAll(heights, v => (float)v), w, h, max - min, (max + min) / 2, residual);
    }

    public static double[] Integrate(double[] p, double[] q, int w, int h, double sigmaCells, out double residual)
    {
        if (!int.IsPow2(w) || !int.IsPow2(h)) throw new ArgumentException("sides must be powers of two");
        int count = w * h;
        if (p.Length != count || q.Length != count) throw new ArgumentException($"expected {count} slopes");
        double d = 1.0 / Math.Max(w, h);

        var gxRe = new double[count];
        var gxIm = new double[count];
        var gyRe = new double[count];
        var gyIm = new double[count];
        for (int r = 0; r < h; r++)
        {
            int row = r * w, below = (r + 1) % h * w;
            for (int c = 0; c < w; c++)
            {
                gxRe[row + c] = 0.5 * (p[row + c] + p[row + (c + 1) % w]);
                gyRe[row + c] = 0.5 * (q[row + c] + q[below + c]);
            }
        }
        NormalToHeight.Fft2(gxRe, gxIm, w, h, inverse: false);
        NormalToHeight.Fft2(gyRe, gyIm, w, h, inverse: false);

        var (fxRe, fxIm) = Difference(w, d);
        var (fyRe, fyIm) = Difference(h, d);
        var hRe = new double[count];
        var hIm = new double[count];
        double total = 0, missed = 0;
        double s2 = 2 * Math.PI * Math.PI * sigmaCells * sigmaCells;
        for (int ky = 0; ky < h; ky++)
        {
            double fy = (ky <= h / 2 ? ky : ky - h) / (double)h;
            for (int kx = 0; kx < w; kx++)
            {
                int i = ky * w + kx;
                double ax = fxRe[kx], bx = fxIm[kx], ay = fyRe[ky], by = fyIm[ky];
                double den = ax * ax + bx * bx + ay * ay + by * by;
                double re = 0, im = 0;
                if (den > 0)
                {
                    re = (ax * gxRe[i] + bx * gxIm[i] + ay * gyRe[i] + by * gyIm[i]) / den;
                    im = (ax * gxIm[i] - bx * gxRe[i] + ay * gyIm[i] - by * gyRe[i]) / den;
                }
                if (i != 0)
                {
                    double ex = gxRe[i] - (ax * re - bx * im), exi = gxIm[i] - (ax * im + bx * re);
                    double ey = gyRe[i] - (ay * re - by * im), eyi = gyIm[i] - (ay * im + by * re);
                    missed += ex * ex + exi * exi + ey * ey + eyi * eyi;
                    total += gxRe[i] * gxRe[i] + gxIm[i] * gxIm[i] + gyRe[i] * gyRe[i] + gyIm[i] * gyIm[i];
                }
                if (sigmaCells > 0)
                {
                    double fx = (kx <= w / 2 ? kx : kx - w) / (double)w;
                    double keep = 1.0 - Math.Exp(-s2 * (fx * fx + fy * fy));
                    re *= keep;
                    im *= keep;
                }
                hRe[i] = re;
                hIm[i] = im;
            }
        }
        residual = total > 0 ? Math.Sqrt(missed / total) : 0.0;
        NormalToHeight.Fft2(hRe, hIm, w, h, inverse: true);

        double mean = 0;
        for (int i = 0; i < count; i++) mean += hRe[i];
        mean /= count;
        for (int i = 0; i < count; i++) hRe[i] -= mean;
        return hRe;
    }

    private static (double[] Re, double[] Im) Difference(int n, double d)
    {
        var re = new double[n];
        var im = new double[n];
        for (int k = 0; k < n; k++)
        {
            double theta = 2 * Math.PI * k / n;
            re[k] = (Math.Cos(theta) - 1) / d;
            im[k] = Math.Sin(theta) / d;
        }
        return (re, im);
    }
}
