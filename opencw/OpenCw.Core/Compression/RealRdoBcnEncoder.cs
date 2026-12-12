using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace OpenCommonwealth.Services.Compression;

public static class RealRdoBcnEncoder
{
    public const int DefaultCodebookSize = 48;
    private const int MaxCodebookSize = 128;
    private const int BandBlockRows = 16;

    private static readonly int[] Bc7Weights4 =
    [
        0, 4, 9, 13, 17, 21, 26, 30,
        34, 38, 43, 47, 51, 55, 60, 64,
    ];

    private static readonly int[] Bc7Sub8 = [0, 2, 4, 6, 9, 11, 13, 15];
    private static readonly int[] RgtcSub4 = [0, 3, 5, 1];

    public static byte[] EncodePlanar(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        PlanarBcnFormat format,
        TextureCompressionPreset preset = TextureCompressionPreset.Balanced,
        int channelIndex = 0)
    {
        byte[] interleaved = format switch
        {
            PlanarBcnFormat.Bc7 => EncodeBc7(rgba, width, height, preset),
            PlanarBcnFormat.Bc5 => EncodeBc5(rgba, width, height, preset),
            PlanarBcnFormat.Bc4 => EncodeBc4(rgba, width, height, channelIndex, preset),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported planar BCn format."),
        };

        return PlanarBcnCodec.Split(interleaved, format);
    }

    public static byte[] EncodeBc7(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        TextureCompressionPreset preset = TextureCompressionPreset.Balanced)
    {
        TextureCompressionPresetSpec spec = RequireBlockCompressedSpec(preset);
        return EncodeBc7(rgba, width, height, spec.RdoQualityLevel, spec.CodebookSize);
    }

    public static byte[] EncodeBc5(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        TextureCompressionPreset preset = TextureCompressionPreset.Balanced)
    {
        TextureCompressionPresetSpec spec = RequireBlockCompressedSpec(preset);
        return EncodeBc5(rgba, width, height, spec.RdoQualityLevel, spec.CodebookSize);
    }

    public static byte[] EncodeBc4(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int channelIndex,
        TextureCompressionPreset preset = TextureCompressionPreset.Balanced)
    {
        TextureCompressionPresetSpec spec = RequireBlockCompressedSpec(preset);
        return EncodeBc4(rgba, width, height, channelIndex, spec.RdoQualityLevel, spec.CodebookSize);
    }

    private static TextureCompressionPresetSpec RequireBlockCompressedSpec(TextureCompressionPreset preset)
    {
        TextureCompressionPresetSpec spec = TextureCompressionPresets.GetSpec(preset);
        if (spec.Mode != TextureCompressionMode.BlockCompressedRdo)
            throw new ArgumentException($"Preset '{preset}' uses mode {spec.Mode}, not {TextureCompressionMode.BlockCompressedRdo}.", nameof(preset));
        return spec;
    }

