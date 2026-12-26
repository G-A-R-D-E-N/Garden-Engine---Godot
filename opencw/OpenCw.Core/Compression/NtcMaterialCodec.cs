using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace OpenCommonwealth.Services.Compression;

public enum NtcQualityTier : ushort
{
    Ultra1To1 = 1,
    Sharp1To1 = 2,
}

public readonly record struct NtcTierSpec(NtcQualityTier Tier, byte MicroChannels, byte FineChannels, byte CoarseChannels, byte HiddenChannels);

public readonly record struct NtcContainerHeader(ushort Version, NtcQualityTier Tier, int Width, int Height, byte MicroChannels, byte FineChannels, byte CoarseChannels, byte HiddenChannels, Gnmp2PayloadCompression Compression, float ScaleMicro, float ScaleFine, float ScaleCoarse, int MlpPayloadBytes, int GridPayloadBytes, uint PayloadCrc32);

public readonly record struct NtcDecodedMaterial(NtcContainerHeader Header, ushort[] MlpWeightsFp16, sbyte[] MicroTrits, sbyte[] FineQ3, sbyte[] CoarseQ4);

public readonly record struct NtcGridScales(float Micro, float Fine, float Coarse);

public readonly record struct NtcPackCodecOptions(Gnmp2PayloadCompression CompressionMode = Gnmp2PayloadCompression.Brotli, Func<byte[], byte[]>? CustomCompressor = null)
{
    public static readonly NtcPackCodecOptions Default = new(Gnmp2PayloadCompression.Brotli, null);
}

public readonly ref struct NtcPackInput
{
    public int Width { get; init; }
    public int Height { get; init; }
    public NtcTierSpec Spec { get; init; }
    public NtcGridScales Scales { get; init; }
    public ReadOnlySpan<ushort> MlpWeightsFp16 { get; init; }
    public ReadOnlySpan<sbyte> MicroTrits { get; init; }
    public ReadOnlySpan<sbyte> FineQ3 { get; init; }
    public ReadOnlySpan<sbyte> CoarseQ4 { get; init; }
}

public static class NtcMaterialCodec
{
    public const ushort FormatVersion = 1;
    public const int HeaderBytes = 44;
    public const int MaxDimension = 16384;
    private static readonly byte[] Magic = [(byte)'N', (byte)'T', (byte)'C', (byte)'1'];

    public static NtcTierSpec SpecFor(NtcQualityTier tier) => tier switch
    {
        NtcQualityTier.Ultra1To1 => new NtcTierSpec(NtcQualityTier.Ultra1To1, 2, 4, 6, 48),
        NtcQualityTier.Sharp1To1 => new NtcTierSpec(NtcQualityTier.Sharp1To1, 4, 4, 8, 48),
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unsupported NTC quality tier."),
    };

    public static byte[] PackTritsBase3(ReadOnlySpan<sbyte> trits)
    {
        int n = trits.Length;
        int outLen = (n + 4) / 5;
        byte[] dst = new byte[outLen];
        int o = 0;
        for (int i = 0; i < n; i += 5)
        {
            int v0 = i + 0 < n ? Math.Clamp(trits[i + 0] + 1, 0, 2) : 1;
            int v1 = i + 1 < n ? Math.Clamp(trits[i + 1] + 1, 0, 2) : 1;
            int v2 = i + 2 < n ? Math.Clamp(trits[i + 2] + 1, 0, 2) : 1;
            int v3 = i + 3 < n ? Math.Clamp(trits[i + 3] + 1, 0, 2) : 1;
            int v4 = i + 4 < n ? Math.Clamp(trits[i + 4] + 1, 0, 2) : 1;
            dst[o++] = (byte)(v0 + v1 * 3 + v2 * 9 + v3 * 27 + v4 * 81);
        }
        return dst;
    }

    public static sbyte[] UnpackTritsBase3(ReadOnlySpan<byte> packed, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "Trit count must be non-negative.");
        int neededBytes = (count + 4) / 5;
        if (packed.Length < neededBytes)
            throw new InvalidDataException("Truncated base-3 trit buffer.");

