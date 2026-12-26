using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace OpenCommonwealth.Services.Compression;

public enum Gnmp2QualityTier : ushort { Compact = 1, Hero = 2 }

public enum Gnmp2PayloadCompression : byte { None = 0, Zstd = 1, Brotli = 2 }

public sealed record Gnmp2TierProfile(Gnmp2QualityTier Tier, float LatentStepCoarse, float LatentStepMid, float LatentStepDetail, float DetailDeadzone, float[] ResidualTau, float[] ResidualStep, int TttSteps);

public readonly record struct Gnmp2ContainerHeader(ushort Version, Gnmp2QualityTier Tier, int Width, int Height, byte Channels, Gnmp2PayloadCompression Compression, ushort CoarseWidth, ushort CoarseHeight, byte CoarseChannels, byte MidChannels, byte DetailChannels, ushort ConstMask, float StepCoarse, float StepMid, float StepDetail, int LatentPayloadBytes, int BitplanePayloadBytes, int ValuesPayloadBytes, uint PayloadCrc32);

public readonly record struct Gnmp2EncodeResult(byte[] Blob, Gnmp2ContainerHeader Header, double LatentBpp, double ResidualBpp, double TotalBpp, double NonzeroFraction);

public readonly record struct Gnmp2DecodedPayload(Gnmp2ContainerHeader Header, float[] CoarseLatents, float[] MidLatents, float[] DetailLatents, float[] ResidualChw, float[] ResidualTau, float[] ResidualStep, float[] ConstValues);

public readonly record struct Gmw2LayerDescriptor(uint OutChannels, uint InChannels, uint KernelHeight, uint KernelWidth, int WeightOffsetFp16, int BiasOffsetFp16);

public readonly record struct Gmw2WeightsData(uint Version, uint HiddenChannels, Gmw2LayerDescriptor[] Layers, ushort[] PackedFp16);

public readonly record struct Gnmp2TileRect(int DstX, int DstY, int DstWidth, int DstHeight, int SrcX, int SrcY, int SrcWidth, int SrcHeight, int CropX, int CropY);

public readonly record struct Gnmp2BatchSummary(int FilesVerified, int FilesFailed, long TotalBytes, double AverageBpp);

public readonly record struct Gnmp2LatentChannels(int Coarse, int Mid, int Detail);

public readonly record struct Gnmp2PackOptions(Gnmp2PayloadCompression CompressionMode = Gnmp2PayloadCompression.Brotli, Func<byte[], byte[]>? CustomCompressor = null)
{
    public static readonly Gnmp2PackOptions Default = new(Gnmp2PayloadCompression.Brotli, null);
}

public readonly ref struct Gnmp2PackInput
{
    public int Width { get; init; }
    public int Height { get; init; }
    public Gnmp2LatentChannels Channels { get; init; }
    public ReadOnlySpan<float> CoarseChw { get; init; }
    public ReadOnlySpan<float> MidChw { get; init; }
    public ReadOnlySpan<float> DetailChw { get; init; }
    public ReadOnlySpan<float> NeuralBaseChw { get; init; }
    public ReadOnlySpan<float> TargetPbrChw { get; init; }
    public Gnmp2TierProfile Profile { get; init; }
}

public static class Gmw2WeightsReader
{
    public const uint ExpectedVersion = 2u;
    public const int ExpectedLayerCount = 6;
    private static readonly byte[] Magic = [(byte)'G', (byte)'M', (byte)'W', (byte)'2'];

