using System;

namespace OpenCommonwealth.Services.Compression;

public static class Bc7Mode1Encoder
{
    public static bool TryEncode(ReadOnlySpan<byte> block, float currentBestSse, out ulong bestLo, out ulong bestHi, out float bestSse)
    {
        bestLo = 0; bestHi = 0; bestSse = currentBestSse;
        bool improved = false;
        Span<int> r = stackalloc int[4], g = stackalloc int[4], b = stackalloc int[4];
        Span<int> indices = stackalloc int[16];

        for (int part = 0; part < BcBlockDecoder.Partition2Masks.Length; part++)
        {
            ushort mask = BcBlockDecoder.Partition2Masks[part];
            int anchor2 = BcBlockDecoder.Partition2Anchors[part];
            for (int s = 0; s < 2; s++)
            {
                int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
                for (int i = 0; i < 16; i++)
                {
                    if (((mask >> i) & 1) != s) continue;
                    int o = i << 2;
                    int cr = block[o], cg = block[o + 1], cb = block[o + 2];
                    if (cr < minR) minR = cr; if (cr > maxR) maxR = cr;
                    if (cg < minG) minG = cg; if (cg > maxG) maxG = cg;
                    if (cb < minB) minB = cb; if (cb > maxB) maxB = cb;
                }
                r[s * 2] = minR >> 2; r[s * 2 + 1] = maxR >> 2;
                g[s * 2] = minG >> 2; g[s * 2 + 1] = maxG >> 2;
                b[s * 2] = minB >> 2; b[s * 2 + 1] = maxB >> 2;
            }
            float sse = 0f;
            for (int i = 0; i < 16; i++)
            {
                int s = ((mask >> i) & 1) << 1;
                int er0 = (r[s] << 2) | (r[s] >> 5), er1 = (r[s + 1] << 2) | (r[s + 1] >> 5);
                int eg0 = (g[s] << 2) | (g[s] >> 5), eg1 = (g[s + 1] << 2) | (g[s + 1] >> 5);
                int eb0 = (b[s] << 2) | (b[s] >> 5), eb1 = (b[s + 1] << 2) | (b[s + 1] >> 5);
                int o = i << 2;
                int bestK = 0, bestErr = int.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    int w = BcBlockDecoder.Weights3[k];
                    int dr = block[o] - (((64 - w) * er0 + w * er1 + 32) >> 6);
                    int dg = block[o + 1] - (((64 - w) * eg0 + w * eg1 + 32) >> 6);
                    int db = block[o + 2] - (((64 - w) * eb0 + w * eb1 + 32) >> 6);
                    int err = dr * dr + dg * dg + db * db;
                    if (err < bestErr) { bestErr = err; bestK = k; }
                }
                indices[i] = bestK;
                sse += bestErr;
            }
            if (sse < bestSse)
            {
                if (indices[0] >= 4)
                {
                    (r[0], r[1]) = (r[1], r[0]); (g[0], g[1]) = (g[1], g[0]); (b[0], b[1]) = (b[1], b[0]);
                    for (int i = 0; i < 16; i++) if (((mask >> i) & 1) == 0) indices[i] = 7 - indices[i];
                }
                if (indices[anchor2] >= 4)
                {
                    (r[2], r[3]) = (r[3], r[2]); (g[2], g[3]) = (g[3], g[2]); (b[2], b[3]) = (b[3], b[2]);
                    for (int i = 0; i < 16; i++) if (((mask >> i) & 1) == 1) indices[i] = 7 - indices[i];
                }
                ulong lo = 0, hi = 0;
                int bitPos = 0;
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, 0x02UL, 2);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)part, 6);
                for (int i = 0; i < 4; i++) BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)r[i], 6);
                for (int i = 0; i < 4; i++) BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)g[i], 6);
                for (int i = 0; i < 4; i++) BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)b[i], 6);
                BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, 0UL, 2);
                for (int i = 0; i < 16; i++)
                    BcEncodingPrimitives.WriteBits(ref lo, ref hi, ref bitPos, (ulong)indices[i], (i == 0 || i == anchor2) ? 2 : 3);
                bestLo = lo; bestHi = hi; bestSse = sse; improved = true;
            }
        }
        return improved;
    }
}
