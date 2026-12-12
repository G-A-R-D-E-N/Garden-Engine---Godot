using System;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace OpenCommonwealth.Services.Compression;

public static class BcEncodingPrimitives
{
    public const int HistoryWindow = 16;

    public static int QuantizeEndpoint(int v, int shift)
    {
        if (shift <= 0) return Math.Clamp(v, 0, 255);
        int half = 1 << (shift - 1);
        return Math.Clamp(((v + half) >> shift) << shift, 0, 255);
    }

    public static bool IsOpaqueBlock(ReadOnlySpan<byte> block)
    {
        for (int i = 3; i < 64; i += 4) if (block[i] != 255) return false;
        return true;
    }

    public static float BlockSseRgba(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (Avx2.IsSupported)
        {
            int sum = 0;
            for (int off = 0; off < 64; off += 16)
            {
                var va = Avx2.ConvertToVector256Int16(Vector128.Create(a.Slice(off, 16)));
                var vb = Avx2.ConvertToVector256Int16(Vector128.Create(b.Slice(off, 16)));
                var diff = Avx2.Subtract(va, vb);
                var sq = Avx2.MultiplyAddAdjacent(diff, diff);
                sum += Vector256.Sum(sq);
            }
            return sum;
        }
        int sse = 0;
        for (int i = 0; i < 64; i++)
        {
            int d = a[i] - b[i];
            sse += d * d;
        }
        return sse;
    }

    public static float BlockSseChannel(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (Avx2.IsSupported)
        {
            var va = Avx2.ConvertToVector256Int16(Vector128.Create(a));
            var vb = Avx2.ConvertToVector256Int16(Vector128.Create(b));
            var diff = Avx2.Subtract(va, vb);
            return Vector256.Sum(Avx2.MultiplyAddAdjacent(diff, diff));
        }
        int sse = 0;
        for (int i = 0; i < 16; i++)
        {
            int d = a[i] - b[i];
            sse += d * d;
        }
        return sse;
    }

    public static void ExtractBlockRgba(byte[] src, int width, int height, int bx, int by, Span<byte> dst64)
    {
        int x0 = bx << 2, y0 = by << 2;
        if (x0 + 4 <= width && y0 + 4 <= height)
        {
            int stride = width << 2;
            int rowOff = (y0 * width + x0) << 2;
            var span = src.AsSpan();
            span.Slice(rowOff, 16).CopyTo(dst64);
            span.Slice(rowOff + stride, 16).CopyTo(dst64.Slice(16, 16));
            span.Slice(rowOff + stride * 2, 16).CopyTo(dst64.Slice(32, 16));
            span.Slice(rowOff + stride * 3, 16).CopyTo(dst64.Slice(48, 16));
            return;
        }
        for (int i = 0; i < 16; i++)
        {
            int px = Math.Min(x0 + (i & 3), width - 1);
            int py = Math.Min(y0 + (i >> 2), height - 1);
            int p = (py * width + px) << 2;
            int o = i << 2;
            dst64[o] = src[p]; dst64[o + 1] = src[p + 1]; dst64[o + 2] = src[p + 2]; dst64[o + 3] = src[p + 3];
        }
    }

    public static void ExtractBlockChannel(byte[] src, int width, int height, int bx, int by, int channel, Span<byte> dst16)
    {
        for (int i = 0; i < 16; i++)
        {
            int px = Math.Min((bx << 2) + (i & 3), width - 1);
            int py = Math.Min((by << 2) + (i >> 2), height - 1);
            dst16[i] = src[((py * width + px) << 2) + channel];
        }
    }

    public static void WriteBits(ref ulong lo, ref ulong hi, ref int bitPos, ulong value, int count)
    {
        ulong masked = value & ((1UL << count) - 1UL);
        if (bitPos + count <= 64)
            lo |= masked << bitPos;
        else if (bitPos >= 64)
            hi |= masked << (bitPos - 64);
        else
        {
            int loBits = 64 - bitPos;
            lo |= masked << bitPos;
            hi |= masked >> loBits;
        }
        bitPos += count;
    }
}