        sbyte[] dst = new sbyte[count];
        int dstIdx = 0;
        for (int i = 0; i < neededBytes; i++)
        {
            int b = packed[i];
            if (b >= 243)
                throw new InvalidDataException($"Invalid base-3 trit byte {b} (>= 243).");
            for (int k = 0; k < 5 && dstIdx < count; k++)
            {
                dst[dstIdx++] = (sbyte)((b % 3) - 1);
                b /= 3;
            }
        }
        return dst;
    }

    public static byte[] Pack3Bit(ReadOnlySpan<sbyte> vals)
    {
        int n = vals.Length;
        int groups = (n + 7) / 8;
        byte[] dst = new byte[groups * 3];
        int o = 0;
        for (int i = 0; i < n; i += 8)
        {
            uint v = 0;
            for (int k = 0; k < 8; k++)
            {
                uint u = (uint)(i + k < n ? Math.Clamp(vals[i + k] + 4, 0, 7) : 4);
                v |= u << (k * 3);
            }
            dst[o++] = (byte)(v & 0xFFu);
            dst[o++] = (byte)((v >> 8) & 0xFFu);
            dst[o++] = (byte)((v >> 16) & 0xFFu);
        }
        return dst;
    }

    public static sbyte[] Unpack3Bit(ReadOnlySpan<byte> packed, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "3-bit value count must be non-negative.");
        int groups = (count + 7) / 8;
        if (packed.Length < groups * 3)
            throw new InvalidDataException("Truncated 3-bit packed buffer.");
        sbyte[] dst = new sbyte[count];
        int o = 0;
        for (int g = 0; g < groups; g++)
        {
            int bi = g * 3;
            uint v = packed[bi] | ((uint)packed[bi + 1] << 8) | ((uint)packed[bi + 2] << 16);
            for (int k = 0; k < 8 && o < count; k++)
            {
                dst[o++] = (sbyte)(((v >> (k * 3)) & 7u) - 4);
            }
        }
        return dst;
    }

    public static byte[] Pack4Bit(ReadOnlySpan<sbyte> vals)
    {
        int n = vals.Length;
        byte[] dst = new byte[(n + 1) / 2];
        for (int i = 0; i < n; i += 2)
        {
            int lo = Math.Clamp(vals[i] + 8, 0, 15);
            int hi = i + 1 < n ? Math.Clamp(vals[i + 1] + 8, 0, 15) : 8;
            dst[i >> 1] = (byte)(lo | (hi << 4));
        }
        return dst;
    }

    public static sbyte[] Unpack4Bit(ReadOnlySpan<byte> packed, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), "4-bit value count must be non-negative.");
        int needed = (count + 1) / 2;
        if (packed.Length < needed)
            throw new InvalidDataException("Truncated 4-bit packed buffer.");
        sbyte[] dst = new sbyte[count];
        for (int i = 0; i < count; i++)
        {
            byte b = packed[i >> 1];
            int nib = (i & 1) == 0 ? (b & 0x0F) : ((b >> 4) & 0x0F);
            dst[i] = (sbyte)(nib - 8);
        }
        return dst;
    }

    public static byte[] Pack(NtcPackInput input, NtcPackCodecOptions? options = null)
    {
        var opts = options ?? NtcPackCodecOptions.Default;
        ValidatePackInput(input, opts.CompressionMode);

        byte[] mlpRaw = EncodeMlpRaw(input.MlpWeightsFp16);
        byte[] gridRaw = EncodeGridRaw(input.MicroTrits, input.FineQ3, input.CoarseQ4);

        byte[] mlpComp = Compress(mlpRaw, opts.CompressionMode, opts.CustomCompressor);
        byte[] gridComp = Compress(gridRaw, opts.CompressionMode, opts.CustomCompressor);

        byte[] payload = new byte[mlpComp.Length + gridComp.Length];
        Buffer.BlockCopy(mlpComp, 0, payload, 0, mlpComp.Length);
        Buffer.BlockCopy(gridComp, 0, payload, mlpComp.Length, gridComp.Length);
        uint crc = Gnmp2MaterialCodec.ComputeCrc32(payload);

        var header = new NtcContainerHeader(
            FormatVersion, input.Spec.Tier, input.Width, input.Height,
            input.Spec.MicroChannels, input.Spec.FineChannels, input.Spec.CoarseChannels, input.Spec.HiddenChannels,
            opts.CompressionMode, input.Scales.Micro, input.Scales.Fine, input.Scales.Coarse,
            mlpComp.Length, gridComp.Length, crc);
        return BuildContainerBlob(header, payload);
    }

    public static NtcDecodedMaterial Unpack(
        ReadOnlySpan<byte> blob,
        Func<byte[], byte[]>? customDecompressor = null)
    {
        NtcContainerHeader header = ReadAndValidateHeader(blob);
        int payloadStart = HeaderBytes + 4;
        uint actualCrc = Gnmp2MaterialCodec.ComputeCrc32(blob[payloadStart..]);
        if (actualCrc != header.PayloadCrc32)
            throw new InvalidDataException($"NTC1 CRC32 mismatch: expected 0x{header.PayloadCrc32:X8}, got 0x{actualCrc:X8}.");

        byte[] mlpRaw = Decompress(blob.Slice(payloadStart, header.MlpPayloadBytes).ToArray(), header.Compression, customDecompressor);
        byte[] gridRaw = Decompress(blob.Slice(payloadStart + header.MlpPayloadBytes, header.GridPayloadBytes).ToArray(), header.Compression, customDecompressor);
        if ((mlpRaw.Length & 1) != 0)
            throw new InvalidDataException("NTC1 decompressed MLP payload length must be even.");

        ushort[] mlpFp16 = DecodeMlpRaw(mlpRaw);
        (int nMicro, int nFine, int nCoarse, int bMicro, int bFine, int bCoarse) = ComputeGridLayout(header);
        if (gridRaw.Length != bMicro + bFine + bCoarse)
            throw new InvalidDataException("NTC1 decompressed grid size mismatch.");

        sbyte[] micro = UnpackTritsBase3(gridRaw.AsSpan(0, bMicro), nMicro);
        sbyte[] fine = Unpack3Bit(gridRaw.AsSpan(bMicro, bFine), nFine);
        sbyte[] coarse = Unpack4Bit(gridRaw.AsSpan(bMicro + bFine, bCoarse), nCoarse);
        return new NtcDecodedMaterial(header, mlpFp16, micro, fine, coarse);
    }

    private static void ValidatePackInput(NtcPackInput input, Gnmp2PayloadCompression compressionMode)
    {
        if (input.Width <= 0 || input.Height <= 0 || input.Width > MaxDimension || input.Height > MaxDimension
            || (input.Width % 4) != 0 || (input.Height % 4) != 0)
            throw new ArgumentOutOfRangeException(nameof(input), "NTC dimensions must be positive multiples of 4 within bounds.");
        if (!Enum.IsDefined(input.Spec.Tier))
            throw new ArgumentOutOfRangeException(nameof(input), "Unsupported NTC quality tier.");
        if (!Enum.IsDefined(compressionMode))
            throw new ArgumentOutOfRangeException(nameof(compressionMode), "Unsupported NTC compression mode.");
        if (input.Spec.MicroChannels == 0 || input.Spec.FineChannels == 0 || input.Spec.CoarseChannels == 0 || input.Spec.HiddenChannels == 0)
            throw new ArgumentException("NTC tier channel counts must be positive.", nameof(input));
        if (!float.IsFinite(input.Scales.Micro) || !float.IsFinite(input.Scales.Fine) || !float.IsFinite(input.Scales.Coarse))
            throw new ArgumentException("NTC scales must be finite.", nameof(input));

        long expectedMicro = (long)input.Spec.MicroChannels * input.Width * input.Height;
        long expectedFine = (long)input.Spec.FineChannels * (input.Width / 2) * (input.Height / 2);
        long expectedCoarse = (long)input.Spec.CoarseChannels * (input.Width / 4) * (input.Height / 4);
        if (input.MicroTrits.Length != expectedMicro || input.FineQ3.Length != expectedFine || input.CoarseQ4.Length != expectedCoarse)
            throw new ArgumentException("NTC grid lengths do not match width/height and tier channel counts.");
    }

    private static byte[] EncodeMlpRaw(ReadOnlySpan<ushort> mlpWeightsFp16)
    {
        byte[] mlpRaw = new byte[mlpWeightsFp16.Length * 2];
        for (int i = 0; i < mlpWeightsFp16.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(mlpRaw.AsSpan(i * 2, 2), mlpWeightsFp16[i]);
        return mlpRaw;
    }

    private static ushort[] DecodeMlpRaw(byte[] mlpRaw)
    {
        ushort[] mlpFp16 = new ushort[mlpRaw.Length / 2];
        for (int i = 0; i < mlpFp16.Length; i++)
            mlpFp16[i] = BinaryPrimitives.ReadUInt16LittleEndian(mlpRaw.AsSpan(i * 2, 2));
        return mlpFp16;
    }

    private static byte[] EncodeGridRaw(ReadOnlySpan<sbyte> microTrits, ReadOnlySpan<sbyte> fineQ3, ReadOnlySpan<sbyte> coarseQ4)
    {
        byte[] microPacked = PackTritsBase3(microTrits);
        byte[] finePacked = Pack3Bit(fineQ3);
        byte[] coarsePacked = Pack4Bit(coarseQ4);
        byte[] gridRaw = new byte[microPacked.Length + finePacked.Length + coarsePacked.Length];
        Buffer.BlockCopy(microPacked, 0, gridRaw, 0, microPacked.Length);
        Buffer.BlockCopy(finePacked, 0, gridRaw, microPacked.Length, finePacked.Length);
        Buffer.BlockCopy(coarsePacked, 0, gridRaw, microPacked.Length + finePacked.Length, coarsePacked.Length);
        return gridRaw;
    }

    private static byte[] BuildContainerBlob(NtcContainerHeader header, byte[] payload)
    {
        byte[] finalBlob = new byte[HeaderBytes + 4 + payload.Length];
        Magic.CopyTo(finalBlob, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(finalBlob.AsSpan(4, 2), header.Version);
        BinaryPrimitives.WriteUInt16LittleEndian(finalBlob.AsSpan(6, 2), (ushort)header.Tier);
        BinaryPrimitives.WriteUInt32LittleEndian(finalBlob.AsSpan(8, 4), (uint)header.Width);
        BinaryPrimitives.WriteUInt32LittleEndian(finalBlob.AsSpan(12, 4), (uint)header.Height);
        finalBlob[16] = header.MicroChannels;
        finalBlob[17] = header.FineChannels;
        finalBlob[18] = header.CoarseChannels;
        finalBlob[19] = header.HiddenChannels;
        finalBlob[20] = (byte)header.Compression;
        BinaryPrimitives.WriteSingleLittleEndian(finalBlob.AsSpan(24, 4), header.ScaleMicro);
        BinaryPrimitives.WriteSingleLittleEndian(finalBlob.AsSpan(28, 4), header.ScaleFine);
        BinaryPrimitives.WriteSingleLittleEndian(finalBlob.AsSpan(32, 4), header.ScaleCoarse);
        BinaryPrimitives.WriteUInt32LittleEndian(finalBlob.AsSpan(36, 4), (uint)header.MlpPayloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(finalBlob.AsSpan(40, 4), (uint)header.GridPayloadBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(finalBlob.AsSpan(HeaderBytes, 4), header.PayloadCrc32);
        Buffer.BlockCopy(payload, 0, finalBlob, HeaderBytes + 4, payload.Length);
        return finalBlob;
    }

    private static NtcContainerHeader ReadAndValidateHeader(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < HeaderBytes + 4)
            throw new InvalidDataException("NTC1 buffer smaller than header.");
        if (!blob[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid NTC1 magic.");
        ushort ver = BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(4, 2));
        if (ver != FormatVersion)
            throw new InvalidDataException($"Unsupported NTC1 version {ver}.");

        uint rawWidth = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(8, 4));
        uint rawHeight = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(12, 4));
        uint rawMlpLen = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(36, 4));
        uint rawGridLen = BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(40, 4));
        var header = new NtcContainerHeader(
            ver, (NtcQualityTier)BinaryPrimitives.ReadUInt16LittleEndian(blob.Slice(6, 2)),
            rawWidth <= int.MaxValue ? (int)rawWidth : -1, rawHeight <= int.MaxValue ? (int)rawHeight : -1,
            blob[16], blob[17], blob[18], blob[19], (Gnmp2PayloadCompression)blob[20],
            BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(24, 4)), BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(28, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(blob.Slice(32, 4)),
            rawMlpLen <= int.MaxValue ? (int)rawMlpLen : -1, rawGridLen <= int.MaxValue ? (int)rawGridLen : -1,
            BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(HeaderBytes, 4)));
        ValidateHeaderFields(header);
        ValidateHeaderPayload(header, blob.Length);
        return header;
    }

    private static void ValidateHeaderFields(NtcContainerHeader h)
    {
        if (!Enum.IsDefined(h.Tier))
            throw new InvalidDataException($"Unsupported NTC1 quality tier {(ushort)h.Tier}.");
        if (h.Width <= 0 || h.Height <= 0 || h.Width > MaxDimension || h.Height > MaxDimension
            || (h.Width % 4) != 0 || (h.Height % 4) != 0)
            throw new InvalidDataException($"Invalid NTC1 dimensions {h.Width}x{h.Height}.");
        if (h.MicroChannels == 0 || h.FineChannels == 0 || h.CoarseChannels == 0 || h.HiddenChannels == 0)
            throw new InvalidDataException("Invalid NTC1 channel counts in header.");
    }

    private static void ValidateHeaderPayload(NtcContainerHeader h, int blobLength)
    {
        if (!Enum.IsDefined(h.Compression))
            throw new InvalidDataException($"Unsupported NTC1 compression mode {(byte)h.Compression}.");
        if (!float.IsFinite(h.ScaleMicro) || !float.IsFinite(h.ScaleFine) || !float.IsFinite(h.ScaleCoarse))
            throw new InvalidDataException("Invalid non-finite NTC1 scale in header.");
        long payloadStart = HeaderBytes + 4L;
        if (h.MlpPayloadBytes < 0 || h.GridPayloadBytes < 0 || payloadStart + h.MlpPayloadBytes + h.GridPayloadBytes != blobLength)
            throw new InvalidDataException("NTC1 payload length mismatch.");
    }

    private static (int NMicro, int NFine, int NCoarse, int BMicro, int BFine, int BCoarse) ComputeGridLayout(NtcContainerHeader h)
    {
        long nMicro = (long)h.MicroChannels * h.Width * h.Height;
        long nFine = (long)h.FineChannels * (h.Width / 2) * (h.Height / 2);
        long nCoarse = (long)h.CoarseChannels * (h.Width / 4) * (h.Height / 4);
        if (nMicro <= 0 || nFine <= 0 || nCoarse <= 0 || nMicro > int.MaxValue || nFine > int.MaxValue || nCoarse > int.MaxValue)
            throw new InvalidDataException("NTC1 grid element count exceeds supported bounds.");
        long bMicro = (nMicro + 4) / 5;
        long bFine = ((nFine + 7) / 8) * 3;
        long bCoarse = (nCoarse + 1) / 2;
        if (bMicro + bFine + bCoarse > int.MaxValue)
            throw new InvalidDataException("NTC1 grid byte length exceeds supported bounds.");
        return ((int)nMicro, (int)nFine, (int)nCoarse, (int)bMicro, (int)bFine, (int)bCoarse);
    }

    private static byte[] Compress(byte[] raw, Gnmp2PayloadCompression mode, Func<byte[], byte[]>? custom)
    {
        if (custom != null) return custom(raw);
        if (mode == Gnmp2PayloadCompression.None) return raw;
        if (mode != Gnmp2PayloadCompression.Brotli)
            throw new NotSupportedException($"Payload compression mode {mode} requires a custom codec delegate.");
        using var ms = new MemoryStream();
        using (var br = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            br.Write(raw, 0, raw.Length);
        return ms.ToArray();
    }

    private static byte[] Decompress(byte[] comp, Gnmp2PayloadCompression mode, Func<byte[], byte[]>? custom)
    {
        if (custom != null) return custom(comp);
        if (mode == Gnmp2PayloadCompression.None) return comp;
        if (mode != Gnmp2PayloadCompression.Brotli)
            throw new NotSupportedException($"Payload compression mode {mode} requires a custom codec delegate.");
        using var input = new MemoryStream(comp);
        using var br = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        br.CopyTo(output);
        return output.ToArray();
    }
}
