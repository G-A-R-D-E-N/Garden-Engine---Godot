using System;

namespace OpenCommonwealth.Services.Terrain;

public static class NormalToHeight
{
    public const double MinNz = 0.05;

    public static float[] Solve(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, int outSize)
    {
        if (!int.IsPow2(width) || !int.IsPow2(height))
            throw new ArgumentException($"normal map is {width}x{height}; both sides must be powers of two");
        if (bytesPerPixel < 2) throw new ArgumentOutOfRangeException(nameof(bytesPerPixel), "need X and Y channels");
        if (pixels.Length < (long)width * height * bytesPerPixel)
            throw new ArgumentException($"expected {(long)width * height * bytesPerPixel} bytes, got {pixels.Length}", nameof(pixels));
        if (!int.IsPow2(outSize) || outSize > Math.Min(width, height))
            throw new ArgumentOutOfRangeException(nameof(outSize), $"{outSize} must be a power of two no larger than {Math.Min(width, height)}");

        int n = outSize, bx = width / n, by = height / n;
        var p = new double[n * n];
        var q = new double[n * n];
        for (int r = 0; r < height; r++)
        {
            int rowStart = r / by * n;
            for (int c = 0; c < width; c++)
            {
                int o = (r * width + c) * bytesPerPixel;
                double nx = 2.0 * (pixels[o] / 255.0) - 1.0, ny = 2.0 * (pixels[o + 1] / 255.0) - 1.0;
                double nz = Math.Sqrt(Math.Max(0.0, 1.0 - nx * nx - ny * ny));
                if (nz <= MinNz) continue;
                int i = rowStart + c / bx;
                p[i] -= nx / nz;
                q[i] -= ny / nz;
            }
        }
        double inv = 1.0 / ((double)bx * by);
        for (int i = 0; i < p.Length; i++) { p[i] *= inv; q[i] *= inv; }

        return Array.ConvertAll(Integrate(p, q, n), v => (float)v);
    }

    public static double[] Integrate(double[] p, double[] q, int n)
    {
        if (!int.IsPow2(n)) throw new ArgumentOutOfRangeException(nameof(n), "must be a power of two");
        int count = n * n;
        if (p.Length != count || q.Length != count) throw new ArgumentException($"expected {count} slopes");
        double d = 1.0 / n;

        var gxRe = new double[count];
        var gxIm = new double[count];
        var gyRe = new double[count];
        var gyIm = new double[count];
        for (int r = 0; r < n; r++)
        {
            int row = r * n, below = (r + 1) % n * n;
            for (int c = 0; c < n; c++)
            {
                gxRe[row + c] = 0.5 * (p[row + c] + p[row + (c + 1) % n]);
                gyRe[row + c] = 0.5 * (q[row + c] + q[below + c]);
            }
        }
        Fft2(gxRe, gxIm, n, n, inverse: false);
        Fft2(gyRe, gyIm, n, n, inverse: false);

        var fRe = new double[n];
        var fIm = new double[n];
        for (int k = 0; k < n; k++)
        {
            double theta = 2 * Math.PI * k / n;
            fRe[k] = (Math.Cos(theta) - 1) / d;
            fIm[k] = Math.Sin(theta) / d;
        }

        var hRe = gxRe;
        var hIm = gxIm;
        for (int ky = 0; ky < n; ky++)
            for (int kx = 0; kx < n; kx++)
            {
                int i = ky * n + kx;
                double den = fRe[kx] * fRe[kx] + fIm[kx] * fIm[kx] + fRe[ky] * fRe[ky] + fIm[ky] * fIm[ky];
                if (den <= 0) { hRe[i] = hIm[i] = 0; continue; }
                double re = fRe[kx] * gxRe[i] + fIm[kx] * gxIm[i] + fRe[ky] * gyRe[i] + fIm[ky] * gyIm[i];
                double im = fRe[kx] * gxIm[i] - fIm[kx] * gxRe[i] + fRe[ky] * gyIm[i] - fIm[ky] * gyRe[i];
                hRe[i] = re / den;
                hIm[i] = im / den;
            }
        Fft2(hRe, hIm, n, n, inverse: true);

        double mean = 0;
        for (int i = 0; i < count; i++) mean += hRe[i];
        mean /= count;
        for (int i = 0; i < count; i++) hRe[i] -= mean;
        return hRe;
    }

    public static void Fft2(double[] re, double[] im, int width, int height, bool inverse)
    {
        if (!int.IsPow2(width) || !int.IsPow2(height)) throw new ArgumentException("FFT sides must be powers of two");
        if (re.Length != width * height || im.Length != width * height) throw new ArgumentException("grid size mismatch");

        var (cosW, sinW) = Twiddles(width);
        for (int r = 0; r < height; r++)
            Fft(re.AsSpan(r * width, width), im.AsSpan(r * width, width), cosW, sinW, inverse);

        var (cosH, sinH) = height == width ? (cosW, sinW) : Twiddles(height);
        var colRe = new double[height];
        var colIm = new double[height];
        for (int c = 0; c < width; c++)
        {
            for (int r = 0; r < height; r++) { colRe[r] = re[r * width + c]; colIm[r] = im[r * width + c]; }
            Fft(colRe, colIm, cosH, sinH, inverse);
            for (int r = 0; r < height; r++) { re[r * width + c] = colRe[r]; im[r * width + c] = colIm[r]; }
        }

        if (inverse)
        {
            double scale = 1.0 / ((double)width * height);
            for (int i = 0; i < re.Length; i++) { re[i] *= scale; im[i] *= scale; }
        }
    }

    private static (double[] Cos, double[] Sin) Twiddles(int n)
    {
        var cos = new double[Math.Max(1, n / 2)];
        var sin = new double[cos.Length];
        for (int k = 0; k < n / 2; k++)
        {
            double t = 2 * Math.PI * k / n;
            cos[k] = Math.Cos(t);
            sin[k] = Math.Sin(t);
        }
        return (cos, sin);
    }

    private static void Fft(Span<double> re, Span<double> im, double[] cos, double[] sin, bool inverse)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        double sign = inverse ? 1 : -1;
        for (int span = 2; span <= n; span <<= 1)
        {
            int half = span >> 1, step = n / span;
            for (int start = 0; start < n; start += span)
                for (int k = 0; k < half; k++)
                {
                    double wr = cos[k * step], wi = sign * sin[k * step];
                    int a = start + k, b = a + half;
                    double tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
        }
    }
}