    public static Gmw2WeightsData Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
            throw new InvalidDataException("GMW2 buffer is smaller than the 12-byte header.");
        if (!data[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid GMW2 magic header.");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        uint layerCount = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(8, 4));
        if (version != ExpectedVersion || layerCount != ExpectedLayerCount)
            throw new InvalidDataException($"Unsupported GMW2 header (version={version}, layers={layerCount}).");

        var layers = new Gmw2LayerDescriptor[ExpectedLayerCount];
        var packed = new List<ushort>();
        int offset = 12;
        for (int i = 0; i < ExpectedLayerCount; i++)
        {
            if (offset + 16 > data.Length)
                throw new InvalidDataException("Truncated GMW2 layer descriptor.");
            uint outCh = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            uint inCh = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            uint kh = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 8, 4));
            uint kw = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 12, 4));
            offset += 16;

            long weightElemsLong = (long)outCh * inCh * kh * kw;
            long biasElemsLong = outCh;
            long totalBytesLong = (weightElemsLong + biasElemsLong) * 2L;
            if (weightElemsLong <= 0 || totalBytesLong > data.Length - offset)
                throw new InvalidDataException("Truncated GMW2 FP16 weight payload.");

            int weightElems = (int)weightElemsLong;
            int biasElems = (int)biasElemsLong;
            int weightOff = packed.Count;
            for (int w = 0; w < weightElems; w++)
            {
                packed.Add(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)));
                offset += 2;
            }
            int biasOff = packed.Count;
            for (int b = 0; b < biasElems; b++)
            {
                packed.Add(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2)));
                offset += 2;
            }
            layers[i] = new Gmw2LayerDescriptor(outCh, inCh, kh, kw, weightOff, biasOff);
        }

        return new Gmw2WeightsData(version, layers[0].OutChannels, layers, packed.ToArray());
    }
}

public static class Gnmp2MaterialCodec
{
    public const ushort FormatVersion = 3;
    public const int ChannelCount = 10;
    public const int PrefixBytes = 56;
    public const int MaxDimension = 16384;
    public const int DefaultTileInterior = 1024;
    public const int DefaultTileHalo = 32;
    public const string SettingGnmpTier = "compression/gnmp_tier";
    public const string SettingGnmpWeightsPath = "compression/gnmp_weights_path";

    private static readonly byte[] Magic = [(byte)'G', (byte)'N', (byte)'M', (byte)'2'];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static Gnmp2TierProfile ProfileFor(Gnmp2QualityTier tier) => tier switch
    {
        Gnmp2QualityTier.Compact => new Gnmp2TierProfile(
            Tier: Gnmp2QualityTier.Compact,
            LatentStepCoarse: 0.14f,
            LatentStepMid: 0.18f,
            LatentStepDetail: 0.22f,
            DetailDeadzone: 0.24f,
            ResidualTau: [0.99f, 0.99f, 0.99f, 0.99f, 0.99f, 0.99f, 0.99f, 0.99f, 0.99f, 0.99f],
            ResidualStep: [0.02f, 0.02f, 0.02f, 0.02f, 0.02f, 0.04f, 0.04f, 0.04f, 0.04f, 0.02f],
            TttSteps: 30),
        Gnmp2QualityTier.Hero => new Gnmp2TierProfile(
            Tier: Gnmp2QualityTier.Hero,
            LatentStepCoarse: 0.10f,
            LatentStepMid: 0.12f,
            LatentStepDetail: 0.16f,
            DetailDeadzone: 0.16f,
            ResidualTau: [0.024f, 0.024f, 0.024f, 0.028f, 0.028f, 0.055f, 0.045f, 0.055f, 0.055f, 0.024f],
            ResidualStep: [0.014f, 0.014f, 0.014f, 0.016f, 0.016f, 0.030f, 0.024f, 0.030f, 0.030f, 0.014f],
            TttSteps: 30),
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unsupported GNMP2 quality tier."),
    };

