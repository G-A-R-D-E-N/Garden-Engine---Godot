using System;
using System.Buffers.Binary;

namespace OpenCommonwealth.Services.Compression;

public static class BcBlockDecoder
{
    public static readonly int[] Weights2 = [0, 21, 43, 64];
    public static readonly int[] Weights3 = [0, 9, 18, 27, 37, 46, 55, 64];
    public static readonly int[] Weights4 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

    public static readonly ushort[] Partition2Masks =
    [
        0xCCCC, 0x8888, 0xEEEE, 0xECC8, 0xC880, 0xFEEC, 0xFEC8, 0xEC80,
        0xC800, 0xFFEC, 0xFE80, 0xE800, 0xFFE8, 0xFF00, 0xFFF0, 0xF000,
        0xF710, 0x008E, 0x7100, 0x08CE, 0x008C, 0x7310, 0x3100, 0x8CCE,
        0x088C, 0x3110, 0x6666, 0x366C, 0x17E8, 0x0FF0, 0x718E, 0x399C,
        0xAAAA, 0xF0F0, 0x5A5A, 0x33CC, 0x3C3C, 0x55AA, 0x9696, 0xA55A,
        0x73CE, 0x13C8, 0x324C, 0x3BDC, 0x6996, 0xC33C, 0x9966, 0x0660,
        0x0272, 0x04E4, 0x4E40, 0x2720, 0xC936, 0x936C, 0x39C6, 0x639C,
        0x9336, 0x9CC6, 0x817E, 0xE718, 0xCCF0, 0x0FCC, 0x7744, 0xEE22,
    ];

    public static readonly byte[] Partition2Anchors =
    [
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
        15,  2,  8,  2,  2,  8,  8, 15,  2,  8,  2,  2,  8,  8,  2,  2,
        15, 15,  6,  8,  2,  8, 15, 15,  2,  8,  2,  2,  2, 15, 15,  6,
         6,  2,  6,  8, 15, 15,  2,  2, 15, 15, 15, 15, 15,  2,  2, 15,
    ];

    public static byte[] DecodeBc4(ReadOnlySpan<byte> blocks, int width, int height)
    {
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var rgba = new byte[width * height * 4];
        Span<byte> rVals = stackalloc byte[16];
        for (int y = 0; y < by; y++)
        {
            for (int x = 0; x < bx; x++)
            {
                DecodeRgtcBlock(blocks.Slice((y * bx + x) * 8, 8), rVals);
                for (int i = 0; i < 16; i++)
                {
                    int px = (x << 2) + (i & 3), py = (y << 2) + (i >> 2);
                    if (px >= width || py >= height) continue;
                    int p = (py * width + px) << 2;
                    rgba[p] = rVals[i];
                    rgba[p + 1] = rVals[i];
                    rgba[p + 2] = rVals[i];
                    rgba[p + 3] = 255;
                }
            }
        }
        return rgba;
    }

    public static byte[] DecodeBc5(ReadOnlySpan<byte> blocks, int width, int height)
    {
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var rgba = new byte[width * height * 4];
        Span<byte> rVals = stackalloc byte[16], gVals = stackalloc byte[16];
        for (int y = 0; y < by; y++)
        {
            for (int x = 0; x < bx; x++)
            {
                int off = (y * bx + x) * 16;
                DecodeRgtcBlock(blocks.Slice(off, 8), rVals);
                DecodeRgtcBlock(blocks.Slice(off + 8, 8), gVals);
                for (int i = 0; i < 16; i++)
                {
                    int px = (x << 2) + (i & 3), py = (y << 2) + (i >> 2);
                    if (px >= width || py >= height) continue;
                    int p = (py * width + px) << 2;
                    rgba[p] = rVals[i];
                    rgba[p + 1] = gVals[i];
                    rgba[p + 2] = 255;
                    rgba[p + 3] = 255;
                }
            }
        }
        return rgba;
    }

    public static byte[] DecodeBc7(ReadOnlySpan<byte> blocks, int width, int height)
    {
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var rgba = new byte[width * height * 4];
        Span<byte> blockPixels = stackalloc byte[64];
        for (int y = 0; y < by; y++)
        {
            for (int x = 0; x < bx; x++)
            {
                DecodeBc7Block(blocks.Slice((y * bx + x) * 16, 16), blockPixels);
                for (int i = 0; i < 16; i++)
                {
                    int px = (x << 2) + (i & 3), py = (y << 2) + (i >> 2);
                    if (px >= width || py >= height) continue;
                    int dst = (py * width + px) << 2;
                    int src = i << 2;
                    rgba[dst] = blockPixels[src];
                    rgba[dst + 1] = blockPixels[src + 1];
                    rgba[dst + 2] = blockPixels[src + 2];
                    rgba[dst + 3] = blockPixels[src + 3];
                }
            }
        }
        return rgba;
    }

