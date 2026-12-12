using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services.Compression;

public static class RdoBcEncoder
{
    private const int HistoryWindow = BcEncodingPrimitives.HistoryWindow;

    public static byte[] EncodeBc7(ReadOnlySpan<byte> rgba8, int width, int height, float rdoLambda = 0.0f, int maxBands = 0)
    {
        if (width < 1 || height < 1 || rgba8.Length < width * height * 4)
            throw new ArgumentException("Invalid RGBA8 buffer for BC7 encoding.");
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var output = new byte[bx * by * 16];
        byte[] srcArr = ArrayPool<byte>.Shared.Rent(rgba8.Length);
        try
        {
            rgba8.CopyTo(srcArr);
            float lambda = CompressionOptions.ClampRdoLambda(rdoLambda);
            float maxBlockSse = lambda * 640.0f;
            int epQuantShift = lambda >= 0.45f ? 2 : lambda >= 0.15f ? 1 : 0;
            int selectorQuantRange = (int)(lambda * 96.0f);
            int bandCap = maxBands > 0 ? maxBands : Math.Max(1, Environment.ProcessorCount * 2);
            int bands = Math.Min(by, bandCap);

            var job = new Bc7Job
            {
                SrcArr = srcArr, Output = output, Width = width, Height = height, Bx = bx, By = by, Bands = bands,
                Lambda = lambda, MaxBlockSse = maxBlockSse, EpQuantShift = epQuantShift, SelectorQuantRange = selectorQuantRange,
            };
            if (bands == 1)
                EncodeBand(in job, 0);
            else
                Parallel.For(0, bands, band => EncodeBand(in job, band));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(srcArr);
        }
        return output;
    }