    public static bool TryParseTier(string? text, out Gnmp2QualityTier tier)
    {
        if (string.Equals(text, "compact", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(text, "standard", StringComparison.OrdinalIgnoreCase))
        {
            tier = Gnmp2QualityTier.Compact;
            return true;
        }
        if (string.Equals(text, "hero", StringComparison.OrdinalIgnoreCase))
        {
            tier = Gnmp2QualityTier.Hero;
            return true;
        }
        tier = Gnmp2QualityTier.Hero;
        return false;
    }

    private readonly record struct ResidualEncoding(
        ushort ConstMask,
        float[] ConstVals,
        byte[] Bitplanes,
        byte[] NonzeroVals,
        int ActiveChannels);

    public static Gnmp2EncodeResult Pack(Gnmp2PackInput input, Gnmp2PackOptions? options = null)
    {
        var opts = options ?? Gnmp2PackOptions.Default;
        ValidatePackInput(input, opts.CompressionMode);

        int pixels = input.Width * input.Height;
        byte[] latentRaw = EncodeLatents(input);
        ResidualEncoding residuals = EncodeResiduals(input.TargetPbrChw, input.NeuralBaseChw, pixels, input.Profile);

        byte[] latentComp = CompressPayload(latentRaw, opts.CompressionMode, opts.CustomCompressor);
        byte[] bpComp = residuals.Bitplanes.Length > 0 ? CompressPayload(residuals.Bitplanes, opts.CompressionMode, opts.CustomCompressor) : [];
        byte[] valComp = residuals.NonzeroVals.Length > 0 ? CompressPayload(residuals.NonzeroVals, opts.CompressionMode, opts.CustomCompressor) : [];

        byte[] payload = BuildPayload(input.Profile, residuals.ConstVals, latentComp, bpComp, valComp);
        uint crc = ComputeCrc32(payload);
        var header = new Gnmp2ContainerHeader(
            FormatVersion, input.Profile.Tier, input.Width, input.Height, ChannelCount, opts.CompressionMode,
            (ushort)(input.Width / 8), (ushort)(input.Height / 8),
            (byte)input.Channels.Coarse, (byte)input.Channels.Mid, (byte)input.Channels.Detail,
            residuals.ConstMask, input.Profile.LatentStepCoarse, input.Profile.LatentStepMid, input.Profile.LatentStepDetail,
            latentComp.Length, bpComp.Length, valComp.Length, crc);
        byte[] blob = BuildContainerBlob(header, payload);

        double latentBpp = (latentComp.Length * 8.0) / pixels;
        double residualBpp = ((bpComp.Length + valComp.Length) * 8.0) / pixels;
        double totalBpp = (blob.Length * 8.0) / pixels;
        double nzFrac = residuals.NonzeroVals.Length / Math.Max(1.0, (double)pixels * Math.Max(1, residuals.ActiveChannels));
        return new Gnmp2EncodeResult(blob, header, latentBpp, residualBpp, totalBpp, nzFrac);
    }

    private static void ValidatePackInput(Gnmp2PackInput input, Gnmp2PayloadCompression compressionMode)
    {
        ArgumentNullException.ThrowIfNull(input.Profile);
        if (input.Width <= 0 || input.Height <= 0 || input.Width > MaxDimension || input.Height > MaxDimension
            || (input.Width % 8) != 0 || (input.Height % 8) != 0)
            throw new ArgumentOutOfRangeException(nameof(input), "GNMP2 dimensions must be positive multiples of 8 within bounds.");
        if (!Enum.IsDefined(compressionMode))
            throw new ArgumentOutOfRangeException(nameof(compressionMode), "Unsupported GNMP2 compression mode.");
        if (input.Channels.Coarse <= 0 || input.Channels.Coarse > byte.MaxValue
            || input.Channels.Mid <= 0 || input.Channels.Mid > byte.MaxValue
            || input.Channels.Detail <= 0 || input.Channels.Detail > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(input), "GNMP2 latent channel counts must be in 1..255.");

        long expectedPbr = (long)ChannelCount * input.Width * input.Height;
        if (input.NeuralBaseChw.Length != expectedPbr || input.TargetPbrChw.Length != expectedPbr)
            throw new ArgumentException("PBR buffers must contain 10 * width * height floats.");

        long expectedCoarse = (long)input.Channels.Coarse * (input.Width / 8) * (input.Height / 8);
        long expectedMid = (long)input.Channels.Mid * (input.Width / 4) * (input.Height / 4);
        long expectedDetail = (long)input.Channels.Detail * (input.Width / 2) * (input.Height / 2);
        if (input.CoarseChw.Length != expectedCoarse || input.MidChw.Length != expectedMid || input.DetailChw.Length != expectedDetail)
            throw new ArgumentException("Latent pyramid buffer dimensions do not match width/height and channel counts.");
    }

    private static byte[] EncodeLatents(Gnmp2PackInput input)
    {
        byte[] latentRaw = new byte[input.CoarseChw.Length + input.MidChw.Length + input.DetailChw.Length];
        int latOff = 0;
        QuantizeInto(input.CoarseChw, input.Profile.LatentStepCoarse, 0.0f, latentRaw, ref latOff);
        QuantizeInto(input.MidChw, input.Profile.LatentStepMid, 0.0f, latentRaw, ref latOff);
        QuantizeInto(input.DetailChw, input.Profile.LatentStepDetail, input.Profile.DetailDeadzone, latentRaw, ref latOff);
        return latentRaw;
    }

    private static ResidualEncoding EncodeResiduals(
        ReadOnlySpan<float> targetPbrChw,
        ReadOnlySpan<float> neuralBaseChw,
        int pixels,
        Gnmp2TierProfile profile)
    {
        ushort constMask = 0;
        float[] constVals = new float[ChannelCount];
        int bpStride = (pixels + 7) / 8;
        var bitplanes = new List<byte>();
        var nonzeroVals = new List<byte>();
        int activeChannels = 0;

        for (int c = 0; c < ChannelCount; c++)
        {
            int planeOff = c * pixels;
            (float minV, float maxV, float meanV) = MeasurePlane(targetPbrChw.Slice(planeOff, pixels));
            constVals[c] = meanV;
            if ((maxV - minV) <= profile.ResidualTau[c] * 0.5f)
            {
                constMask |= (ushort)(1 << c);
                continue;
            }
            activeChannels++;
            byte[] bp = EncodeChannelResidual(
                targetPbrChw.Slice(planeOff, pixels),
                neuralBaseChw.Slice(planeOff, pixels),
                profile.ResidualTau[c],
                profile.ResidualStep[c],
                bpStride,
                nonzeroVals);
            bitplanes.AddRange(bp);
        }

        byte[] bpRaw = nonzeroVals.Count > 0 ? bitplanes.ToArray() : [];
        byte[] valRaw = nonzeroVals.Count > 0 ? nonzeroVals.ToArray() : [];
        return new ResidualEncoding(constMask, constVals, bpRaw, valRaw, activeChannels);
    }

    private static (float Min, float Max, float Mean) MeasurePlane(ReadOnlySpan<float> plane)
    {
        float minV = plane[0];
        float maxV = minV;
        double sumV = 0.0;
        for (int p = 0; p < plane.Length; p++)
        {
            float v = plane[p];
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
            sumV += v;
        }
        return (minV, maxV, (float)(sumV / plane.Length));
    }

    private static byte[] EncodeChannelResidual(
        ReadOnlySpan<float> targetPlane,
        ReadOnlySpan<float> basePlane,
        float tau,
        float step,
        int bpStride,
        List<byte> nonzeroVals)
    {
        byte[] bp = new byte[bpStride];
        for (int p = 0; p < targetPlane.Length; p++)
        {
            float err = targetPlane[p] - basePlane[p];
            if (MathF.Abs(err) <= tau)
                continue;
            int q = Math.Clamp((int)MathF.Round(err / step), -127, 127);
            if (q == 0)
                continue;
            bp[p >> 3] |= (byte)(1 << (p & 7));
            nonzeroVals.Add(unchecked((byte)(sbyte)q));
        }
        return bp;
    }

    private static byte[] BuildPayload(
        Gnmp2TierProfile profile,
        float[] constVals,
        byte[] latentComp,
        byte[] bpComp,
        byte[] valComp)
    {
        int tableBytes = ChannelCount * 3 * 4;
        byte[] payload = new byte[tableBytes + latentComp.Length + bpComp.Length + valComp.Length];
        int pOff = 0;
        WriteFloatTable(payload, ref pOff, profile.ResidualTau);
        WriteFloatTable(payload, ref pOff, profile.ResidualStep);
        WriteFloatTable(payload, ref pOff, constVals);
        Buffer.BlockCopy(latentComp, 0, payload, pOff, latentComp.Length);
        pOff += latentComp.Length;
        Buffer.BlockCopy(bpComp, 0, payload, pOff, bpComp.Length);
        pOff += bpComp.Length;
        Buffer.BlockCopy(valComp, 0, payload, pOff, valComp.Length);
        return payload;
    }

    private static void WriteFloatTable(byte[] dst, ref int offset, float[] values)
    {
        for (int c = 0; c < ChannelCount; c++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(dst.AsSpan(offset, 4), values[c]);
            offset += 4;
        }
    }

    private static byte[] BuildContainerBlob(Gnmp2ContainerHeader h, byte[] payload)
    {
        byte[] blob = new byte[PrefixBytes + payload.Length];
        Magic.CopyTo(blob, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(4, 2), h.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(6, 2), (ushort)h.Tier);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(8, 4), (uint)h.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(12, 4), (uint)h.Height);
        blob[16] = h.Channels;
        blob[17] = (byte)h.Compression;
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(18, 2), h.CoarseWidth);
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(20, 2), h.CoarseHeight);
        blob[22] = h.CoarseChannels;
        blob[23] = h.MidChannels;
        blob[24] = h.DetailChannels;
        blob[25] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(blob.AsSpan(26, 2), h.ConstMask);
        BinaryPrimitives.WriteSingleLittleEndian(blob.AsSpan(28, 4), h.StepCoarse);
        BinaryPrimitives.WriteSingleLittleEndian(blob.AsSpan(32, 4), h.StepMid);
        BinaryPrimitives.WriteSingleLittleEndian(blob.AsSpan(36, 4), h.StepDetail);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(40, 4), (uint)h.LatentPayloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(44, 4), (uint)h.BitplanePayloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(48, 4), (uint)h.ValuesPayloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(52, 4), h.PayloadCrc32);
        Buffer.BlockCopy(payload, 0, blob, PrefixBytes, payload.Length);
        return blob;
    }

    public static Gnmp2ContainerHeader ReadAndValidateHeader(ReadOnlySpan<byte> blob)
    {
        int tableBytes = ChannelCount * 3 * 4;
        if (blob.Length < PrefixBytes + tableBytes)
            throw new InvalidDataException("GNM2 buffer is smaller than the v3 header.");
        if (!blob[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid GNM2 magic.");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(4, 2));
        if (version != FormatVersion)
            throw new InvalidDataException($"Unsupported GNM2 version {version} (expected {FormatVersion}).");

        var tier = (Gnmp2QualityTier)BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(6, 2));
        uint rawWidth = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(8, 4));
        uint rawHeight = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(12, 4));
        byte channels = blob[16];
        var comp = (Gnmp2PayloadCompression)blob[17];
        ushort cw = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(18, 2));
        ushort ch = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(20, 2));
        byte coarseCh = blob[22];
        byte midCh = blob[23];
        byte detailCh = blob[24];
        ushort constMask = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(26, 2));
        float stepC = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(28, 4));
        float stepM = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(32, 4));
        float stepD = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(36, 4));
        uint rawLatLen = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(40, 4));
        uint rawBpLen = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(44, 4));
        uint rawValLen = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(48, 4));
        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(52, 4));

        if (channels != ChannelCount || rawWidth == 0 || rawHeight == 0
            || rawWidth > MaxDimension || rawHeight > MaxDimension
            || (rawWidth % 8) != 0 || (rawHeight % 8) != 0)
            throw new InvalidDataException("Invalid GNM2 dimensions or channel count.");
        if (!Enum.IsDefined(comp) || rawLatLen > int.MaxValue || rawBpLen > int.MaxValue || rawValLen > int.MaxValue)
            throw new InvalidDataException("Invalid GNM2 compression mode or payload length.");
        if ((long)PrefixBytes + tableBytes + rawLatLen + rawBpLen + rawValLen != blob.Length)
            throw new InvalidDataException("GNM2 payload byte length mismatch.");

        uint actualCrc = ComputeCrc32(blob[PrefixBytes..]);
        if (actualCrc != expectedCrc)
            throw new InvalidDataException($"GNM2 CRC32 mismatch: expected 0x{expectedCrc:X8}, got 0x{actualCrc:X8}.");

        return new Gnmp2ContainerHeader(
            version, tier, (int)rawWidth, (int)rawHeight, channels, comp, cw, ch, coarseCh, midCh, detailCh,
            constMask, stepC, stepM, stepD, (int)rawLatLen, (int)rawBpLen, (int)rawValLen, expectedCrc);
    }

    public static Gnmp2DecodedPayload Unpack(
        ReadOnlySpan<byte> blob,
        Func<byte[], byte[]>? customDecompressor = null)
    {
        Gnmp2ContainerHeader h = ReadAndValidateHeader(blob);
        float[] tau = new float[ChannelCount];
        float[] step = new float[ChannelCount];
        float[] constVals = new float[ChannelCount];
        int off = PrefixBytes;
        for (int c = 0; c < ChannelCount; c++) { tau[c] = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(off, 4)); off += 4; }
        for (int c = 0; c < ChannelCount; c++) { step[c] = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(off, 4)); off += 4; }
        for (int c = 0; c < ChannelCount; c++) { constVals[c] = BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(off, 4)); off += 4; }

        byte[] latRaw = DecompressPayload(blob.Slice(off, h.LatentPayloadBytes).ToArray(), h.Compression, customDecompressor);
        off += h.LatentPayloadBytes;
        byte[] bpRaw = h.BitplanePayloadBytes > 0
            ? DecompressPayload(blob.Slice(off, h.BitplanePayloadBytes).ToArray(), h.Compression, customDecompressor)
            : [];
        off += h.BitplanePayloadBytes;
        byte[] valRaw = h.ValuesPayloadBytes > 0
            ? DecompressPayload(blob.Slice(off, h.ValuesPayloadBytes).ToArray(), h.Compression, customDecompressor)
            : [];

        int nC = h.CoarseChannels * h.CoarseWidth * h.CoarseHeight;
        int nM = h.MidChannels * (h.CoarseWidth * 2) * (h.CoarseHeight * 2);
        int nD = h.DetailChannels * (h.CoarseWidth * 4) * (h.CoarseHeight * 4);
        if (latRaw.Length != nC + nM + nD)
            throw new InvalidDataException("Decompressed GNM2 latent payload size mismatch.");

        float[] zc = DequantizeRange(latRaw, 0, nC, h.StepCoarse);
        float[] zm = DequantizeRange(latRaw, nC, nM, h.StepMid);
        float[] zd = DequantizeRange(latRaw, nC + nM, nD, h.StepDetail);

        int pixels = h.Width * h.Height;
        float[] residual = new float[ChannelCount * pixels];
        if (bpRaw.Length > 0 && valRaw.Length > 0)
        {
            int bpStride = (pixels + 7) / 8;
            int bpOff = 0;
            int valOff = 0;
            for (int c = 0; c < ChannelCount; c++)
            {
                if ((h.ConstMask & (1 << c)) != 0)
                    continue;
                int planeOff = c * pixels;
                for (int p = 0; p < pixels; p++)
                {
                    if ((bpRaw[bpOff + (p >> 3)] & (1 << (p & 7))) != 0)
                    {
                        sbyte q = unchecked((sbyte)valRaw[valOff++]);
                        residual[planeOff + p] = q * step[c];
                    }
                }
                bpOff += bpStride;
            }
        }

        return new Gnmp2DecodedPayload(h, zc, zm, zd, residual, tau, step, constVals);
    }

    public static float[] ApplyReconstruction(
        ReadOnlySpan<float> neuralBaseChw,
        Gnmp2DecodedPayload decoded)
    {
        int pixels = decoded.Header.Width * decoded.Header.Height;
        float[] output = new float[ChannelCount * pixels];
        for (int c = 0; c < ChannelCount; c++)
        {
            int planeOff = c * pixels;
            if ((decoded.Header.ConstMask & (1 << c)) != 0)
            {
                float cv = decoded.ConstValues[c];
                Array.Fill(output, cv, planeOff, pixels);
                continue;
            }
            for (int p = 0; p < pixels; p++)
            {
                float v = neuralBaseChw[planeOff + p] + decoded.ResidualChw[planeOff + p];
                output[planeOff + p] = Math.Clamp(v, 0.0f, 1.0f);
            }
        }
        return output;
    }

    public static Gnmp2TileRect[] ComputeTiledSchedule(
        int fullWidth,
        int fullHeight,
        int tileInterior = DefaultTileInterior,
        int halo = DefaultTileHalo)
    {
        if (fullWidth <= 0 || fullHeight <= 0 || tileInterior <= 0 || halo < 0)
            throw new ArgumentOutOfRangeException(nameof(fullWidth), "Tile schedule dimensions must be positive.");
        var tiles = new List<Gnmp2TileRect>();
        for (int y0 = 0; y0 < fullHeight; y0 += tileInterior)
        {
            int y1 = Math.Min(fullHeight, y0 + tileInterior);
            int sy0 = Math.Max(0, y0 - halo);
            int sy1 = Math.Min(fullHeight, y1 + halo);
            for (int x0 = 0; x0 < fullWidth; x0 += tileInterior)
            {
                int x1 = Math.Min(fullWidth, x0 + tileInterior);
                int sx0 = Math.Max(0, x0 - halo);
                int sx1 = Math.Min(fullWidth, x1 + halo);
                tiles.Add(new Gnmp2TileRect(x0, y0, x1 - x0, y1 - y0, sx0, sy0, sx1 - sx0, sy1 - sy0, x0 - sx0, y0 - sy0));
            }
        }
        return tiles.ToArray();
    }

    public static Gnmp2BatchSummary VerifyDirectory(string rootDir)
    {
        if (!Directory.Exists(rootDir))
            return new Gnmp2BatchSummary(0, 0, 0, 0.0);
        int ok = 0;
        int failed = 0;
        long totalBytes = 0;
        double bppSum = 0.0;
        foreach (string path in Directory.EnumerateFiles(rootDir, "*.gnmp2", SearchOption.AllDirectories))
        {
            try
            {
                byte[] blob = File.ReadAllBytes(path);
                Gnmp2ContainerHeader h = ReadAndValidateHeader(blob);
                ok++;
                totalBytes += blob.Length;
                bppSum += (blob.Length * 8.0) / ((double)h.Width * h.Height);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                failed++;
            }
        }
        double avgBpp = ok > 0 ? bppSum / ok : 0.0;
        return new Gnmp2BatchSummary(ok, failed, totalBytes, avgBpp);
    }

    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = Crc32Table[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] BuildCrc32Table()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1u) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    private static void QuantizeInto(ReadOnlySpan<float> src, float step, float deadzone, byte[] dst, ref int offset)
    {
        for (int i = 0; i < src.Length; i++)
        {
            float v = src[i];
            float qf;
            if (deadzone > 0.0f)
            {
                float mag = MathF.Max(MathF.Abs(v) - deadzone, 0.0f);
                qf = MathF.Sign(v) * MathF.Round(mag / step);
            }
            else
            {
                qf = MathF.Round(v / step);
            }
            int qi = Math.Clamp((int)qf, -127, 127);
            dst[offset++] = unchecked((byte)(sbyte)qi);
        }
    }

    private static float[] DequantizeRange(byte[] raw, int start, int count, float step)
    {
        float[] dst = new float[count];
        for (int i = 0; i < count; i++)
            dst[i] = unchecked((sbyte)raw[start + i]) * step;
        return dst;
    }

    private static byte[] CompressPayload(byte[] raw, Gnmp2PayloadCompression mode, Func<byte[], byte[]>? custom)
    {
        if (custom != null)
            return custom(raw);
        if (mode == Gnmp2PayloadCompression.None)
            return raw;
        if (mode != Gnmp2PayloadCompression.Brotli)
            throw new NotSupportedException($"Payload compression mode {mode} requires a custom codec delegate.");
        using var ms = new MemoryStream();
        using (var brotli = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            brotli.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    private static byte[] DecompressPayload(byte[] comp, Gnmp2PayloadCompression mode, Func<byte[], byte[]>? custom)
    {
        if (custom != null)
            return custom(comp);
        if (mode == Gnmp2PayloadCompression.None)
            return comp;
        if (mode != Gnmp2PayloadCompression.Brotli)
            throw new NotSupportedException($"Payload compression mode {mode} requires a custom codec delegate.");
        using var input = new MemoryStream(comp);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        return output.ToArray();
    }
}