    public static float[] DecodeBc6hUf16(ReadOnlySpan<byte> blocks, int width, int height)
    {
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var rgb = new float[width * height * 3];
        Span<float> blockPixels = stackalloc float[48];
        for (int y = 0; y < by; y++)
        {
            for (int x = 0; x < bx; x++)
            {
                DecodeBc6hMode11Block(blocks.Slice((y * bx + x) * 16, 16), blockPixels);
                for (int i = 0; i < 16; i++)
                {
                    int px = (x << 2) + (i & 3), py = (y << 2) + (i >> 2);
                    if (px >= width || py >= height) continue;
                    int dst = (py * width + px) * 3;
                    int src = i * 3;
                    rgb[dst] = blockPixels[src];
                    rgb[dst + 1] = blockPixels[src + 1];
                    rgb[dst + 2] = blockPixels[src + 2];
                }
            }
        }
        return rgb;
    }

    public static void DecodeRgtcBlock(ReadOnlySpan<byte> block, Span<byte> dst16)
    {
        int e0 = block[0], e1 = block[1];
        Span<byte> pal = stackalloc byte[8];
        pal[0] = (byte)e0;
        pal[1] = (byte)e1;
        if (e0 > e1)
        {
            for (int k = 1; k <= 6; k++)
                pal[k + 1] = (byte)(((7 - k) * e0 + k * e1 + 3) / 7);
        }
        else
        {
            for (int k = 1; k <= 4; k++)
                pal[k + 1] = (byte)(((5 - k) * e0 + k * e1 + 2) / 5);
            pal[6] = 0;
            pal[7] = 255;
        }
        ulong bits = (ulong)block[2]
            | ((ulong)block[3] << 8)
            | ((ulong)block[4] << 16)
            | ((ulong)block[5] << 24)
            | ((ulong)block[6] << 32)
            | ((ulong)block[7] << 40);
        for (int i = 0; i < 16; i++)
            dst16[i] = pal[(int)((bits >> (i * 3)) & 7UL)];
    }