    private readonly struct Bc7Job
    {
        public byte[] SrcArr { get; init; }
        public byte[] Output { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Bx { get; init; }
        public int By { get; init; }
        public int Bands { get; init; }
        public int EpQuantShift { get; init; }
        public int SelectorQuantRange { get; init; }
        public float Lambda { get; init; }
        public float MaxBlockSse { get; init; }
    }

    private ref struct Bc7BandState
    {
        public Span<byte> Block, CandBlock, HistDecoded;
        public Span<ulong> HistLo, HistHi;
        public Span<int> Indices;
        public ulong[]? PrevRowLo, PrevRowHi, CurRowLo, CurRowHi;
        public byte[]? PrevRowDec, CurRowDec;
        public int HistCount, HistCursor;
        public bool HasLast;
        public ulong LastLo, LastHi;

        public void SwapRows()
        {
            (PrevRowLo, CurRowLo) = (CurRowLo, PrevRowLo);
            (PrevRowHi, CurRowHi) = (CurRowHi, PrevRowHi);
            (PrevRowDec, CurRowDec) = (CurRowDec, PrevRowDec);
        }

        public void ReturnRowBuffers()
        {
            if (PrevRowLo != null) ArrayPool<ulong>.Shared.Return(PrevRowLo);
            if (PrevRowHi != null) ArrayPool<ulong>.Shared.Return(PrevRowHi);
            if (PrevRowDec != null) ArrayPool<byte>.Shared.Return(PrevRowDec);
            if (CurRowLo != null) ArrayPool<ulong>.Shared.Return(CurRowLo);
            if (CurRowHi != null) ArrayPool<ulong>.Shared.Return(CurRowHi);
            if (CurRowDec != null) ArrayPool<byte>.Shared.Return(CurRowDec);
        }
    }

    private static void EncodeBand(in Bc7Job job, int band)
    {
        int yStart = (band * job.By) / job.Bands;
        int yEnd = ((band + 1) * job.By) / job.Bands;
        bool useAbove = job.Lambda > 0.0f && (yEnd - yStart) > 1;
        var st = new Bc7BandState
        {
            Block = stackalloc byte[64],
            CandBlock = stackalloc byte[16],
            HistLo = stackalloc ulong[HistoryWindow],
            HistHi = stackalloc ulong[HistoryWindow],
            HistDecoded = stackalloc byte[HistoryWindow * 64],
            Indices = stackalloc int[16],
            PrevRowLo = useAbove ? ArrayPool<ulong>.Shared.Rent(job.Bx) : null,
            PrevRowHi = useAbove ? ArrayPool<ulong>.Shared.Rent(job.Bx) : null,
            PrevRowDec = useAbove ? ArrayPool<byte>.Shared.Rent(job.Bx * 64) : null,
            CurRowLo = useAbove ? ArrayPool<ulong>.Shared.Rent(job.Bx) : null,
            CurRowHi = useAbove ? ArrayPool<ulong>.Shared.Rent(job.Bx) : null,
            CurRowDec = useAbove ? ArrayPool<byte>.Shared.Rent(job.Bx * 64) : null,
        };
        try
        {
            for (int y = yStart; y < yEnd; y++)
            {
                bool hasAbove = st.PrevRowDec != null && y > yStart;
                for (int x = 0; x < job.Bx; x++)
                {
                    BcEncodingPrimitives.ExtractBlockRgba(job.SrcArr, job.Width, job.Height, x, y, st.Block);
                    EncodeBlock(in job, ref st, hasAbove, x, out ulong bestLo, out ulong bestHi);
                    if (job.Lambda > 0.0f)
                        RecordHistory(ref st, bestLo, bestHi, x);
                    var dst = job.Output.AsSpan((y * job.Bx + x) * 16, 16);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst, bestLo);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), bestHi);
                }
                if (st.PrevRowDec != null)
                    st.SwapRows();
            }
        }
        finally
        {
            st.ReturnRowBuffers();
        }
    }

    private static void EncodeBlock(in Bc7Job job, ref Bc7BandState st, bool hasAbove, int x, out ulong bestLo, out ulong bestHi)
    {
        if (job.Lambda > 0.0f && Bc7Mode6Encoder.TryCollapseConstant(st.Block, job.MaxBlockSse * 0.45f, job.EpQuantShift, out ulong cLo, out ulong cHi))
        {
            bestLo = cLo;
            bestHi = cHi;
            return;
        }
        Bc7Mode6Encoder.Encode(st.Block, job.EpQuantShift, job.SelectorQuantRange, st.Indices, out bestLo, out bestHi, out float bestSse);
        if (bestSse > 480.0f && BcEncodingPrimitives.IsOpaqueBlock(st.Block) &&
            Bc7Mode1Encoder.TryEncode(st.Block, bestSse, out ulong m1Lo, out ulong m1Hi, out float m1Sse))
        {
            bestLo = m1Lo;
            bestHi = m1Hi;
            bestSse = m1Sse;
        }
        if (job.Lambda > 0.0f)
            SelectHistoryCandidate(in job, ref st, bestSse, hasAbove, x, ref bestLo, ref bestHi);
    }

    private static void SelectHistoryCandidate(in Bc7Job job, ref Bc7BandState st, float bestSse, bool hasAbove, int x,
                                               ref ulong bestLo, ref ulong bestHi)
    {
        float bestScore = bestSse;
        ulong chosenLo = bestLo, chosenHi = bestHi;
        float bonus = job.Lambda * 480.0f;
        float ceiling = bestSse + job.MaxBlockSse;
        int limit = Math.Min(st.HistCount, HistoryWindow);
        for (int h = 0; h < limit; h++)
        {
            float sse = BcEncodingPrimitives.BlockSseRgba(st.Block, st.HistDecoded.Slice(h * 64, 64));
            if (sse > ceiling) continue;
            float score = sse - bonus;
            if (score < bestScore)
            {
                bestScore = score;
                chosenLo = st.HistLo[h];
                chosenHi = st.HistHi[h];
            }
        }
        if (hasAbove)
        {
            float aboveSse = BcEncodingPrimitives.BlockSseRgba(st.Block, st.PrevRowDec.AsSpan(x * 64, 64));
            if (aboveSse <= ceiling && aboveSse - bonus < bestScore)
            {
                chosenLo = st.PrevRowLo![x];
                chosenHi = st.PrevRowHi![x];
            }
        }
        bestLo = chosenLo;
        bestHi = chosenHi;
    }

    private static void RecordHistory(ref Bc7BandState st, ulong bestLo, ulong bestHi, int x)
    {
        bool isNew = !st.HasLast || bestLo != st.LastLo || bestHi != st.LastHi;
        if (!isNew && st.CurRowDec == null) return;
        BinaryPrimitives.WriteUInt64LittleEndian(st.CandBlock, bestLo);
        BinaryPrimitives.WriteUInt64LittleEndian(st.CandBlock.Slice(8, 8), bestHi);
        if (isNew)
        {
            st.HistLo[st.HistCursor] = bestLo;
            st.HistHi[st.HistCursor] = bestHi;
            BcBlockDecoder.DecodeBc7Block(st.CandBlock, st.HistDecoded.Slice(st.HistCursor * 64, 64));
            if (st.CurRowDec != null)
            {
                st.HistDecoded.Slice(st.HistCursor * 64, 64).CopyTo(st.CurRowDec.AsSpan(x * 64, 64));
                st.CurRowLo![x] = bestLo;
                st.CurRowHi![x] = bestHi;
            }
            st.HistCursor = (st.HistCursor + 1) & (HistoryWindow - 1);
            if (st.HistCount < HistoryWindow) st.HistCount++;
            st.LastLo = bestLo;
            st.LastHi = bestHi;
            st.HasLast = true;
            return;
        }
        int prevSlot = (st.HistCursor - 1) & (HistoryWindow - 1);
        st.HistDecoded.Slice(prevSlot * 64, 64).CopyTo(st.CurRowDec.AsSpan(x * 64, 64));
        st.CurRowLo![x] = bestLo;
        st.CurRowHi![x] = bestHi;
    }

    public static byte[] EncodeBc5(ReadOnlySpan<byte> rgba8, int width, int height, float rdoLambda = 0.0f)
        => RdoRgtcEncoder.EncodeBc5(rgba8, width, height, rdoLambda);

    public static byte[] EncodeBc4(ReadOnlySpan<byte> rgba8, int width, int height, int channel = 0, float rdoLambda = 0.0f)
        => RdoRgtcEncoder.EncodeBc4(rgba8, width, height, channel, rdoLambda);

    public static byte[] EncodeBc6hUf16(ReadOnlySpan<float> rgbFloat, int width, int height)
        => Bc6hUf16Encoder.Encode(rgbFloat, width, height);
}
