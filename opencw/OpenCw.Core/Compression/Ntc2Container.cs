using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.Services.Compression;

public enum Ntc2Tier : byte
{
    Hq = 1,
    Lite = 2,
    Ultra25Bpp = 3,
}

public enum Ntc2GridLayout : byte
{
    ChwPlanar = 0,
    HwcRgba16FArray = 1,
}

public readonly record struct Ntc2TierSpec(
    Ntc2Tier Tier,
    byte C0,
    byte C1,
    byte C2,
    ushort HiddenWidth,
    byte G0Layers,
    byte G1Layers,
    byte G2Layers);

public readonly record struct Ntc2Header(
    ushort Version,
    Ntc2Tier Tier,
    Ntc2GridLayout GridLayout,
    ushort Width,
    ushort Height,
    byte C0,
    byte C1,
    byte C2,
    ushort HiddenWidth,
    float Scale0,
    float Scale1,
    float Scale2,
    int MlpWeightBytes,
    int Grid0Bytes,
    int Grid1Bytes,
    int Grid2Bytes,
    uint PayloadCrc32);

public readonly record struct Ntc2MaterialPayload(
    Ntc2Header Header,
    byte[] MlpWeightsFp16,
    sbyte[] Grid0,
    sbyte[] Grid1,
    sbyte[] Grid2);

public static class Ntc2Container
{
    public const ushort FormatVersion = 2;
    public const int HeaderSize = 48;
    public const int MaxMlpWeightBytes = 4 * 1024 * 1024;
    public const long MaxRawPayloadBytes = 256L * 1024L * 1024L;
    private static readonly byte[] Magic = [(byte)'N', (byte)'T', (byte)'C', (byte)'2'];

    private static readonly Dictionary<Ntc2Tier, Ntc2TierSpec> TierSpecs = new()
    {
        [Ntc2Tier.Hq] = new(Ntc2Tier.Hq, C0: 6, C1: 8, C2: 16, HiddenWidth: 64, G0Layers: 2, G1Layers: 2, G2Layers: 4),
        [Ntc2Tier.Lite] = new(Ntc2Tier.Lite, C0: 4, C1: 8, C2: 16, HiddenWidth: 64, G0Layers: 1, G1Layers: 2, G2Layers: 4),
        [Ntc2Tier.Ultra25Bpp] = new(Ntc2Tier.Ultra25Bpp, C0: 2, C1: 6, C2: 12, HiddenWidth: 64, G0Layers: 1, G1Layers: 2, G2Layers: 3),
    };

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static Ntc2TierSpec GetTierSpec(Ntc2Tier tier)
    {
        if (TierSpecs.TryGetValue(tier, out Ntc2TierSpec spec))
            return spec;
        throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unsupported NTC2 tier.");
    }

