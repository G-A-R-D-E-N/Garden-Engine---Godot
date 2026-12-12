using System;

namespace OpenCommonwealth.Services.Compression;

public readonly record struct CompressionGateThresholds(
    double MinAlbedoPsnrDb = 44.0,
    double MinAlbedoSsim = 0.990,
    double MaxNormalMeanErrorDeg = 0.30,
    double MaxVolumetricRmsPercent = 1.0);

public readonly record struct CompressionRdSample(
    long RawBytes,
    long CompressedBytes,
    double PsnrDb,
    double Ssim,
    double NormalMeanAngleDeg,
    double VolumetricRmsPercent,
    double EncodeMegapixelsPerSec,
    double DecodeGigabytesPerSec)
{
    public double Ratio => CompressedBytes > 0 ? (double)RawBytes / CompressedBytes : 0.0;
    public double SavingsPercent => RawBytes > 0 ? (1.0 - (double)CompressedBytes / RawBytes) * 100.0 : 0.0;
}

public readonly record struct CompressionGateResult(bool Passed, string Reason);

public static class CompressionMetrics
{
    public static readonly CompressionGateThresholds StrictThresholds = new(44.0, 0.990, 0.30, 1.0);

    public static double ComputePsnr(ReadOnlySpan<byte> reference, ReadOnlySpan<byte> candidate, int channels = 3)
    {
        if (reference.Length != candidate.Length || reference.Length < 4 || (reference.Length & 3) != 0)
            throw new ArgumentException("RGBA8 buffers must have equal lengths divisible by 4.");
        int strideChannels = Math.Clamp(channels, 1, 4);
        int pixels = reference.Length >> 2;
        double sumSq = 0.0;
        for (int i = 0; i < pixels; i++)
        {
            int p = i << 2;
            for (int c = 0; c < strideChannels; c++)
            {
                double d = reference[p + c] - candidate[p + c];
                sumSq += d * d;
            }
        }
        double mse = sumSq / ((double)pixels * strideChannels);
        if (mse <= 1e-12) return 99.99;
        return 10.0 * Math.Log10((255.0 * 255.0) / mse);
    }

    public static double ComputeSsim(ReadOnlySpan<byte> reference, ReadOnlySpan<byte> candidate, int width, int height)
    {
        if (width < 1 || height < 1 || reference.Length != width * height * 4 || candidate.Length != reference.Length)
            throw new ArgumentException("Invalid RGBA8 dimensions for SSIM.");
        int win = Math.Min(8, Math.Min(width, height));
        const double c1 = (0.01 * 255.0) * (0.01 * 255.0);
        const double c2 = (0.03 * 255.0) * (0.03 * 255.0);
        double ssimSum = 0.0;
        int windows = 0;
        for (int wy = 0; wy <= height - win; wy += win)
        {
            for (int wx = 0; wx <= width - win; wx += win)
            {
                double sumX = 0.0, sumY = 0.0, sumX2 = 0.0, sumY2 = 0.0, sumXy = 0.0;
                int n = win * win;
                for (int dy = 0; dy < win; dy++)
                {
                    int row = (wy + dy) * width + wx;
                    for (int dx = 0; dx < win; dx++)
                    {
                        int p = (row + dx) << 2;
                        double x = 0.2126 * reference[p] + 0.7152 * reference[p + 1] + 0.0722 * reference[p + 2];
                        double y = 0.2126 * candidate[p] + 0.7152 * candidate[p + 1] + 0.0722 * candidate[p + 2];
                        sumX += x;
                        sumY += y;
                        sumX2 += x * x;
                        sumY2 += y * y;
                        sumXy += x * y;
                    }
                }
                double muX = sumX / n;
                double muY = sumY / n;
                double varX = Math.Max(0.0, sumX2 / n - muX * muX);
                double varY = Math.Max(0.0, sumY2 / n - muY * muY);
                double covXy = sumXy / n - muX * muY;
                double num = (2.0 * muX * muY + c1) * (2.0 * covXy + c2);
                double den = (muX * muX + muY * muY + c1) * (varX + varY + c2);
                ssimSum += num / den;
                windows++;
            }
        }
        return windows > 0 ? ssimSum / windows : 1.0;
    }

