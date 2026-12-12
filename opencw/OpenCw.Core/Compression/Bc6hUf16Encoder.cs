using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services.Compression;

public static class Bc6hUf16Encoder
{
    public static byte[] Encode(ReadOnlySpan<float> rgbFloat, int width, int height)
    {
        if (width < 1 || height < 1 || rgbFloat.Length < width * height * 3)
            throw new ArgumentException("Invalid RGB float buffer for BC6H encoding.");
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var output = new byte[bx * by * 16];
        float[] srcArr = ArrayPool<float>.Shared.Rent(rgbFloat.Length);
        try
        {
            rgbFloat.CopyTo(srcArr);
            var img = new Bc6hImage { Src = srcArr, Output = output, Width = width, Height = height, Bx = bx };
            Parallel.For(0, by, y => EncodeRow(in img, y));
        }
        finally
        {
            ArrayPool<float>.Shared.Return(srcArr);
        }
        return output;
    }

    private readonly struct Bc6hImage
    {
        public float[] Src { get; init; }
        public byte[] Output { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Bx { get; init; }
    }

    private struct Bc6hEndpoints
    {
        public int Er0, Eg0, Eb0, Er1, Eg1, Eb1;
    }

    private static void EncodeRow(in Bc6hImage img, int y)
    {
        Span<int> qRgb = stackalloc int[48];
        Span<int> indices = stackalloc int[16];
        for (int x = 0; x < img.Bx; x++)
        {
            EncodeBlock(in img, x, y, qRgb, indices, out ulong lo, out ulong hi);
            var dst = img.Output.AsSpan((y * img.Bx + x) * 16, 16);
            BinaryPrimitives.WriteUInt64LittleEndian(dst, lo);
            BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), hi);
        }
    }

    private static void EncodeBlock(in Bc6hImage img, int x, int y, Span<int> qRgb, Span<int> indices,
                                    out ulong lo, out ulong hi)
    {
        Bc6hEndpoints ep = ExtractQuantizedBlock(in img, x, y, qRgb);
        AssignIndices(qRgb, in ep, indices);
        if (indices[0] >= 8)
        {
            (ep.Er0, ep.Er1) = (ep.Er1, ep.Er0);
            (ep.Eg0, ep.Eg1) = (ep.Eg1, ep.Eg0);
            (ep.Eb0, ep.Eb1) = (ep.Eb1, ep.Eb0);
            for (int i = 0; i < 16; i++) indices[i] = 15 - indices[i];
        }
        PackMode3Block(in ep, indices, out lo, out hi);
    }

    private static Bc6hEndpoints ExtractQuantizedBlock(in Bc6hImage img, int x, int y, Span<int> qRgb)
    {
        int minR = 0xFFFF, minG = 0xFFFF, minB = 0xFFFF;
        int maxR = 0, maxG = 0, maxB = 0;
        for (int i = 0; i < 16; i++)
        {
            int px = Math.Min((x << 2) + (i & 3), img.Width - 1);
            int py = Math.Min((y << 2) + (i >> 2), img.Height - 1);
            int p = (py * img.Width + px) * 3;
            int r = HalfToUnquantized(img.Src[p]);
            int g = HalfToUnquantized(img.Src[p + 1]);
            int b = HalfToUnquantized(img.Src[p + 2]);
            qRgb[i * 3] = r; qRgb[i * 3 + 1] = g; qRgb[i * 3 + 2] = b;
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
            if (g < minG) minG = g;
            if (g > maxG) maxG = g;
            if (b < minB) minB = b;
            if (b > maxB) maxB = b;
        }
        return new Bc6hEndpoints
        {
            Er0 = Quantize10(minR), Eg0 = Quantize10(minG), Eb0 = Quantize10(minB),
            Er1 = Quantize10(maxR), Eg1 = Quantize10(maxG), Eb1 = Quantize10(maxB),
        };
    }

    private static void AssignIndices(ReadOnlySpan<int> qRgb, in Bc6hEndpoints ep, Span<int> indices)
    {
        int ur0 = Unquantize10(ep.Er0), ug0 = Unquantize10(ep.Eg0), ub0 = Unquantize10(ep.Eb0);
        int ur1 = Unquantize10(ep.Er1), ug1 = Unquantize10(ep.Eg1), ub1 = Unquantize10(ep.Eb1);
        for (int i = 0; i < 16; i++)
        {
            int r = qRgb[i * 3], g = qRgb[i * 3 + 1], b = qRgb[i * 3 + 2];
            int bestIdx = 0;
            long bestErr = long.MaxValue;
            for (int k = 0; k < 16; k++)
            {
                int w = BcBlockDecoder.Weights4[k];
                long dr = r - (((64 - w) * ur0 + w * ur1 + 32) >> 6);
                long dg = g - (((64 - w) * ug0 + w * ug1 + 32) >> 6);
                long db = b - (((64 - w) * ub0 + w * ub1 + 32) >> 6);
                long err = dr * dr + dg * dg + db * db;
                if (err < bestErr) { bestErr = err; bestIdx = k; }
            }
            indices[i] = bestIdx;
        }
    }

    private static void PackMode3Block(in Bc6hEndpoints ep, ReadOnlySpan<int> indices, out ulong lo, out ulong hi)
    {
        lo = 0; hi = 0;
        int bitPos = 0;
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, 0x03UL, 5);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)ep.Er0, 10);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)ep.Eg0, 10);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)ep.Eb0, 10);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)ep.Er1, 10);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)ep.Eg1, 10);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)ep.Eb1, 10);
        for (int i = 0; i < 16; i++)
            BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)indices[i], i == 0 ? 3 : 4);
    }

    private static int HalfToUnquantized(float v)
    {
        float clamped = Math.Clamp(float.IsFinite(v) ? v : 0f, 0f, 65504f);
        ushort h = BitConverter.HalfToUInt16Bits((Half)clamped);
        return Math.Clamp((h << 6) / 31, 0, 0xFFFF);
    }

    private static int Quantize10(int u) => Math.Clamp((u + 32) >> 6, 0, 1023);

    private static int Unquantize10(int q) => q <= 0 ? 0 : q >= 1023 ? 0xFFFF : ((q << 6) + 32);
}
