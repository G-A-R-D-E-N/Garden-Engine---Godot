using System;

namespace OpenCommonwealth.Services.Compression;

public static class Bc7Mode6Encoder
{
    public static bool TryCollapseConstant(ReadOnlySpan<byte> block, float maxSse, int quantShift, out ulong lo, out ulong hi)
    {
        int sr = 0, sg = 0, sb = 0, sa = 0;
        for (int i = 0; i < 16; i++)
        {
            int o = i << 2;
            sr += block[o]; sg += block[o + 1]; sb += block[o + 2]; sa += block[o + 3];
        }
        int mr = BcEncodingPrimitives.QuantizeEndpoint((sr + 8) >> 4, quantShift);
        int mg = BcEncodingPrimitives.QuantizeEndpoint((sg + 8) >> 4, quantShift);
        int mb = BcEncodingPrimitives.QuantizeEndpoint((sb + 8) >> 4, quantShift);
        int ma = BcEncodingPrimitives.QuantizeEndpoint((sa + 8) >> 4, quantShift);
        float sse = 0f;
        for (int i = 0; i < 16; i++)
        {
            int o = i << 2;
            int dr = block[o] - mr, dg = block[o + 1] - mg, db = block[o + 2] - mb, da = block[o + 3] - ma;
            sse += dr * dr + dg * dg + db * db + da * da;
            if (sse > maxSse) { lo = 0; hi = 0; return false; }
        }
        Span<int> zeros = stackalloc int[16];
        Pack(mr, mg, mb, ma, mr, mg, mb, ma, zeros, out lo, out hi);
        return true;
    }