    public static byte[] Write(
        Ntc2Tier tier,
        int width,
        int height,
        float scale0,
        float scale1,
        float scale2,
        ReadOnlySpan<byte> mlpWeightsFp16,
        ReadOnlySpan<sbyte> grid0Chw,
        ReadOnlySpan<sbyte> grid1Chw,
        ReadOnlySpan<sbyte> grid2Chw,
        Ntc2GridLayout layout = Ntc2GridLayout.ChwPlanar)
    {
        if (!Enum.IsDefined(layout))
            throw new ArgumentOutOfRangeException(nameof(layout), layout, "Unsupported NTC2 grid layout.");
        Ntc2TierSpec spec = GetTierSpec(tier);
        ValidateDimensionsForWrite(width, height, spec, grid0Chw.Length, grid1Chw.Length, grid2Chw.Length);
        if (mlpWeightsFp16.Length == 0 || (mlpWeightsFp16.Length & 1) != 0 || mlpWeightsFp16.Length > MaxMlpWeightBytes)
            throw new ArgumentException($"MLP FP16 weight payload must be an even byte count in [2..{MaxMlpWeightBytes}].", nameof(mlpWeightsFp16));
        if (!float.IsFinite(scale0) || !float.IsFinite(scale1) || !float.IsFinite(scale2) || scale0 <= 0f || scale1 <= 0f || scale2 <= 0f)
            throw new ArgumentOutOfRangeException(nameof(scale0), "Quantization scales must be finite and strictly positive.");

        long rawLenLong = (long)mlpWeightsFp16.Length + grid0Chw.Length + grid1Chw.Length + grid2Chw.Length;
        if (rawLenLong > MaxRawPayloadBytes)
            throw new ArgumentException($"Raw NTC2 payload length {rawLenLong} exceeds cap {MaxRawPayloadBytes}.", nameof(grid0Chw));

        int rawLen = (int)rawLenLong;
        byte[] rawPayload = ArrayPool<byte>.Shared.Rent(rawLen);
        try
        {
            int off = 0;
            mlpWeightsFp16.CopyTo(rawPayload.AsSpan(off, mlpWeightsFp16.Length));
            off += mlpWeightsFp16.Length;
            CopySBytesToBytes(grid0Chw, rawPayload.AsSpan(off, grid0Chw.Length));
            off += grid0Chw.Length;
            CopySBytesToBytes(grid1Chw, rawPayload.AsSpan(off, grid1Chw.Length));
            off += grid1Chw.Length;
            CopySBytesToBytes(grid2Chw, rawPayload.AsSpan(off, grid2Chw.Length));

            byte[] result = CompressBrotliWithHeaderReserve(rawPayload.AsSpan(0, rawLen));
            var hdrMeta = new Ntc2WriteHeader
            {
                Tier = tier, Layout = layout, Width = (ushort)width, Height = (ushort)height, Spec = spec,
                Scale0 = scale0, Scale1 = scale1, Scale2 = scale2,
                MlpBytes = mlpWeightsFp16.Length, G0Bytes = grid0Chw.Length, G1Bytes = grid1Chw.Length,
            };
            WriteHeaderAndCrc(result, in hdrMeta);
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rawPayload);
        }
    }

    private readonly struct Ntc2WriteHeader
    {
        public Ntc2Tier Tier { get; init; }
        public Ntc2GridLayout Layout { get; init; }
        public ushort Width { get; init; }
        public ushort Height { get; init; }
        public Ntc2TierSpec Spec { get; init; }
        public float Scale0 { get; init; }
        public float Scale1 { get; init; }
        public float Scale2 { get; init; }
        public int MlpBytes { get; init; }
        public int G0Bytes { get; init; }
        public int G1Bytes { get; init; }
    }

    private static void WriteHeaderAndCrc(byte[] result, in Ntc2WriteHeader meta)
    {
        Span<byte> hdr = result.AsSpan(0, HeaderSize);
        Magic.CopyTo(hdr);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(4, 2), FormatVersion);
        hdr[6] = (byte)meta.Tier;
        hdr[7] = (byte)meta.Layout;
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(8, 2), meta.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(10, 2), meta.Height);
        hdr[12] = meta.Spec.C0;
        hdr[13] = meta.Spec.C1;
        hdr[14] = meta.Spec.C2;
        hdr[15] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(16, 2), meta.Spec.HiddenWidth);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(18, 2), 0);
        BinaryPrimitives.WriteSingleLittleEndian(hdr.Slice(20, 4), meta.Scale0);
        BinaryPrimitives.WriteSingleLittleEndian(hdr.Slice(24, 4), meta.Scale1);
        BinaryPrimitives.WriteSingleLittleEndian(hdr.Slice(28, 4), meta.Scale2);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.Slice(32, 4), meta.MlpBytes);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.Slice(36, 4), meta.G0Bytes);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.Slice(40, 4), meta.G1Bytes);
        uint crc = ComputeHeaderAndPayloadCrc32(result.AsSpan(0, 44), result.AsSpan(HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(44, 4), crc);
    }

    public static Ntc2Header ReadHeader(ReadOnlySpan<byte> containerBytes)
    {
        if (containerBytes.Length < HeaderSize)
            throw new InvalidDataException($"NTC2 buffer too short ({containerBytes.Length} bytes).");
        if (!containerBytes.Slice(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Invalid NTC2 container magic.");

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(containerBytes.Slice(4, 2));
        if (version != FormatVersion)
            throw new InvalidDataException($"Unsupported NTC2 format version {version}.");

        Ntc2Tier tier = (Ntc2Tier)containerBytes[6];
        if (!Enum.IsDefined(tier) || !TierSpecs.TryGetValue(tier, out Ntc2TierSpec spec))
            throw new InvalidDataException($"Unsupported NTC2 tier {(byte)tier}.");

        Ntc2GridLayout layout = (Ntc2GridLayout)containerBytes[7];
        if (!Enum.IsDefined(layout))
            throw new InvalidDataException($"Unsupported NTC2 grid layout {(byte)layout}.");

        ushort width = BinaryPrimitives.ReadUInt16LittleEndian(containerBytes.Slice(8, 2));
        ushort height = BinaryPrimitives.ReadUInt16LittleEndian(containerBytes.Slice(10, 2));
        byte c0 = containerBytes[12];
        byte c1 = containerBytes[13];
        byte c2 = containerBytes[14];
        ushort hidden = BinaryPrimitives.ReadUInt16LittleEndian(containerBytes.Slice(16, 2));
        float scale0 = BinaryPrimitives.ReadSingleLittleEndian(containerBytes.Slice(20, 4));
        float scale1 = BinaryPrimitives.ReadSingleLittleEndian(containerBytes.Slice(24, 4));
        float scale2 = BinaryPrimitives.ReadSingleLittleEndian(containerBytes.Slice(28, 4));
        int mlpBytes = BinaryPrimitives.ReadInt32LittleEndian(containerBytes.Slice(32, 4));
        int g0Bytes = BinaryPrimitives.ReadInt32LittleEndian(containerBytes.Slice(36, 4));
        int g1Bytes = BinaryPrimitives.ReadInt32LittleEndian(containerBytes.Slice(40, 4));
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(containerBytes.Slice(44, 4));

        if (c0 != spec.C0 || c1 != spec.C1 || c2 != spec.C2 || hidden != spec.HiddenWidth)
            throw new InvalidDataException("NTC2 header channel/MLP dimensions do not match tier contract.");
        if (width < 8 || height < 8 || (width & 7) != 0 || (height & 7) != 0)
            throw new InvalidDataException($"Invalid NTC2 dimensions {width}x{height}.");
        if (!float.IsFinite(scale0) || !float.IsFinite(scale1) || !float.IsFinite(scale2) || scale0 <= 0f || scale1 <= 0f || scale2 <= 0f)
            throw new InvalidDataException("Invalid NTC2 quantization scales.");
        if (mlpBytes <= 0 || (mlpBytes & 1) != 0 || mlpBytes > MaxMlpWeightBytes)
            throw new InvalidDataException($"Invalid NTC2 MLP payload length {mlpBytes}.");

        long exp0 = (long)spec.C0 * (width >> 1) * (height >> 1);
        long exp1 = (long)spec.C1 * (width >> 2) * (height >> 2);
        long exp2 = (long)spec.C2 * (width >> 3) * (height >> 3);
        if (g0Bytes != exp0 || g1Bytes != exp1 || exp2 > int.MaxValue)
            throw new InvalidDataException("NTC2 header grid byte counts do not match dimensions.");

        long totalRaw = (long)mlpBytes + exp0 + exp1 + exp2;
        if (totalRaw > MaxRawPayloadBytes)
            throw new InvalidDataException($"NTC2 raw payload size {totalRaw} exceeds maximum {MaxRawPayloadBytes}.");

        return new Ntc2Header(
            version,
            tier,
            layout,
            width,
            height,
            c0,
            c1,
            c2,
            hidden,
            scale0,
            scale1,
            scale2,
            mlpBytes,
            g0Bytes,
            g1Bytes,
            (int)exp2,
            crc);
    }

    public static Ntc2MaterialPayload Read(ReadOnlySpan<byte> containerBytes)
    {
        Ntc2Header header = ReadHeader(containerBytes);
        ReadOnlySpan<byte> compressed = containerBytes.Slice(HeaderSize);
        uint actualCrc = ComputeHeaderAndPayloadCrc32(containerBytes.Slice(0, 44), compressed);
        if (actualCrc != header.PayloadCrc32)
            throw new InvalidDataException($"NTC2 header/payload CRC32 mismatch (expected 0x{header.PayloadCrc32:X8}, got 0x{actualCrc:X8}).");

        long expectedRawLong = (long)header.MlpWeightBytes + header.Grid0Bytes + header.Grid1Bytes + header.Grid2Bytes;
        if (expectedRawLong <= 0 || expectedRawLong > MaxRawPayloadBytes)
            throw new InvalidDataException($"NTC2 expected payload size {expectedRawLong} is out of bounds.");

        int expectedRaw = (int)expectedRawLong;
        byte[] raw = ArrayPool<byte>.Shared.Rent(expectedRaw);
        try
        {
            DecompressBrotliBounded(compressed, raw.AsSpan(0, expectedRaw));

            int off = 0;
            byte[] mlp = raw.AsSpan(off, header.MlpWeightBytes).ToArray();
            off += header.MlpWeightBytes;
            sbyte[] g0 = CopyBytesToSBytes(raw.AsSpan(off, header.Grid0Bytes));
            off += header.Grid0Bytes;
            sbyte[] g1 = CopyBytesToSBytes(raw.AsSpan(off, header.Grid1Bytes));
            off += header.Grid1Bytes;
            sbyte[] g2 = CopyBytesToSBytes(raw.AsSpan(off, header.Grid2Bytes));

            return new Ntc2MaterialPayload(header, mlp, g0, g1, g2);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
        }
    }

    public static Half[] PackChwToHwcRgba16F(
        ReadOnlySpan<sbyte> chwGrid,
        int channels,
        int gridWidth,
        int gridHeight,
        float scale)
    {
        if (channels <= 0 || gridWidth <= 0 || gridHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(channels), "Grid dimensions must be positive.");
        int plane = gridWidth * gridHeight;
        if (chwGrid.Length != channels * plane)
            throw new ArgumentException($"Expected {channels * plane} CHW elements, got {chwGrid.Length}.", nameof(chwGrid));

        int layers = (channels + 3) >> 2;
        Half[] hwc = new Half[layers * plane * 4];
        for (int l = 0; l < layers; l++)
        {
            int cBase = l << 2;
            int layerBase = l * plane * 4;
            for (int p = 0; p < plane; p++)
            {
                int dst = layerBase + (p << 2);
                for (int k = 0; k < 4; k++)
                {
                    int c = cBase + k;
                    hwc[dst + k] = c < channels
                        ? (Half)(chwGrid[c * plane + p] * scale)
                        : (Half)0.0f;
                }
            }
        }

        return hwc;
    }

    public static sbyte[] UnpackHwcRgba16FToChw(
        ReadOnlySpan<Half> hwcArray,
        int channels,
        int gridWidth,
        int gridHeight,
        float scale)
    {
        if (channels <= 0 || gridWidth <= 0 || gridHeight <= 0 || scale <= 0f)
            throw new ArgumentOutOfRangeException(nameof(channels), "Grid dimensions and scale must be positive.");
        int plane = gridWidth * gridHeight;
        int layers = (channels + 3) >> 2;
        int expected = layers * plane * 4;
        if (hwcArray.Length != expected)
            throw new ArgumentException($"Expected {expected} HWC RGBA16F elements, got {hwcArray.Length}.", nameof(hwcArray));

        sbyte[] chw = new sbyte[channels * plane];
        float invScale = 1.0f / scale;
        for (int l = 0; l < layers; l++)
        {
            int cBase = l << 2;
            int layerBase = l * plane * 4;
            for (int p = 0; p < plane; p++)
            {
                int src = layerBase + (p << 2);
                for (int k = 0; k < 4; k++)
                {
                    int c = cBase + k;
                    if (c >= channels)
                        break;
                    int q = (int)MathF.Round((float)hwcArray[src + k] * invScale);
                    chw[c * plane + p] = (sbyte)Math.Clamp(q, sbyte.MinValue, sbyte.MaxValue);
                }
            }
        }

        return chw;
    }

    private static void ValidateDimensionsForWrite(int width, int height, Ntc2TierSpec spec, int g0Len, int g1Len, int g2Len)
    {
        if (width < 8 || height < 8 || (width & 7) != 0 || (height & 7) != 0 || width > ushort.MaxValue || height > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "Width and height must be multiples of 8 in [8..65535].");

        long exp0 = (long)spec.C0 * (width >> 1) * (height >> 1);
        long exp1 = (long)spec.C1 * (width >> 2) * (height >> 2);
        long exp2 = (long)spec.C2 * (width >> 3) * (height >> 3);
        if (g0Len != exp0)
            throw new ArgumentException($"Grid0 length {g0Len} does not match expected {exp0}.", nameof(g0Len));
        if (g1Len != exp1)
            throw new ArgumentException($"Grid1 length {g1Len} does not match expected {exp1}.", nameof(g1Len));
        if (g2Len != exp2)
            throw new ArgumentException($"Grid2 length {g2Len} does not match expected {exp2}.", nameof(g2Len));
    }

    private static void CopySBytesToBytes(ReadOnlySpan<sbyte> src, Span<byte> dst) =>
        MemoryMarshal.Cast<sbyte, byte>(src).CopyTo(dst);

    private static sbyte[] CopyBytesToSBytes(ReadOnlySpan<byte> src)
    {
        sbyte[] dst = new sbyte[src.Length];
        MemoryMarshal.Cast<byte, sbyte>(src).CopyTo(dst);
        return dst;
    }

    private static byte[] CompressBrotliWithHeaderReserve(ReadOnlySpan<byte> raw)
    {
        using var ms = new MemoryStream(HeaderSize + Math.Max(64, raw.Length >> 1));
        Span<byte> headerReserve = stackalloc byte[HeaderSize];
        ms.Write(headerReserve);
        using (var brotli = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            brotli.Write(raw);
        return ms.ToArray();
    }

    private static void DecompressBrotliBounded(ReadOnlySpan<byte> compressed, Span<byte> destination)
    {
        using var decoder = new BrotliDecoder();
        ReadOnlySpan<byte> src = compressed;
        int total = 0;
        while (true)
        {
            OperationStatus status = decoder.Decompress(src, destination.Slice(total), out int consumed, out int written);
            src = src.Slice(consumed);
            total += written;
            if (status == OperationStatus.Done)
                break;
            if (status == OperationStatus.DestinationTooSmall)
                throw new InvalidDataException($"NTC2 decompressed payload exceeds declared {destination.Length} bytes.");
            if (status == OperationStatus.NeedMoreData || (consumed == 0 && written == 0))
                throw new InvalidDataException($"NTC2 decompressed payload truncated at {total} of {destination.Length} bytes.");
            throw new InvalidDataException("NTC2 Brotli payload is corrupt.");
        }
        if (total != destination.Length)
            throw new InvalidDataException($"NTC2 decompressed payload truncated at {total} of {destination.Length} bytes.");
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

    private static uint ComputeHeaderAndPayloadCrc32(ReadOnlySpan<byte> headerPrefix, ReadOnlySpan<byte> payload)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < headerPrefix.Length; i++)
            crc = Crc32Table[(crc ^ headerPrefix[i]) & 0xFFu] ^ (crc >> 8);
        for (int i = 0; i < payload.Length; i++)
            crc = Crc32Table[(crc ^ payload[i]) & 0xFFu] ^ (crc >> 8);
        return ~crc;
    }
}