    public static byte[] EncodeBc4(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int channelIndex,
        int qualityLevel,
        int codebookSize = DefaultCodebookSize)
    {
        ValidateImage(rgba, width, height);
        if (channelIndex is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(channelIndex), channelIndex, "Channel index must be in [0..3].");

        int qLevel = Math.Clamp(qualityLevel, 0, 3);
        int cbCap = Math.Clamp(codebookSize, 0, MaxCodebookSize);
        int bx = (width + 3) >> 2;
        int by = (height + 3) >> 2;
        byte[] output = new byte[bx * by * 8];
        byte[] src = ArrayPool<byte>.Shared.Rent(rgba.Length);
        try
        {
            rgba.CopyTo(src);
            int bands = (by + BandBlockRows - 1) / BandBlockRows;

            Parallel.For(0, bands, band =>
            {
                int y0 = band * BandBlockRows;
                int y1 = Math.Min(by, y0 + BandBlockRows);
                Span<byte> blk = stackalloc byte[16];
                Span<ulong> cb = stackalloc ulong[Math.Max(1, cbCap)];
                ulong[] prevRow = ArrayPool<ulong>.Shared.Rent(bx);
                ulong[] curRow = ArrayPool<ulong>.Shared.Rent(bx);
                try
                {
                    int selCount = 0;
                    int selCursor = 0;

                    for (int y = y0; y < y1; y++)
                    {
                        bool hasUp = y > y0;
                        ulong left = 0;
                        for (int x = 0; x < bx; x++)
                        {
                            BcEncodingPrimitives.ExtractBlockChannel(src, width, height, x, y, channelIndex, blk);
                            ulong enc = EncodeRgtcChannel(
                                blk,
                                qLevel,
                                cb,
                                cbCap,
                                ref selCount,
                                ref selCursor,
                                x > 0,
                                left,
                                hasUp,
                                prevRow[x]);
                            left = enc;
                            curRow[x] = enc;
                            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan((y * bx + x) * 8, 8), enc);
                        }

                        (prevRow, curRow) = (curRow, prevRow);
                    }
                }
                finally
                {
                    ArrayPool<ulong>.Shared.Return(prevRow);
                    ArrayPool<ulong>.Shared.Return(curRow);
                }
            });
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(src);
        }