    public static void Encode(ReadOnlySpan<byte> block, int epQuantShift, int selectorQuantRange, Span<int> indices, out ulong lo, out ulong hi, out float bestSse)
    {
        Span<float> mean = stackalloc float[4];
        int minR = 255, minG = 255, minB = 255, minA = 255;
        int maxR = 0, maxG = 0, maxB = 0, maxA = 0;
        for (int i = 0; i < 16; i++)
        {
            int o = i << 2;
            int r = block[o], g = block[o + 1], b = block[o + 2], a = block[o + 3];
            mean[0] += r; mean[1] += g; mean[2] += b; mean[3] += a;
            if (r < minR) minR = r; if (r > maxR) maxR = r;
            if (g < minG) minG = g; if (g > maxG) maxG = g;
            if (b < minB) minB = b; if (b > maxB) maxB = b;
            if (a < minA) minA = a; if (a > maxA) maxA = a;
        }

        if (minR == maxR && minG == maxG && minB == maxB && minA == maxA)
        {
            int qr = BcEncodingPrimitives.QuantizeEndpoint(minR, epQuantShift);
            int qg = BcEncodingPrimitives.QuantizeEndpoint(minG, epQuantShift);
            int qb = BcEncodingPrimitives.QuantizeEndpoint(minB, epQuantShift);
            int qa = BcEncodingPrimitives.QuantizeEndpoint(minA, epQuantShift);
            indices.Clear();
            Pack(qr, qg, qb, qa, qr, qg, qb, qa, indices, out lo, out hi);
            bestSse = 0f;
            return;
        }

        for (int c = 0; c < 4; c++) mean[c] *= 0.0625f;
        Span<float> axis = stackalloc float[4];
        axis[0] = maxR - minR; axis[1] = maxG - minG; axis[2] = maxB - minB; axis[3] = maxA - minA;
        float norm = MathF.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2] + axis[3] * axis[3]);
        if (norm > 1e-5f)
            for (int c = 0; c < 4; c++) axis[c] /= norm;

        for (int iter = 0; iter < 3; iter++)
        {
            float nx = 0, ny = 0, nz = 0, nw = 0;
            for (int i = 0; i < 16; i++)
            {
                int o = i << 2;
                float dr = block[o] - mean[0], dg = block[o + 1] - mean[1], db = block[o + 2] - mean[2], da = block[o + 3] - mean[3];
                float proj = dr * axis[0] + dg * axis[1] + db * axis[2] + da * axis[3];
                nx += dr * proj; ny += dg * proj; nz += db * proj; nw += da * proj;
            }
            float l = MathF.Sqrt(nx * nx + ny * ny + nz * nz + nw * nw);
            if (l < 1e-5f) break;
            axis[0] = nx / l; axis[1] = ny / l; axis[2] = nz / l; axis[3] = nw / l;
        }

        float tMin = float.MaxValue, tMax = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            int o = i << 2;
            float t = (block[o] - mean[0]) * axis[0] + (block[o + 1] - mean[1]) * axis[1]
                + (block[o + 2] - mean[2]) * axis[2] + (block[o + 3] - mean[3]) * axis[3];
            if (t < tMin) tMin = t;
            if (t > tMax) tMax = t;
        }

        Span<float> e0 = stackalloc float[4], e1 = stackalloc float[4];
        for (int c = 0; c < 4; c++)
        {
            e0[c] = Math.Clamp(mean[c] + axis[c] * tMin, 0f, 255f);
            e1[c] = Math.Clamp(mean[c] + axis[c] * tMax, 0f, 255f);
        }

        int r0 = (int)MathF.Round(e0[0]), g0 = (int)MathF.Round(e0[1]), b0 = (int)MathF.Round(e0[2]), a0 = (int)MathF.Round(e0[3]);
        int r1 = (int)MathF.Round(e1[0]), g1 = (int)MathF.Round(e1[1]), b1 = (int)MathF.Round(e1[2]), a1 = (int)MathF.Round(e1[3]);
        AssignIndices(block, r0, g0, b0, a0, r1, g1, b1, a1, indices);
        RefitEndpoints(block, indices, e0, e1);

        int fr0 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e0[0]), epQuantShift);
        int fg0 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e0[1]), epQuantShift);
        int fb0 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e0[2]), epQuantShift);
        int fa0 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e0[3]), epQuantShift);
        int fr1 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e1[0]), epQuantShift);
        int fg1 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e1[1]), epQuantShift);
        int fb1 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e1[2]), epQuantShift);
        int fa1 = BcEncodingPrimitives.QuantizeEndpoint((int)MathF.Round(e1[3]), epQuantShift);

        bestSse = AssignIndices(block, fr0, fg0, fb0, fa0, fr1, fg1, fb1, fa1, indices);
        if (selectorQuantRange > 0)
        {
            int maxRange = Math.Max(Math.Max(maxR - minR, maxG - minG), Math.Max(maxB - minB, maxA - minA));
            if (maxRange <= selectorQuantRange)
            {
                for (int i = 0; i < 16; i++)
                {
                    int idx = indices[i];
                    if (idx > 0 && idx < 15)
                        indices[i] = Math.Min(14, (idx + 1) & ~1);
                }
            }
        }
        Pack(fr0, fg0, fb0, fa0, fr1, fg1, fb1, fa1, indices, out lo, out hi);
    }

    private static float AssignIndices(ReadOnlySpan<byte> block, int r0, int g0, int b0, int a0, int r1, int g1, int b1, int a1, Span<int> indices)
    {
        float totalSse = 0f;
        float dr = r1 - r0, dg = g1 - g0, db = b1 - b0, da = a1 - a0;
        float lenSq = dr * dr + dg * dg + db * db + da * da;
        float invLenSq = lenSq > 1e-4f ? 15.0f / lenSq : 0f;
        for (int i = 0; i < 16; i++)
        {
            int o = i << 2;
            int idx = 0;
            if (invLenSq > 0f)
            {
                float proj = ((block[o] - r0) * dr + (block[o + 1] - g0) * dg + (block[o + 2] - b0) * db + (block[o + 3] - a0) * da) * invLenSq;
                idx = Math.Clamp((int)MathF.Round(proj), 0, 15);
            }
            int w = BcBlockDecoder.Weights4[idx];
            int pr = ((64 - w) * r0 + w * r1 + 32) >> 6;
            int pg = ((64 - w) * g0 + w * g1 + 32) >> 6;
            int pb = ((64 - w) * b0 + w * b1 + 32) >> 6;
            int pa = ((64 - w) * a0 + w * a1 + 32) >> 6;
            int er = block[o] - pr, eg = block[o + 1] - pg, eb = block[o + 2] - pb, ea = block[o + 3] - pa;
            indices[i] = idx;
            totalSse += er * er + eg * eg + eb * eb + ea * ea;
        }
        return totalSse;
    }

    private static void RefitEndpoints(ReadOnlySpan<byte> block, ReadOnlySpan<int> indices, Span<float> e0, Span<float> e1)
    {
        float aa = 0f, ab = 0f, bb = 0f;
        Span<float> ax = stackalloc float[4], bx = stackalloc float[4];
        for (int i = 0; i < 16; i++)
        {
            float w = BcBlockDecoder.Weights4[indices[i]] * (1f / 64f);
            float v = 1f - w;
            aa += v * v; ab += v * w; bb += w * w;
            int o = i << 2;
            for (int c = 0; c < 4; c++)
            {
                float val = block[o + c];
                ax[c] += v * val;
                bx[c] += w * val;
            }
        }
        float det = aa * bb - ab * ab;
        if (MathF.Abs(det) < 1e-4f) return;
        float invDet = 1f / det;
        for (int c = 0; c < 4; c++)
        {
            e0[c] = Math.Clamp((bb * ax[c] - ab * bx[c]) * invDet, 0f, 255f);
            e1[c] = Math.Clamp((aa * bx[c] - ab * ax[c]) * invDet, 0f, 255f);
        }
    }

    private static void Pack(int r0, int g0, int b0, int a0, int r1, int g1, int b1, int a1, Span<int> indices, out ulong lo, out ulong hi)
    {
        if (indices[0] >= 8)
        {
            (r0, r1) = (r1, r0); (g0, g1) = (g1, g0); (b0, b1) = (b1, b0); (a0, a1) = (a1, a0);
            for (int i = 0; i < 16; i++) indices[i] = 15 - indices[i];
        }
        int p0 = ((r0 & 1) + (g0 & 1) + (b0 & 1) + (a0 & 1)) >= 2 ? 1 : 0;
        int p1 = ((r1 & 1) + (g1 & 1) + (b1 & 1) + (a1 & 1)) >= 2 ? 1 : 0;
        lo = 0; hi = 0;
        int bitPos = 0;
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, 0x40UL, 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(r0 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(r1 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(g0 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(g1 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(b0 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(b1 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(a0 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)(a1 >> 1), 7);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)p0, 1);
        BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)p1, 1);
        for (int i = 0; i < 16; i++)
            BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)indices[i], i == 0 ? 3 : 4);
    }
}