    public static void DecodeBc7Block(ReadOnlySpan<byte> block, Span<byte> rgba64)
    {
        ulong lo = BinaryPrimitives.ReadUInt64LittleEndian(block);
        ulong hi = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(8, 8));
        byte first = block[0];
        if ((first & 0x7F) == 0x40)
        {
            DecodeBc7Mode6(lo, hi, rgba64);
            return;
        }
        if ((first & 0x03) == 0x02)
        {
            DecodeBc7Mode1(lo, hi, rgba64);
            return;
        }
        rgba64.Clear();
    }

    private static void DecodeBc7Mode6(ulong lo, ulong hi, Span<byte> rgba64)
    {
        int bitPos = 7;
        int r0 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int r1 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int g0 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int g1 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int b0 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int b1 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int a0 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int a1 = (int)ReadBits(lo, hi, ref bitPos, 7);
        int p0 = (int)ReadBits(lo, hi, ref bitPos, 1);
        int p1 = (int)ReadBits(lo, hi, ref bitPos, 1);

        r0 = (r0 << 1) | p0; r1 = (r1 << 1) | p1;
        g0 = (g0 << 1) | p0; g1 = (g1 << 1) | p1;
        b0 = (b0 << 1) | p0; b1 = (b1 << 1) | p1;
        a0 = (a0 << 1) | p0; a1 = (a1 << 1) | p1;

        for (int i = 0; i < 16; i++)
        {
            int idx = (int)ReadBits(lo, hi, ref bitPos, i == 0 ? 3 : 4);
            int w = Weights4[idx];
            int o = i << 2;
            rgba64[o] = (byte)(((64 - w) * r0 + w * r1 + 32) >> 6);
            rgba64[o + 1] = (byte)(((64 - w) * g0 + w * g1 + 32) >> 6);
            rgba64[o + 2] = (byte)(((64 - w) * b0 + w * b1 + 32) >> 6);
            rgba64[o + 3] = (byte)(((64 - w) * a0 + w * a1 + 32) >> 6);
        }
    }

    private static void DecodeBc7Mode1(ulong lo, ulong hi, Span<byte> rgba64)
    {
        int bitPos = 2;
        int part = (int)ReadBits(lo, hi, ref bitPos, 6);
        Span<int> r = stackalloc int[4], g = stackalloc int[4], b = stackalloc int[4];
        for (int i = 0; i < 4; i++) r[i] = (int)ReadBits(lo, hi, ref bitPos, 6);
        for (int i = 0; i < 4; i++) g[i] = (int)ReadBits(lo, hi, ref bitPos, 6);
        for (int i = 0; i < 4; i++) b[i] = (int)ReadBits(lo, hi, ref bitPos, 6);
        int p0 = (int)ReadBits(lo, hi, ref bitPos, 1);
        int p1 = (int)ReadBits(lo, hi, ref bitPos, 1);
        for (int i = 0; i < 4; i++)
        {
            int p = i < 2 ? p0 : p1;
            r[i] = (r[i] << 2) | (p << 1) | (r[i] >> 5);
            g[i] = (g[i] << 2) | (p << 1) | (g[i] >> 5);
            b[i] = (b[i] << 2) | (p << 1) | (b[i] >> 5);
        }
        ushort mask = part < Partition2Masks.Length ? Partition2Masks[part] : (ushort)0xCCCC;
        int anchor2 = part < Partition2Anchors.Length ? Partition2Anchors[part] : 15;
        for (int i = 0; i < 16; i++)
        {
            int subset = (mask >> i) & 1;
            int idx = (int)ReadBits(lo, hi, ref bitPos, (i == 0 || i == anchor2) ? 2 : 3);
            int w = Weights3[idx];
            int s = subset << 1;
            int o = i << 2;
            rgba64[o] = (byte)(((64 - w) * r[s] + w * r[s + 1] + 32) >> 6);
            rgba64[o + 1] = (byte)(((64 - w) * g[s] + w * g[s + 1] + 32) >> 6);
            rgba64[o + 2] = (byte)(((64 - w) * b[s] + w * b[s + 1] + 32) >> 6);
            rgba64[o + 3] = 255;
        }
    }

    public static void DecodeBc6hMode11Block(ReadOnlySpan<byte> block, Span<float> rgb48)
    {
        ulong lo = BinaryPrimitives.ReadUInt64LittleEndian(block);
        ulong hi = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(8, 8));
        int bitPos = 5;
        int r0 = UnquantizeUf16((int)ReadBits(lo, hi, ref bitPos, 10));
        int g0 = UnquantizeUf16((int)ReadBits(lo, hi, ref bitPos, 10));
        int b0 = UnquantizeUf16((int)ReadBits(lo, hi, ref bitPos, 10));
        int r1 = UnquantizeUf16((int)ReadBits(lo, hi, ref bitPos, 10));
        int g1 = UnquantizeUf16((int)ReadBits(lo, hi, ref bitPos, 10));
        int b1 = UnquantizeUf16((int)ReadBits(lo, hi, ref bitPos, 10));
        for (int i = 0; i < 16; i++)
        {
            int idx = (int)ReadBits(lo, hi, ref bitPos, i == 0 ? 3 : 4);
            int w = Weights4[idx];
            int ri = (((64 - w) * r0 + w * r1 + 32) >> 6) * 31 >> 6;
            int gi = (((64 - w) * g0 + w * g1 + 32) >> 6) * 31 >> 6;
            int bi = (((64 - w) * b0 + w * b1 + 32) >> 6) * 31 >> 6;
            int o = i * 3;
            rgb48[o] = (float)BitConverter.UInt16BitsToHalf((ushort)Math.Clamp(ri, 0, 0x7BFF));
            rgb48[o + 1] = (float)BitConverter.UInt16BitsToHalf((ushort)Math.Clamp(gi, 0, 0x7BFF));
            rgb48[o + 2] = (float)BitConverter.UInt16BitsToHalf((ushort)Math.Clamp(bi, 0, 0x7BFF));
        }
    }

    private static int UnquantizeUf16(int x) => x <= 0 ? 0 : x >= 1023 ? 0xFFFF : ((x << 6) + 32);

    private static ulong ReadBits(ulong lo, ulong hi, ref int bitPos, int count)
    {
        ulong mask = (1UL << count) - 1UL;
        ulong value;
        if (bitPos + count <= 64)
            value = (lo >> bitPos) & mask;
        else if (bitPos >= 64)
            value = (hi >> (bitPos - 64)) & mask;
        else
        {
            int loBits = 64 - bitPos;
            value = ((lo >> bitPos) | (hi << loBits)) & mask;
        }
        bitPos += count;
        return value;
    }
}
