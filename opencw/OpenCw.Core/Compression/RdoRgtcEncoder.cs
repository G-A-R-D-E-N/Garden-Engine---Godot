using System;
using System.Buffers;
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
        byte[] srcArr = ArrayPool<byte>.Shared.Rent(rgba8.Length);
        try
        {
            rgba8.CopyTo(srcArr);
            float lambda = CompressionOptions.ClampRdoLambda(rdoLambda);
            float maxChanSse = lambda * 28.0f;
            int epQuantShift = 0;
            int bands = Math.Min(by, Math.Max(1, Environment.ProcessorCount * 2));

            var job = new RgtcJob
            {
                SrcArr = srcArr, Output = output, Width = width, Height = height, Bx = bx, By = by, Bands = bands,
                Lambda = lambda, MaxChanSse = maxChanSse, EpQuantShift = epQuantShift,
            };
            Parallel.For(0, bands, band => EncodeBc5Band(in job, band));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(srcArr);
        }
        return output;
    }

    private readonly struct RgtcJob
    {
        public byte[] SrcArr { get; init; }
        public byte[] Output { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Bx { get; init; }
        public int By { get; init; }
        public int Bands { get; init; }
        public int Channel { get; init; }
        public int EpQuantShift { get; init; }
        public float Lambda { get; init; }
        public float MaxChanSse { get; init; }
    }

    private struct Bc5RowBuffers : IDisposable
    {
        public ulong[]? PrevR, PrevG, CurR, CurG;
        public byte[]? PrevDecR, PrevDecG, CurDecR, CurDecG;

        public Bc5RowBuffers(bool useAbove, int bx)
        {
            PrevR = useAbove ? ArrayPool<ulong>.Shared.Rent(bx) : null;
            PrevG = useAbove ? ArrayPool<ulong>.Shared.Rent(bx) : null;
            PrevDecR = useAbove ? ArrayPool<byte>.Shared.Rent(bx * 16) : null;
            PrevDecG = useAbove ? ArrayPool<byte>.Shared.Rent(bx * 16) : null;
            CurR = useAbove ? ArrayPool<ulong>.Shared.Rent(bx) : null;
            CurG = useAbove ? ArrayPool<ulong>.Shared.Rent(bx) : null;
            CurDecR = useAbove ? ArrayPool<byte>.Shared.Rent(bx * 16) : null;
            CurDecG = useAbove ? ArrayPool<byte>.Shared.Rent(bx * 16) : null;
        }

        public void Swap()
        {
            (PrevR, CurR) = (CurR, PrevR);
            (PrevG, CurG) = (CurG, PrevG);
            (PrevDecR, CurDecR) = (CurDecR, PrevDecR);
            (PrevDecG, CurDecG) = (CurDecG, PrevDecG);
        }

        public void Dispose()
        {
            if (PrevR != null) ArrayPool<ulong>.Shared.Return(PrevR);
            if (PrevG != null) ArrayPool<ulong>.Shared.Return(PrevG);
            if (PrevDecR != null) ArrayPool<byte>.Shared.Return(PrevDecR);
            if (PrevDecG != null) ArrayPool<byte>.Shared.Return(PrevDecG);
            if (CurR != null) ArrayPool<ulong>.Shared.Return(CurR);
            if (CurG != null) ArrayPool<ulong>.Shared.Return(CurG);
            if (CurDecR != null) ArrayPool<byte>.Shared.Return(CurDecR);
            if (CurDecG != null) ArrayPool<byte>.Shared.Return(CurDecG);
        }
    }

    private struct Bc4RowBuffers : IDisposable
    {
        public ulong[]? Prev, Cur;
        public byte[]? PrevDec, CurDec;

        public Bc4RowBuffers(bool useAbove, int bx)
        {
            Prev = useAbove ? ArrayPool<ulong>.Shared.Rent(bx) : null;
            PrevDec = useAbove ? ArrayPool<byte>.Shared.Rent(bx * 16) : null;
            Cur = useAbove ? ArrayPool<ulong>.Shared.Rent(bx) : null;
            CurDec = useAbove ? ArrayPool<byte>.Shared.Rent(bx * 16) : null;
        }

        public void Swap()
        {
            (Prev, Cur) = (Cur, Prev);
            (PrevDec, CurDec) = (CurDec, PrevDec);
        }

        public void Dispose()
        {
            if (Prev != null) ArrayPool<ulong>.Shared.Return(Prev);
            if (PrevDec != null) ArrayPool<byte>.Shared.Return(PrevDec);
            if (Cur != null) ArrayPool<ulong>.Shared.Return(Cur);
            if (CurDec != null) ArrayPool<byte>.Shared.Return(CurDec);
        }
    }

    private static void EncodeBc5Band(in RgtcJob job, int band)
    {
        int yStart = (band * job.By) / job.Bands;
        int yEnd = ((band + 1) * job.By) / job.Bands;
        Span<byte> chR = stackalloc byte[16], chG = stackalloc byte[16], cand = stackalloc byte[8];
        Span<ulong> histR = stackalloc ulong[HistoryWindow], histG = stackalloc ulong[HistoryWindow];
        Span<byte> histDecR = stackalloc byte[HistoryWindow * 16], histDecG = stackalloc byte[HistoryWindow * 16];
        using var rows = new Bc5RowBuffers(job.Lambda > 0.0f && (yEnd - yStart) > 1, job.Bx);
        int histCountR = 0, histCursorR = 0, histCountG = 0, histCursorG = 0;
        bool hasLastR = false, hasLastG = false;
        ulong lastR = 0, lastG = 0;
        for (int y = yStart; y < yEnd; y++)
        {
            bool hasAbove = rows.PrevDecR != null && y > yStart;
            for (int x = 0; x < job.Bx; x++)
            {
                BcEncodingPrimitives.ExtractBlockChannel(job.SrcArr, job.Width, job.Height, x, y, 0, chR);
                BcEncodingPrimitives.ExtractBlockChannel(job.SrcArr, job.Width, job.Height, x, y, 1, chG);
                ulong blkR = EncodeChannelWithRdo(
                    chR, histR, histDecR, histCountR,
                    hasAbove, hasAbove ? rows.PrevR![x] : 0UL, hasAbove ? rows.PrevDecR.AsSpan(x * 16, 16) : ReadOnlySpan<byte>.Empty,
                    job.Lambda, job.MaxChanSse, job.EpQuantShift);
                ulong blkG = EncodeChannelWithRdo(
                    chG, histG, histDecG, histCountG,
                    hasAbove, hasAbove ? rows.PrevG![x] : 0UL, hasAbove ? rows.PrevDecG.AsSpan(x * 16, 16) : ReadOnlySpan<byte>.Empty,
                    job.Lambda, job.MaxChanSse, job.EpQuantShift);
                if (job.Lambda > 0.0f)
                {
                    RecordHistory(blkR, cand, histR, histDecR, ref histCountR, ref histCursorR, ref hasLastR, ref lastR, rows.CurR, rows.CurDecR, x);
                    RecordHistory(blkG, cand, histG, histDecG, ref histCountG, ref histCursorG, ref hasLastG, ref lastG, rows.CurG, rows.CurDecG, x);
                }
                var dst = job.Output.AsSpan((y * job.Bx + x) * 16, 16);
                BinaryPrimitives.WriteUInt64LittleEndian(dst, blkR);
                BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), blkG);
            }
            if (rows.PrevDecR != null)
                rows.Swap();
        }
    }

    public static byte[] EncodeBc4(ReadOnlySpan<byte> rgba8, int width, int height, int channel = 0, float rdoLambda = 0.0f)
    {
        if (width < 1 || height < 1 || rgba8.Length < width * height * 4)
            throw new ArgumentException("Invalid RGBA8 buffer for BC4 encoding.");
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var output = new byte[bx * by * 8];
        byte[] srcArr = ArrayPool<byte>.Shared.Rent(rgba8.Length);
        try
        {
            rgba8.CopyTo(srcArr);
            float lambda = CompressionOptions.ClampRdoLambda(rdoLambda);
            float maxChanSse = lambda * 120.0f;
            int epQuantShift = lambda >= 0.25f ? 1 : 0;
            int bands = Math.Min(by, Math.Max(1, Environment.ProcessorCount * 2));

            var job = new RgtcJob
            {
                SrcArr = srcArr, Output = output, Width = width, Height = height, Bx = bx, By = by, Bands = bands,
                Channel = channel, Lambda = lambda, MaxChanSse = maxChanSse, EpQuantShift = epQuantShift,
            };
            Parallel.For(0, bands, band => EncodeBc4Band(in job, band));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(srcArr);
        }
        return output;
    }

    private static void EncodeBc4Band(in RgtcJob job, int band)
    {
        int yStart = (band * job.By) / job.Bands;
        int yEnd = ((band + 1) * job.By) / job.Bands;
        Span<byte> ch = stackalloc byte[16], cand = stackalloc byte[8];
        Span<ulong> hist = stackalloc ulong[HistoryWindow];
        Span<byte> histDec = stackalloc byte[HistoryWindow * 16];
        using var rows = new Bc4RowBuffers(job.Lambda > 0.0f && (yEnd - yStart) > 1, job.Bx);
        int histCount = 0, histCursor = 0;
        bool hasLast = false;
        ulong lastBlk = 0;
        for (int y = yStart; y < yEnd; y++)
        {
            bool hasAbove = rows.PrevDec != null && y > yStart;
            for (int x = 0; x < job.Bx; x++)
            {
                BcEncodingPrimitives.ExtractBlockChannel(job.SrcArr, job.Width, job.Height, x, y, job.Channel, ch);
                ulong blk = EncodeChannelWithRdo(
                    ch, hist, histDec, histCount,
                    hasAbove, hasAbove ? rows.Prev![x] : 0UL, hasAbove ? rows.PrevDec.AsSpan(x * 16, 16) : ReadOnlySpan<byte>.Empty,
                    job.Lambda, job.MaxChanSse, job.EpQuantShift);
                if (job.Lambda > 0.0f)
                    RecordHistory(blk, cand, hist, histDec, ref histCount, ref histCursor, ref hasLast, ref lastBlk, rows.Cur, rows.CurDec, x);
                BinaryPrimitives.WriteUInt64LittleEndian(job.Output.AsSpan((y * job.Bx + x) * 8, 8), blk);
            }
            if (rows.PrevDec != null)
                rows.Swap();
        }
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
