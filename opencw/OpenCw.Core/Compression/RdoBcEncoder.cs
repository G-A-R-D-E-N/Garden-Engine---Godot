using System;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services.Compression;

public static class RdoBcEncoder
{
    private const int HistoryWindow = BcEncodingPrimitives.HistoryWindow;

    public static byte[] EncodeBc7(ReadOnlySpan<byte> rgba8, int width, int height, float rdoLambda = 0.0f)
    {
        if (width < 1 || height < 1 || rgba8.Length < width * height * 4)
            throw new ArgumentException("Invalid RGBA8 buffer for BC7 encoding.");
        int bx = (width + 3) >> 2, by = (height + 3) >> 2;
        var output = new byte[bx * by * 16];
        var srcArr = rgba8.ToArray();
        float lambda = CompressionOptions.ClampRdoLambda(rdoLambda);
        float maxBlockSse = lambda * 640.0f;
        int epQuantShift = lambda >= 0.45f ? 2 : lambda >= 0.15f ? 1 : 0;
        int selectorQuantRange = (int)(lambda * 96.0f);
        int bands = Math.Min(by, Math.Max(1, Environment.ProcessorCount * 2));

        Parallel.For(0, bands, band =>
        {
            int yStart = (band * by) / bands;
            int yEnd = ((band + 1) * by) / bands;
            Span<byte> block = stackalloc byte[64];
            Span<byte> candBlock = stackalloc byte[16];
            Span<ulong> histLo = stackalloc ulong[HistoryWindow];
            Span<ulong> histHi = stackalloc ulong[HistoryWindow];
            Span<byte> histDecoded = stackalloc byte[HistoryWindow * 64];
            Span<int> indices = stackalloc int[16];
            ulong[]? prevRowLo = lambda > 0.0f && (yEnd - yStart) > 1 ? new ulong[bx] : null;
            ulong[]? prevRowHi = lambda > 0.0f && (yEnd - yStart) > 1 ? new ulong[bx] : null;
            byte[]? prevRowDec = lambda > 0.0f && (yEnd - yStart) > 1 ? new byte[bx * 64] : null;
            ulong[]? curRowLo = prevRowLo != null ? new ulong[bx] : null;
            ulong[]? curRowHi = prevRowHi != null ? new ulong[bx] : null;
            byte[]? curRowDec = prevRowDec != null ? new byte[bx * 64] : null;
            int histCount = 0, histCursor = 0;
            bool hasLast = false;
            ulong lastLo = 0, lastHi = 0;

            for (int y = yStart; y < yEnd; y++)
            {
                bool hasAbove = prevRowDec != null && y > yStart;
                for (int x = 0; x < bx; x++)
                {
                    BcEncodingPrimitives.ExtractBlockRgba(srcArr, width, height, x, y, block);

                    ulong bestLo, bestHi;
                    float bestSse;
                    if (lambda > 0.0f && Bc7Mode6Encoder.TryCollapseConstant(block, maxBlockSse * 0.45f, epQuantShift, out ulong cLo, out ulong cHi))
                    {
                        bestLo = cLo;
                        bestHi = cHi;
                    }
                    else
                    {
                        Bc7Mode6Encoder.Encode(block, epQuantShift, selectorQuantRange, indices, out bestLo, out bestHi, out bestSse);

                        if (bestSse > 480.0f && BcEncodingPrimitives.IsOpaqueBlock(block))
                        {
                            if (Bc7Mode1Encoder.TryEncode(block, bestSse, out ulong m1Lo, out ulong m1Hi, out float m1Sse))
                            {
                                bestLo = m1Lo;
                                bestHi = m1Hi;
                                bestSse = m1Sse;
                            }
                        }

                        if (lambda > 0.0f)
                        {
                            float bestScore = bestSse;
                            ulong chosenLo = bestLo, chosenHi = bestHi;
                            float bonus = lambda * 480.0f;
                            int limit = Math.Min(histCount, HistoryWindow);
                            for (int h = 0; h < limit; h++)
                            {
                                float sse = BcEncodingPrimitives.BlockSseRgba(block, histDecoded.Slice(h * 64, 64));
                                if (sse <= bestSse + maxBlockSse)
                                {
                                    float score = sse - bonus;
                                    if (score < bestScore)
                                    {
                                        bestScore = score;
                                        chosenLo = histLo[h];
                                        chosenHi = histHi[h];
                                    }
                                }
                            }
                            if (hasAbove)
                            {
                                float aboveSse = BcEncodingPrimitives.BlockSseRgba(block, prevRowDec.AsSpan(x * 64, 64));
                                if (aboveSse <= bestSse + maxBlockSse)
                                {
                                    float score = aboveSse - bonus;
                                    if (score < bestScore)
                                    {
                                        bestScore = score;
                                        chosenLo = prevRowLo![x];
                                        chosenHi = prevRowHi![x];
                                    }
                                }
                            }
                            bestLo = chosenLo;
                            bestHi = chosenHi;
                        }
                    }

                    if (lambda > 0.0f)
                    {
                        bool needDecode = curRowDec != null || !hasLast || bestLo != lastLo || bestHi != lastHi;
                        if (needDecode)
                        {
                            BinaryPrimitives.WriteUInt64LittleEndian(candBlock, bestLo);
                            BinaryPrimitives.WriteUInt64LittleEndian(candBlock.Slice(8, 8), bestHi);
                            if (!hasLast || bestLo != lastLo || bestHi != lastHi)
                            {
                                histLo[histCursor] = bestLo;
                                histHi[histCursor] = bestHi;
                                BcBlockDecoder.DecodeBc7Block(candBlock, histDecoded.Slice(histCursor * 64, 64));
                                if (curRowDec != null)
                                {
                                    histDecoded.Slice(histCursor * 64, 64).CopyTo(curRowDec.AsSpan(x * 64, 64));
                                    curRowLo![x] = bestLo;
                                    curRowHi![x] = bestHi;
                                }
                                histCursor = (histCursor + 1) & (HistoryWindow - 1);
                                if (histCount < HistoryWindow) histCount++;
                                lastLo = bestLo;
                                lastHi = bestHi;
                                hasLast = true;
                            }
                            else if (curRowDec != null)
                            {
                                int prevSlot = (histCursor - 1) & (HistoryWindow - 1);
                                histDecoded.Slice(prevSlot * 64, 64).CopyTo(curRowDec.AsSpan(x * 64, 64));
                                curRowLo![x] = bestLo;
                                curRowHi![x] = bestHi;
                            }
                        }
                    }

                    var dst = output.AsSpan((y * bx + x) * 16, 16);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst, bestLo);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), bestHi);
                }

                if (prevRowDec != null)
                {
                    (prevRowLo, curRowLo) = (curRowLo, prevRowLo);
                    (prevRowHi, curRowHi) = (curRowHi, prevRowHi);
                    (prevRowDec, curRowDec) = (curRowDec, prevRowDec);
                }
            }
        });
        return output;
    }

    public static byte[] EncodeBc5(ReadOnlySpan<byte> rgba8, int width, int height, float rdoLambda = 0.0f)
        => RdoRgtcEncoder.EncodeBc5(rgba8, width, height, rdoLambda);

    public static byte[] EncodeBc4(ReadOnlySpan<byte> rgba8, int width, int height, int channel = 0, float rdoLambda = 0.0f)
        => RdoRgtcEncoder.EncodeBc4(rgba8, width, height, channel, rdoLambda);

    public static byte[] EncodeBc6hUf16(ReadOnlySpan<float> rgbFloat, int width, int height)
        => Bc6hUf16Encoder.Encode(rgbFloat, width, height);
}
