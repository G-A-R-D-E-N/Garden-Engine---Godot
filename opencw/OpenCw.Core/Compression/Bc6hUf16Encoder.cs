using System;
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
        var srcArr = rgbFloat.ToArray();

        Parallel.For(0, by, y =>
        {
            Span<int> qRgb = stackalloc int[48];
            Span<int> indices = stackalloc int[16];
            for (int x = 0; x < bx; x++)
            {
                int minR = 0xFFFF, minG = 0xFFFF, minB = 0xFFFF;
                int maxR = 0, maxG = 0, maxB = 0;
                for (int i = 0; i < 16; i++)
                {
                    int px = Math.Min((x << 2) + (i & 3), width - 1);
                    int py = Math.Min((y << 2) + (i >> 2), height - 1);
                    int p = (py * width + px) * 3;
                    int r = HalfToUnquantized(srcArr[p]);
                    int g = HalfToUnquantized(srcArr[p + 1]);
                    int b = HalfToUnquantized(srcArr[p + 2]);
                    qRgb[i * 3] = r; qRgb[i * 3 + 1] = g; qRgb[i * 3 + 2] = b;
                    if (r < minR) minR = r; if (r > maxR) maxR = r;
                    if (g < minG) minG = g; if (g > maxG) maxG = g;
                    if (b < minB) minB = b; if (b > maxB) maxB = b;
                }

                int er0 = Quantize10(minR), eg0 = Quantize10(minG), eb0 = Quantize10(minB);
                int er1 = Quantize10(maxR), eg1 = Quantize10(maxG), eb1 = Quantize10(maxB);
                int ur0 = Unquantize10(er0), ug0 = Unquantize10(eg0), ub0 = Unquantize10(eb0);
                int ur1 = Unquantize10(er1), ug1 = Unquantize10(eg1), ub1 = Unquantize10(eb1);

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

                if (indices[0] >= 8)
                {
                    (er0, er1) = (er1, er0);
                    (eg0, eg1) = (eg1, eg0);
                    (eb0, eb1) = (eb1, eb0);
                    for (int i = 0; i < 16; i++) indices[i] = 15 - indices[i];
                }

                ulong lo = 0, hi = 0;
                int bitPos = 0;
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, 0x03UL, 5);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)er0, 10);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)eg0, 10);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)eb0, 10);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)er1, 10);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)eg1, 10);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)eb1, 10);
                for (int i = 0; i < 16; i++)
                    BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)indices[i], i == 0 ? 3 : 4);

                var dst = output.AsSpan((y * bx + x) * 16, 16);
                BinaryPrimitives.WriteUInt64LittleEndian(dst, lo);
                BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), hi);
            }
        });
        return output;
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