        return output;
    }

    public static byte[] EncodeBc5(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int qualityLevel,
        int codebookSize = DefaultCodebookSize)
    {
        ValidateImage(rgba, width, height);

        int qLevel = Math.Clamp(qualityLevel, 0, 3);
        int cbCap = Math.Clamp(codebookSize, 0, MaxCodebookSize);
        int bx = (width + 3) >> 2;
        int by = (height + 3) >> 2;
        byte[] output = new byte[bx * by * 16];
        byte[] src = ArrayPool<byte>.Shared.Rent(rgba.Length);
        try
        {
            rgba.CopyTo(src);
            int bands = (by + BandBlockRows - 1) / BandBlockRows;

            Parallel.For(0, bands, band =>
            {
                int y0 = band * BandBlockRows;
                int y1 = Math.Min(by, y0 + BandBlockRows);
                Span<byte> bR = stackalloc byte[16];
                Span<byte> bG = stackalloc byte[16];
                Span<ulong> cbR = stackalloc ulong[Math.Max(1, cbCap)];
                Span<ulong> cbG = stackalloc ulong[Math.Max(1, cbCap)];
                ulong[] prevR = ArrayPool<ulong>.Shared.Rent(bx);
                ulong[] prevG = ArrayPool<ulong>.Shared.Rent(bx);
                ulong[] curR = ArrayPool<ulong>.Shared.Rent(bx);
                ulong[] curG = ArrayPool<ulong>.Shared.Rent(bx);
                try
                {
                    int scR = 0;
                    int curIdxR = 0;
                    int scG = 0;
                    int curIdxG = 0;

                    for (int y = y0; y < y1; y++)
                    {
                        bool hasUp = y > y0;
                        ulong leftR = 0;
                        ulong leftG = 0;
                        for (int x = 0; x < bx; x++)
                        {
                            BcEncodingPrimitives.ExtractBlockChannel(src, width, height, x, y, 0, bR);
                            BcEncodingPrimitives.ExtractBlockChannel(src, width, height, x, y, 1, bG);
                            ulong eR = EncodeRgtcChannel(bR, qLevel, cbR, cbCap, ref scR, ref curIdxR, x > 0, leftR, hasUp, prevR[x]);
                            ulong eG = EncodeRgtcChannel(bG, qLevel, cbG, cbCap, ref scG, ref curIdxG, x > 0, leftG, hasUp, prevG[x]);
                            leftR = eR;
                            leftG = eG;
                            curR[x] = eR;
                            curG[x] = eG;
                            Span<byte> dst = output.AsSpan((y * bx + x) * 16, 16);
                            BinaryPrimitives.WriteUInt64LittleEndian(dst, eR);
                            BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), eG);
                        }

                        (prevR, curR) = (curR, prevR);
                        (prevG, curG) = (curG, prevG);
                    }
                }
                finally
                {
                    ArrayPool<ulong>.Shared.Return(prevR);
                    ArrayPool<ulong>.Shared.Return(prevG);
                    ArrayPool<ulong>.Shared.Return(curR);
                    ArrayPool<ulong>.Shared.Return(curG);
                }
            });
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(src);
        }

        return output;
    }

    public static byte[] EncodeBc7(
        ReadOnlySpan<byte> rgba,
        int width,
        int height,
        int qualityLevel,
        int codebookSize = DefaultCodebookSize)
    {
        ValidateImage(rgba, width, height);

        int qLevel = Math.Clamp(qualityLevel, 0, 3);
        if (qLevel == 0)
            return RdoBcEncoder.EncodeBc7(rgba, width, height, 0.0f);

        int cbCap = Math.Clamp(codebookSize, 0, MaxCodebookSize);
        int epQuantShift = qLevel switch { 1 => 1, 2 => 2, _ => 3 };
        float flatSse = qLevel switch { 1 => 480f, 2 => 1200f, _ => 2600f };
        int copySse = qLevel switch { 1 => 700, 2 => 1700, _ => 3800 };
        int selSse = qLevel switch { 1 => 620, 2 => 1550, _ => 3400 };
        int sub8Sse = qLevel switch { 1 => 320, 2 => 850, _ => 1800 };
        int selRange = qLevel switch { 1 => 40, 2 => 80, _ => 120 };

        int bx = (width + 3) >> 2;
        int by = (height + 3) >> 2;
        byte[] output = new byte[bx * by * 16];
        byte[] src = ArrayPool<byte>.Shared.Rent(rgba.Length);
        try
        {
            rgba.CopyTo(src);
            int bands = (by + BandBlockRows - 1) / BandBlockRows;

            var job = new Bc7RdoJob
            {
                Src = src, Output = output, Width = width, Height = height, Bx = bx, By = by,
                CbCap = cbCap, EpQuantShift = epQuantShift, FlatSse = flatSse, CopySse = copySse,
                SelSse = selSse, Sub8Sse = sub8Sse, SelRange = selRange,
            };
            Parallel.For(0, bands, band => EncodeBc7Band(in job, band));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(src);
        }

        return output;
    }

    private readonly struct Bc7RdoJob
    {
        public byte[] Src { get; init; }
        public byte[] Output { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public int Bx { get; init; }
        public int By { get; init; }
        public int CbCap { get; init; }
        public int EpQuantShift { get; init; }
        public int CopySse { get; init; }
        public int SelSse { get; init; }
        public int Sub8Sse { get; init; }
        public int SelRange { get; init; }
        public float FlatSse { get; init; }
    }

    private ref struct Bc7BandCtx
    {
        public Span<byte> Blk, CandRaw, Dec;
        public Span<int> Indices, PalRgba;
        public Span<ulong> SelCbHi;
        public int SelCount;
    }

    private static void EncodeBc7Band(in Bc7RdoJob job, int band)
    {
        int y0 = band * BandBlockRows;
        int y1 = Math.Min(job.By, y0 + BandBlockRows);
        var ctx = new Bc7BandCtx
        {
            Blk = stackalloc byte[64],
            CandRaw = stackalloc byte[16],
            Dec = stackalloc byte[64],
            Indices = stackalloc int[16],
            PalRgba = stackalloc int[64],
            SelCbHi = stackalloc ulong[Math.Max(1, job.CbCap)],
        };
        ulong[] prevLo = ArrayPool<ulong>.Shared.Rent(job.Bx);
        ulong[] prevHi = ArrayPool<ulong>.Shared.Rent(job.Bx);
        ulong[] curLo = ArrayPool<ulong>.Shared.Rent(job.Bx);
        ulong[] curHi = ArrayPool<ulong>.Shared.Rent(job.Bx);
        try
        {
            int selCur = 0;
            for (int y = y0; y < y1; y++)
            {
                bool hasUp = y > y0;
                ulong leftLo = 0, leftHi = 0;
                for (int x = 0; x < job.Bx; x++)
                {
                    BcEncodingPrimitives.ExtractBlockRgba(job.Src, job.Width, job.Height, x, y, ctx.Blk);
                    EncodeBc7Block(in job, ref ctx, x > 0 ? (leftLo, leftHi) : null, hasUp ? (prevLo[x], prevHi[x]) : null,
                        out ulong bestLo, out ulong bestHi);
                    if (job.CbCap > 0)
                    {
                        ctx.SelCbHi[selCur] = bestHi;
                        selCur++;
                        if (selCur >= job.CbCap) selCur = 0;
                        if (ctx.SelCount < job.CbCap) ctx.SelCount++;
                    }
                    leftLo = bestLo;
                    leftHi = bestHi;
                    curLo[x] = bestLo;
                    curHi[x] = bestHi;
                    Span<byte> dst = job.Output.AsSpan((y * job.Bx + x) * 16, 16);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst, bestLo);
                    BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8, 8), bestHi);
                }
                (prevLo, curLo) = (curLo, prevLo);
                (prevHi, curHi) = (curHi, prevHi);
            }
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(prevLo);
            ArrayPool<ulong>.Shared.Return(prevHi);
            ArrayPool<ulong>.Shared.Return(curLo);
            ArrayPool<ulong>.Shared.Return(curHi);
        }
    }

    private static void EncodeBc7Block(
        in Bc7RdoJob job, ref Bc7BandCtx ctx, (ulong Lo, ulong Hi)? left, (ulong Lo, ulong Hi)? up,
        out ulong bestLo, out ulong bestHi)
    {
        if (Bc7Mode6Encoder.TryCollapseConstant(ctx.Blk, job.FlatSse, job.EpQuantShift, out ulong cLo, out ulong cHi))
        {
            bestLo = cLo;
            bestHi = cHi;
            return;
        }
        Bc7Mode6Encoder.Encode(ctx.Blk, job.EpQuantShift, job.SelRange, ctx.Indices, out bestLo, out bestHi, out float baseSseF);
        int baseSse = (int)baseSseF;
        int copyThresh = baseSse + job.CopySse;
        if (left is { } l && MatchesCandidateBc7(ref ctx, l.Lo, l.Hi, copyThresh))
        {
            bestLo = l.Lo;
            bestHi = l.Hi;
            return;
        }
        if (up is { } u && MatchesCandidateBc7(ref ctx, u.Lo, u.Hi, copyThresh))
        {
            bestLo = u.Lo;
            bestHi = u.Hi;
            return;
        }
        BuildMode6Palette(bestLo, bestHi, ctx.PalRgba);
        ulong pbitMask = bestHi & 1UL;
        if (TryMatchSelectorCodebook(in job, ref ctx, pbitMask, baseSse + job.SelSse, out ulong matchedHi))
        {
            bestHi = matchedHi;
            return;
        }
        ulong sub8Hi = QuantizeMode6Selectors8(ctx.Blk, ctx.PalRgba, pbitMask, out int sub8Err);
        if (sub8Err <= baseSse + job.Sub8Sse)
            bestHi = sub8Hi;
    }

    private static bool MatchesCandidateBc7(ref Bc7BandCtx ctx, ulong lo, ulong hi, int copyThresh)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(ctx.CandRaw, lo);
        BinaryPrimitives.WriteUInt64LittleEndian(ctx.CandRaw.Slice(8, 8), hi);
        BcBlockDecoder.DecodeBc7Block(ctx.CandRaw, ctx.Dec);
        return BlockSseRgbaInt(ctx.Blk, ctx.Dec, copyThresh) <= copyThresh;
    }

    private static bool TryMatchSelectorCodebook(in Bc7RdoJob job, ref Bc7BandCtx ctx, ulong pbitMask, int thresh, out ulong matchedHi)
    {
        int limit = Math.Min(ctx.SelCount, job.CbCap);
        for (int c = 0; c < limit; c++)
        {
            ulong candHi = pbitMask | (ctx.SelCbHi[c] & ~1UL);
            if (EvalMode6Selectors(ctx.Blk, ctx.PalRgba, candHi, thresh) <= thresh)
            {
                matchedHi = candHi;
                return true;
            }
        }
        matchedHi = 0;
        return false;
    }

    private static void ValidateImage(ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive.");
        if (height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive.");
        long required = (long)width * height * 4L;
        if (rgba.Length < required)
            throw new ArgumentException($"RGBA buffer length {rgba.Length} is smaller than required {required}.", nameof(rgba));
    }

    private static ulong EncodeRgtcChannel(
        ReadOnlySpan<byte> pixels,
        int qLevel,
        Span<ulong> selCodebook,
        int cbCap,
        ref int selCount,
        ref int selCursor,
        bool hasLeft,
        ulong leftBlk,
        bool hasUp,
        ulong upBlk)
    {
        int epStep = qLevel switch { 0 => 1, 1 => 2, 2 => 4, _ => 8 };
        int flatSse = qLevel switch { 0 => 0, 1 => 180, 2 => 520, _ => 1100 };
        int copySse = qLevel switch { 0 => 0, 1 => 300, 2 => 850, _ => 1800 };
        int selSse = qLevel switch { 0 => 0, 1 => 260, 2 => 750, _ => 1650 };
        int sub4Sse = qLevel switch { 0 => 0, 1 => 160, 2 => 480, _ => 1100 };

        int minV = 255;
        int maxV = 0;
        int sumV = 0;
        for (int i = 0; i < 16; i++)
        {
            int v = pixels[i];
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
            sumV += v;
        }

        if (qLevel > 0)
        {
            int mean = (sumV + 8) >> 4;
            if (epStep > 1)
                mean = Math.Clamp(((mean + (epStep >> 1)) / epStep) * epStep, 0, 255);
            int sse = 0;
            for (int i = 0; i < 16; i++)
            {
                int d = pixels[i] - mean;
                sse += d * d;
            }

            if (sse <= flatSse)
                return (ulong)(byte)mean | ((ulong)(byte)mean << 8);
        }

        int qMax = maxV;
        int qMin = minV;
        if (epStep > 1)
        {
            qMax = Math.Clamp(((maxV + (epStep >> 1)) / epStep) * epStep, 0, 255);
            qMin = Math.Clamp(((minV + (epStep >> 1)) / epStep) * epStep, 0, 255);
            if (qMax < qMin) (qMax, qMin) = (qMin, qMax);
        }

        Span<int> pal = stackalloc int[8];
        pal[0] = qMax;
        pal[1] = qMin;
        for (int k = 1; k <= 6; k++)
            pal[k + 1] = ((7 - k) * qMax + k * qMin + 3) / 7;

        ulong baseBlk = PackRgtc8WithPal(pixels, (byte)qMax, (byte)qMin, pal, out int baseSse);
        if (qLevel == 0)
            return baseBlk;

        Span<byte> dec = stackalloc byte[16];
        int copyThresh = baseSse + copySse;
        if (hasLeft)
        {
            DecodeRgtcU64(leftBlk, dec);
            if (Sse16Int(pixels, dec, copyThresh) <= copyThresh)
                return leftBlk;
        }

        if (hasUp)
        {
            DecodeRgtcU64(upBlk, dec);
            if (Sse16Int(pixels, dec, copyThresh) <= copyThresh)
                return upBlk;
        }

        ulong bestBlk = baseBlk;
        int thresh = baseSse + selSse;
        ulong epMask = (ulong)(byte)qMax | ((ulong)(byte)qMin << 8);
        bool matched = false;
        if (cbCap > 0 && selCount > 0)
        {
            int limit = Math.Min(selCount, cbCap);
            for (int c = 0; c < limit; c++)
            {
                ulong selBits = selCodebook[c];
                if (EvalRgtcSelectors(pixels, pal, selBits, thresh) <= thresh)
                {
                    bestBlk = epMask | selBits;
                    matched = true;
                    break;
                }
            }
        }

        if (!matched)
        {
            ulong sub4Blk = PackRgtc4Subset(pixels, (byte)qMax, (byte)qMin, pal, out int sub4Err);
            if (sub4Err <= baseSse + sub4Sse)
                bestBlk = sub4Blk;
        }

        if (cbCap > 0)
        {
            selCodebook[selCursor] = bestBlk & 0xFFFFFFFFFFFF0000UL;
            selCursor++;
            if (selCursor >= cbCap) selCursor = 0;
            if (selCount < cbCap) selCount++;
        }

        return bestBlk;
    }

    private static int EvalRgtcSelectors(ReadOnlySpan<byte> px, ReadOnlySpan<int> pal, ulong selBits, int abortThresh)
    {
        int sse = 0;
        ulong s = selBits >> 16;
        for (int i = 0; i < 16; i++)
        {
            int idx = (int)(s & 7UL);
            s >>= 3;
            int d = px[i] - pal[idx];
            sse += d * d;
            if (sse > abortThresh) return sse;
        }

        return sse;
    }

    private static ulong PackRgtc8WithPal(ReadOnlySpan<byte> px, byte e0, byte e1, ReadOnlySpan<int> pal, out int sse)
    {
        if (e0 == e1)
        {
            sse = 0;
            for (int i = 0; i < 16; i++)
            {
                int d = px[i] - e0;
                sse += d * d;
            }

            return (ulong)e0 | ((ulong)e1 << 8);
        }

        ulong bits = (ulong)e0 | ((ulong)e1 << 8);
        sse = 0;
        for (int i = 0; i < 16; i++)
        {
            int v = px[i];
            int bestIdx = 0;
            int bestD = Math.Abs(v - pal[0]);
            for (int k = 1; k < 8; k++)
            {
                int d = Math.Abs(v - pal[k]);
                if (d < bestD)
                {
                    bestD = d;
                    bestIdx = k;
                }
            }

            sse += bestD * bestD;
            bits |= ((ulong)bestIdx) << (16 + i * 3);
        }

        return bits;
    }

    private static ulong PackRgtc4Subset(ReadOnlySpan<byte> px, byte e0, byte e1, ReadOnlySpan<int> pal, out int sse)
    {
        ulong bits = (ulong)e0 | ((ulong)e1 << 8);
        sse = 0;
        for (int i = 0; i < 16; i++)
        {
            int v = px[i];
            int bestIdx = 0;
            int bestD = Math.Abs(v - pal[0]);
            for (int j = 1; j < 4; j++)
            {
                int k = RgtcSub4[j];
                int d = Math.Abs(v - pal[k]);
                if (d < bestD)
                {
                    bestD = d;
                    bestIdx = k;
                }
            }

            sse += bestD * bestD;
            bits |= ((ulong)bestIdx) << (16 + i * 3);
        }

        return bits;
    }

    private static void DecodeRgtcU64(ulong blk, Span<byte> dst)
    {
        Span<byte> raw = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(raw, blk);
        BcBlockDecoder.DecodeRgtcBlock(raw, dst);
    }

    private static int Sse16Int(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int abortThresh)
    {
        int sse = 0;
        for (int i = 0; i < 16; i++)
        {
            int d = a[i] - b[i];
            sse += d * d;
            if (sse > abortThresh) return sse;
        }

        return sse;
    }

    private static int BlockSseRgbaInt(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int abortThresh)
    {
        int sse = 0;
        for (int i = 0; i < 64; i += 4)
        {
            int dr = a[i] - b[i];
            int dg = a[i + 1] - b[i + 1];
            int db = a[i + 2] - b[i + 2];
            int da = a[i + 3] - b[i + 3];
            sse += dr * dr + dg * dg + db * db + da * da;
            if (sse > abortThresh) return sse;
        }

        return sse;
    }

    private static void BuildMode6Palette(ulong lo, ulong hi, Span<int> palRgba)
    {
        int p0 = (int)((lo >> 63) & 1UL);
        int p1 = (int)(hi & 1UL);
        int r0 = (((int)((lo >> 7) & 0x7FUL)) << 1) | p0;
        int r1 = (((int)((lo >> 14) & 0x7FUL)) << 1) | p1;
        int g0 = (((int)((lo >> 21) & 0x7FUL)) << 1) | p0;
        int g1 = (((int)((lo >> 28) & 0x7FUL)) << 1) | p1;
        int b0 = (((int)((lo >> 35) & 0x7FUL)) << 1) | p0;
        int b1 = (((int)((lo >> 42) & 0x7FUL)) << 1) | p1;
        int a0 = (((int)((lo >> 49) & 0x7FUL)) << 1) | p0;
        int a1 = (((int)((lo >> 56) & 0x7FUL)) << 1) | p1;

        for (int k = 0; k < 16; k++)
        {
            int w = Bc7Weights4[k];
            int iw = 64 - w;
            int o = k << 2;
            palRgba[o] = (iw * r0 + w * r1 + 32) >> 6;
            palRgba[o + 1] = (iw * g0 + w * g1 + 32) >> 6;
            palRgba[o + 2] = (iw * b0 + w * b1 + 32) >> 6;
            palRgba[o + 3] = (iw * a0 + w * a1 + 32) >> 6;
        }
    }

    private static int EvalMode6Selectors(ReadOnlySpan<byte> blk, ReadOnlySpan<int> palRgba, ulong candHi, int abortThresh)
    {
        ulong s = candHi >> 1;
        int idx0 = (int)(s & 7UL);
        s >>= 3;
        int o0 = idx0 << 2;
        int dr = blk[0] - palRgba[o0];
        int dg = blk[1] - palRgba[o0 + 1];
        int db = blk[2] - palRgba[o0 + 2];
        int da = blk[3] - palRgba[o0 + 3];
        int sse = dr * dr + dg * dg + db * db + da * da;
        if (sse > abortThresh) return sse;

        for (int i = 1; i < 16; i++)
        {
            int idx = (int)(s & 15UL);
            s >>= 4;
            int po = idx << 2;
            int bo = i << 2;
            dr = blk[bo] - palRgba[po];
            dg = blk[bo + 1] - palRgba[po + 1];
            db = blk[bo + 2] - palRgba[po + 2];
            da = blk[bo + 3] - palRgba[po + 3];
            sse += dr * dr + dg * dg + db * db + da * da;
            if (sse > abortThresh) return sse;
        }

        return sse;
    }

    private static ulong QuantizeMode6Selectors8(ReadOnlySpan<byte> blk, ReadOnlySpan<int> palRgba, ulong pbitMask, out int sse)
    {
        ulong hi = pbitMask;
        sse = 0;
        for (int i = 0; i < 16; i++)
        {
            int bo = i << 2;
            int r = blk[bo];
            int g = blk[bo + 1];
            int b = blk[bo + 2];
            int a = blk[bo + 3];
            int count = i == 0 ? 4 : 8;
            int bestIdx = 0;
            int bestErr = int.MaxValue;
            for (int j = 0; j < count; j++)
            {
                int k = Bc7Sub8[j];
                int po = k << 2;
                int dr = r - palRgba[po];
                int dg = g - palRgba[po + 1];
                int db = b - palRgba[po + 2];
                int da = a - palRgba[po + 3];
                int err = dr * dr + dg * dg + db * db + da * da;
                if (err < bestErr)
                {
                    bestErr = err;
                    bestIdx = k;
                }
            }

            sse += bestErr;
            if (i == 0)
                hi |= ((ulong)bestIdx) << 1;
            else
                hi |= ((ulong)bestIdx) << (4 + (i - 1) * 4);
        }

        return hi;
    }
}
