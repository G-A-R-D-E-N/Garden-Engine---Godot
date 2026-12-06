using System;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services.Compression;

public static class RdoRgtcEncoder
{
    private const int HistoryWindow = BcEncodingPrimitives.HistoryWindow;

    public static byte[] EncodeBc5(ReadOnlySpan<byte> rgba8, int width, int height, float rdoLambda = 0.0f)
    {
        if (width < 1 || height < 1 || rgba8.Length < width * height * 4)
            throw new ArgumentException("Invalid RGBA8 buffer for BC5 encoding.");
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var output = new byte[bx * by * 16];
        var srcArr = rgba8.ToArray();
        float lambda = CompressionOptions.ClampRdoLambda(rdoLambda);
        float maxChanSse = lambda * 28.0f;
        int epQuantShift = 0;
        int bands = Math.Min(by, Math.Max(1, Environment.ProcessorCount * 2));

        Parallel.For(0, bands, band =>
        {
            int yStart = (band * by) / bands;
            int yEnd = ((band + 1) * by) / bands;
            Span<byte> chR = stackalloc byte[16], chG = stackalloc byte[16];
            Span<byte> cand = stackalloc byte[8];
            Span<ulong> histR = stackalloc ulong[HistoryWindow];
            Span<ulong> histG = stackalloc ulong[HistoryWindow];
            Span<byte> histDecR = stackalloc byte[HistoryWindow * 16];
            Span<byte> histDecG = stackalloc byte[HistoryWindow * 16];
            ulong[]? prevRowR = lambda > 0.0f && (yEnd - yStart) > 1 ? new ulong[bx] : null;
            ulong[]? prevRowG = lambda > 0.0f && (yEnd - yStart) > 1 ? new ulong[bx] : null;
            byte[]? prevDecR = prevRowR != null ? new byte[bx * 16] : null;
            byte[]? prevDecG = prevRowG != null ? new byte[bx * 16] : null;
            ulong[]? curRowR = prevRowR != null ? new ulong[bx] : null;
            ulong[]? curRowG = prevRowG != null ? new ulong[bx] : null;
            byte[]? curDecR = prevDecR != null ? new byte[bx * 16] : null;
            byte[]? curDecG = prevDecG != null ? new byte[bx * 16] : null;
            int histCountR = 0, histCursorR = 0;
            int histCountG = 0, histCursorG = 0;
            bool hasLastR = false, hasLastG = false;
            ulong lastR = 0, lastG = 0;

            for (int y = yStart; y < yEnd; y++)
            {
                bool hasAbove = prevDecR != null && y > yStart;
                for (int x = 0; x < bx; x++)
                {
                    BcEncodingPrimitives.ExtractBlockChannel(srcArr, width, height, x, y, 0, chR);
                    BcEncodingPrimitives.ExtractBlockChannel(srcArr, width, height, x, y, 1, chG);

                    ulong blkR = EncodeChannelWithRdo(
                        chR, histR, histDecR, histCountR,
                        hasAbove, hasAbove ? prevRowR![x] : 0UL, hasAbove ? prevDecR.AsSpan(x * 16, 16) : ReadOnlySpan<byte>.Empty,
                        lambda, maxChanSse, epQuantShift);
                    ulong blkG = EncodeChannelWithRdo(
                        chG, histG, histDecG, histCountG,
                        hasAbove, hasAbove ? prevRowG![x] : 0UL, hasAbove ? prevDecG.AsSpan(x * 16, 16) : ReadOnlySpan<byte>.Empty,
                        lambda, maxChanSse, epQuantShift);

                    if (lambda > 0.0f)
                    {
                        RecordHistory(blkR, cand, histR, histDecR, ref histCountR, ref histCursorR, ref hasLastR, ref lastR, curRowR, curDecR, x);
                        RecordHistory(blkG, cand, histG, histDecG, ref histCountG, ref histCursorG, ref hasLastG, ref lastG, curRowG, curDecG, x);
                    }

                    var dst = output.AsSpan((y * bx + x) * 16, 16);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst, blkR);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), blkG);
                }

                if (prevDecR != null)
                {
                    (prevRowR, curRowR) = (curRowR, prevRowR);
                    (prevRowG, curRowG) = (curRowG, prevRowG);
                    (prevDecR, curDecR) = (curDecR, prevDecR);
                    (prevDecG, curDecG) = (curDecG, prevDecG);
                }
            }
        });
        return output;
    }

    public static byte[] EncodeBc4(ReadOnlySpan<byte> rgba8, int width, int height, int channel = 0, float rdoLambda = 0.0f)
    {
        if (width < 1 || height < 1 || rgba8.Length < width * height * 4)
            throw new ArgumentException("Invalid RGBA8 buffer for BC4 encoding.");
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var output = new byte[bx * by * 8];
        var srcArr = rgba8.ToArray();
        float lambda = CompressionOptions.ClampRdoLambda(rdoLambda);
        float maxChanSse = lambda * 120.0f;
        int epQuantShift = lambda >= 0.25f ? 1 : 0;
        int bands = Math.Min(by, Math.Max(1, Environment.ProcessorCount * 2));

        Parallel.For(0, bands, band =>
        {
            int yStart = (band * by) / bands;
            int yEnd = ((band + 1) * by) / bands;
            Span<byte> ch = stackalloc byte[16], cand = stackalloc byte[8];
            Span<ulong> hist = stackalloc ulong[HistoryWindow];
            Span<byte> histDec = stackalloc byte[HistoryWindow * 16];
            ulong[]? prevRow = lambda > 0.0f && (yEnd - yStart) > 1 ? new ulong[bx] : null;
            byte[]? prevDec = prevRow != null ? new byte[bx * 16] : null;
            ulong[]? curRow = prevRow != null ? new ulong[bx] : null;
            byte[]? curDec = prevDec != null ? new byte[bx * 16] : null;
            int histCount = 0, histCursor = 0;
            bool hasLast = false;
            ulong lastBlk = 0;

            for (int y = yStart; y < yEnd; y++)
            {
                bool hasAbove = prevDec != null && y > yStart;
                for (int x = 0; x < bx; x++)
                {
                    BcEncodingPrimitives.ExtractBlockChannel(srcArr, width, height, x, y, channel, ch);
                    ulong blk = EncodeChannelWithRdo(
                        ch, hist, histDec, histCount,
                        hasAbove, hasAbove ? prevRow![x] : 0UL, hasAbove ? prevDec.AsSpan(x * 16, 16) : ReadOnlySpan<byte>.Empty,
                        lambda, maxChanSse, epQuantShift);
                    if (lambda > 0.0f)
                        RecordHistory(blk, cand, hist, histDec, ref histCount, ref histCursor, ref hasLast, ref lastBlk, curRow, curDec, x);
                    BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan((y * bx + x) * 8, 8), blk);
                }

                if (prevDec != null)
                {
                    (prevRow, curRow) = (curRow, prevRow);
                    (prevDec, curDec) = (curDec, prevDec);
                }
            }
        });
        return output;
    }

    private static void RecordHistory(
        ulong blk,
        Span<byte> cand,
        Span<ulong> hist,
        Span<byte> histDec,
        ref int histCount,
        ref int histCursor,
        ref bool hasLast,
        ref ulong lastBlk,
        ulong[]? curRow,
        byte[]? curDec,
        int x)
    {
        if (!hasLast || blk != lastBlk)
        {
            hist[histCursor] = blk;
            BinaryPrimitives.WriteUInt64LittleEndian(cand, blk);
            BcBlockDecoder.DecodeRgtcBlock(cand, histDec.Slice(histCursor * 16, 16));
            if (curDec != null)
            {
                histDec.Slice(histCursor * 16, 16).CopyTo(curDec.AsSpan(x * 16, 16));
                curRow![x] = blk;
            }
            histCursor = (histCursor + 1) & (HistoryWindow - 1);
            if (histCount < HistoryWindow) histCount++;
            lastBlk = blk;
            hasLast = true;
        }
        else if (curDec != null)
        {
            int prevSlot = (histCursor - 1) & (HistoryWindow - 1);
            histDec.Slice(prevSlot * 16, 16).CopyTo(curDec.AsSpan(x * 16, 16));
            curRow![x] = blk;
        }
    }

    private static ulong EncodeChannelWithRdo(
        ReadOnlySpan<byte> ch,
        ReadOnlySpan<ulong> hist,
        ReadOnlySpan<byte> histDec,
        int histCount,
        bool hasAbove,
        ulong aboveBlk,
        ReadOnlySpan<byte> aboveDec,
        float lambda,
        float maxSseInc,
        int epQuantShift)
    {
        if (lambda > 0.0f)
        {
            int sum = 0;
            for (int i = 0; i < 16; i++) sum += ch[i];
            int mean = BcEncodingPrimitives.QuantizeEndpoint((sum + 8) >> 4, epQuantShift);
            float flatSse = 0f;
            for (int i = 0; i < 16; i++) { int d = ch[i] - mean; flatSse += d * d; }
            if (flatSse <= maxSseInc * 0.55f)
                return (ulong)(byte)mean | ((ulong)(byte)mean << 8);
        }

        ulong best = EncodeChannelExact(ch, epQuantShift, out float bestSse);
        if (lambda <= 0.0f) return best;

        float bestScore = bestSse;
        ulong chosen = best;
        float bonus = lambda * 85.0f;
        int limit = Math.Min(histCount, HistoryWindow);
        for (int h = 0; h < limit; h++)
        {
            float sse = BcEncodingPrimitives.BlockSseChannel(ch, histDec.Slice(h * 16, 16));
            if (sse <= bestSse + maxSseInc)
            {
                float score = sse - bonus;
                if (score < bestScore)
                {
                    bestScore = score;
                    chosen = hist[h];
                }
            }
        }
        if (hasAbove)
        {
            float sse = BcEncodingPrimitives.BlockSseChannel(ch, aboveDec);
            if (sse <= bestSse + maxSseInc)
            {
                float score = sse - bonus;
                if (score < bestScore)
                {
                    chosen = aboveBlk;
                }
            }
        }
        return chosen;
    }

    private static ulong EncodeChannelExact(ReadOnlySpan<byte> ch, int epQuantShift, out float sse)
    {
        int lo = 255, hi = 0;
        for (int i = 0; i < 16; i++)
        {
            int v = ch[i];
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }
        if (lo == hi)
        {
            sse = 0f;
            int q = BcEncodingPrimitives.QuantizeEndpoint(hi, epQuantShift);
            return (ulong)(byte)q | ((ulong)(byte)q << 8);
        }
        int e0 = BcEncodingPrimitives.QuantizeEndpoint(hi, epQuantShift);
        int e1 = BcEncodingPrimitives.QuantizeEndpoint(lo, epQuantShift);
        if (e0 <= e1) { e0 = hi; e1 = lo; }
        Span<int> pal = stackalloc int[8];
        pal[0] = e0;
        pal[1] = e1;
        for (int k = 1; k <= 6; k++) pal[k + 1] = ((7 - k) * e0 + k * e1 + 3) / 7;

        ulong idxBits = 0;
        float totalSse = 0f;
        for (int i = 0; i < 16; i++)
        {
            int v = ch[i], bestK = 0, bestD = int.MaxValue;
            for (int k = 0; k < 8; k++)
            {
                int d = Math.Abs(v - pal[k]);
                if (d < bestD) { bestD = d; bestK = k; }
            }
            idxBits |= (ulong)bestK << (i * 3);
            totalSse += bestD * bestD;
        }
        sse = totalSse;
        return (ulong)(byte)e0 | ((ulong)(byte)e1 << 8) | (idxBits << 16);
    }
}
