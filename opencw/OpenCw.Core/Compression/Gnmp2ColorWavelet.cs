using System;

namespace OpenCommonwealth.Services.Compression;

public readonly record struct Gnmp2RgbAffine(
    float GainR,
    float GainG,
    float GainB,
    float BiasR,
    float BiasG,
    float BiasB);

public static class Gnmp2ColorWavelet
{
    public static Gnmp2RgbAffine FitRgbAffine(ReadOnlySpan<float> baseRgbChw, ReadOnlySpan<float> targetRgbChw, int pixels)
    {
        if (pixels <= 0 || baseRgbChw.Length < 3 * pixels || targetRgbChw.Length < 3 * pixels)
            throw new ArgumentOutOfRangeException(nameof(pixels), "RGB plane buffers must contain at least 3 * pixels floats.");

        float[] gain = new float[3];
        float[] bias = new float[3];
        for (int c = 0; c < 3; c++)
        {
            int off = c * pixels;
            double mx = 0.0;
            double my = 0.0;
            for (int p = 0; p < pixels; p++)
            {
                mx += baseRgbChw[off + p];
                my += targetRgbChw[off + p];
            }
            mx /= pixels;
            my /= pixels;

            double varX = 0.0;
            double cov = 0.0;
            for (int p = 0; p < pixels; p++)
            {
                double dx = baseRgbChw[off + p] - mx;
                double dy = targetRgbChw[off + p] - my;
                varX += dx * dx;
                cov += dx * dy;
            }
            double g = varX > 1e-6 * pixels ? Math.Clamp(cov / varX, 0.75, 1.35) : 1.0;
            double b = Math.Clamp(my - g * mx, -0.25, 0.25);
            gain[c] = (float)g;
            bias[c] = (float)b;
        }
        return new Gnmp2RgbAffine(gain[0], gain[1], gain[2], bias[0], bias[1], bias[2]);
    }

    public static void RgbToYCoCg(float r, float g, float b, out float y, out float co, out float cg)
    {
        co = 0.5f * (r - b);
        float t = b + co;
        cg = 0.5f * (g - t);
        y = t + cg;
    }

    public static void YCoCgToRgb(float y, float co, float cg, out float r, out float g, out float b)
    {
        float t = y - cg;
        g = y + cg;
        b = t - co;
        r = t + co;
    }

    public static void Haar2DForward(
        ReadOnlySpan<float> src,
        int width,
        int height,
        Span<float> ll,
        Span<float> lh,
        Span<float> hl,
        Span<float> hh)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Haar 2D dimensions must be positive even integers.");
        int w2 = width >> 1;
        int h2 = height >> 1;
        for (int y = 0; y < h2; y++)
        {
            int r0 = (y * 2) * width;
            int r1 = r0 + width;
            int dstRow = y * w2;
            for (int x = 0; x < w2; x++)
            {
                int c0 = x * 2;
                float x00 = src[r0 + c0];
                float x01 = src[r0 + c0 + 1];
                float x10 = src[r1 + c0];
                float x11 = src[r1 + c0 + 1];
                ll[dstRow + x] = 0.5f * (x00 + x01 + x10 + x11);
                lh[dstRow + x] = 0.5f * (x00 - x01 + x10 - x11);
                hl[dstRow + x] = 0.5f * (x00 + x01 - x10 - x11);
                hh[dstRow + x] = 0.5f * (x00 - x01 - x10 + x11);
            }
        }
    }

    public static void Haar2DInverse(
        ReadOnlySpan<float> ll,
        ReadOnlySpan<float> lh,
        ReadOnlySpan<float> hl,
        ReadOnlySpan<float> hh,
        int width,
        int height,
        Span<float> dst)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Haar 2D dimensions must be positive even integers.");
        int w2 = width >> 1;
        int h2 = height >> 1;
        for (int y = 0; y < h2; y++)
        {
            int r0 = (y * 2) * width;
            int r1 = r0 + width;
            int srcRow = y * w2;
            for (int x = 0; x < w2; x++)
            {
                float a = ll[srcRow + x];
                float b = lh[srcRow + x];
                float c = hl[srcRow + x];
                float d = hh[srcRow + x];
                int c0 = x * 2;
                dst[r0 + c0] = 0.5f * (a + b + c + d);
                dst[r0 + c0 + 1] = 0.5f * (a - b + c - d);
                dst[r1 + c0] = 0.5f * (a + b - c - d);
                dst[r1 + c0 + 1] = 0.5f * (a - b - c + d);
            }
        }
    }
}