    public static double ComputeNormalMeanAngleErrorDeg(ReadOnlySpan<byte> referenceRgba, ReadOnlySpan<byte> candidateRgba)
    {
        if (referenceRgba.Length != candidateRgba.Length || referenceRgba.Length < 4 || (referenceRgba.Length & 3) != 0)
            throw new ArgumentException("Normal RGBA8 buffers must have equal lengths divisible by 4.");
        int pixels = referenceRgba.Length >> 2;
        double sumDeg = 0.0;
        const double radToDeg = 180.0 / Math.PI;
        for (int i = 0; i < pixels; i++)
        {
            int p = i << 2;
            double rx = referenceRgba[p] * (2.0 / 255.0) - 1.0;
            double ry = referenceRgba[p + 1] * (2.0 / 255.0) - 1.0;
            double rz = Math.Sqrt(Math.Max(0.0, 1.0 - rx * rx - ry * ry));
            double rLen = Math.Sqrt(rx * rx + ry * ry + rz * rz);
            if (rLen > 1e-8) { rx /= rLen; ry /= rLen; rz /= rLen; }

            double cx = candidateRgba[p] * (2.0 / 255.0) - 1.0;
            double cy = candidateRgba[p + 1] * (2.0 / 255.0) - 1.0;
            double cz = Math.Sqrt(Math.Max(0.0, 1.0 - cx * cx - cy * cy));
            double cLen = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            if (cLen > 1e-8) { cx /= cLen; cy /= cLen; cz /= cLen; }

            double dot = Math.Clamp(rx * cx + ry * cy + rz * cz, -1.0, 1.0);
            sumDeg += Math.Acos(dot) * radToDeg;
        }
        return sumDeg / pixels;
    }

    public static double ComputeHdrPsnr(ReadOnlySpan<float> referenceRgb, ReadOnlySpan<float> candidateRgb, float peak = 1.0f)
    {
        if (referenceRgb.Length != candidateRgb.Length || referenceRgb.Length == 0)
            throw new ArgumentException("HDR float buffers must have equal non-zero lengths.");
        double sumSq = 0.0;
        for (int i = 0; i < referenceRgb.Length; i++)
        {
            double d = Math.Log(1.0 + Math.Max(0.0, referenceRgb[i])) - Math.Log(1.0 + Math.Max(0.0, candidateRgb[i]));
            sumSq += d * d;
        }
        double mse = sumSq / referenceRgb.Length;
        if (mse <= 1e-12) return 99.99;
        double logPeak = Math.Log(1.0 + Math.Max(1.0, peak));
        return 10.0 * Math.Log10((logPeak * logPeak) / mse);
    }

    public static double ComputeVolumetricRmsPercent(ReadOnlySpan<float> reference, ReadOnlySpan<float> candidate)
    {
        if (reference.Length != candidate.Length || reference.Length == 0)
            throw new ArgumentException("Volumetric buffers must have equal non-zero lengths.");
        double sumSqErr = 0.0;
        double maxVal = 0.0;
        for (int i = 0; i < reference.Length; i++)
        {
            double r = reference[i];
            double d = r - candidate[i];
            sumSqErr += d * d;
            if (Math.Abs(r) > maxVal) maxVal = Math.Abs(r);
        }
        if (maxVal <= 1e-12) return 0.0;
        return (Math.Sqrt(sumSqErr / reference.Length) / maxVal) * 100.0;
    }

    public static CompressionGateResult EvaluateAlbedo(CompressionRdSample sample, CompressionGateThresholds? thresholds = null)
    {
        var t = thresholds ?? StrictThresholds;
        if (sample.PsnrDb < t.MinAlbedoPsnrDb)
            return new(false, $"Albedo PSNR {sample.PsnrDb:F2} dB < {t.MinAlbedoPsnrDb:F2} dB");
        if (sample.Ssim < t.MinAlbedoSsim)
            return new(false, $"Albedo SSIM {sample.Ssim:F4} < {t.MinAlbedoSsim:F4}");
        return new(true, $"PASS ({sample.PsnrDb:F2} dB, SSIM {sample.Ssim:F4}, {sample.SavingsPercent:F1}% saved)");
    }

    public static CompressionGateResult EvaluateNormal(CompressionRdSample sample, CompressionGateThresholds? thresholds = null)
    {
        var t = thresholds ?? StrictThresholds;
        if (sample.NormalMeanAngleDeg > t.MaxNormalMeanErrorDeg)
            return new(false, $"Normal mean error {sample.NormalMeanAngleDeg:F3} deg > {t.MaxNormalMeanErrorDeg:F3} deg");
        return new(true, $"PASS ({sample.NormalMeanAngleDeg:F3} deg, {sample.SavingsPercent:F1}% saved)");
    }

    public static CompressionGateResult EvaluateVolumetric(CompressionRdSample sample, CompressionGateThresholds? thresholds = null)
    {
        var t = thresholds ?? StrictThresholds;
        if (sample.VolumetricRmsPercent > t.MaxVolumetricRmsPercent)
            return new(false, $"Volumetric RMS {sample.VolumetricRmsPercent:F3}% > {t.MaxVolumetricRmsPercent:F3}%");
        return new(true, $"PASS ({sample.VolumetricRmsPercent:F3}% RMS, {sample.SavingsPercent:F1}% saved)");
    }
}
