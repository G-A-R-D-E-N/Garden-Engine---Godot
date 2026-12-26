using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace OpenCommonwealth.Services.Compression;

public enum AudioCompressionMode : byte
{
    LosslessDeltaBrotli = 1,
    ImaAdpcm = 2,
    NativeXwm = 3,
}

public readonly record struct DecodedNativeAudio(
    byte[] Pcm16,
    int SampleRate,
    int Channels);

public delegate DecodedNativeAudio NativeXwmDecoder(ReadOnlySpan<byte> xwmBytes);

public readonly record struct GfuzHeader(
    ushort Version,
    AudioCompressionMode Codec,
    byte Channels,
    int SampleRate,
    int FrameCount,
    int BlockFrames,
    int AudioBytes,
    int LipBytes,
    uint PayloadCrc32);

public readonly record struct DecodedGfuz(
    byte[] Pcm16,
    int SampleRate,
    int Channels,
    int FrameCount,
    byte[]? LipPayload,
    AudioCompressionMode Codec);

public static class AudioArchiveCodec
{
    private const ushort FormatVersion = 1;
    private const int HeaderSize = 32;

    private static readonly int[] ImaIndexTable =
    [
        -1, -1, -1, -1, 2, 4, 6, 8,
        -1, -1, -1, -1, 2, 4, 6, 8,
    ];

    private static readonly int[] ImaStepTable =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
        19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
        50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
        130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
        337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
        876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
        2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
        5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
        15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];

    public static bool TryReadHeader(ReadOnlySpan<byte> data, out GfuzHeader header)
    {
        header = default;
        if (data.Length < HeaderSize
            || data[0] != (byte)'G'
            || data[1] != (byte)'F'
            || data[2] != (byte)'U'
            || data[3] != (byte)'Z')
            return false;

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4));
        var codec = (AudioCompressionMode)data[6];
        byte channels = data[7];
        int sampleRate = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8));
        int frameCount = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12));
        int blockFrames = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(16));
        int audioBytes = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20));
        int lipBytes = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(24));
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28));

        bool validCodec = codec is AudioCompressionMode.LosslessDeltaBrotli
            or AudioCompressionMode.ImaAdpcm
            or AudioCompressionMode.NativeXwm;
        bool validFrames = codec == AudioCompressionMode.NativeXwm
            ? frameCount >= 0 && audioBytes > 0
            : frameCount > 0 && audioBytes >= 0;

        if (version != FormatVersion
            || !validCodec
            || channels is < 1 or > 2
            || sampleRate <= 0
            || !validFrames
            || blockFrames <= 0
            || lipBytes < 0
            || (long)HeaderSize + audioBytes + lipBytes > data.Length)
            return false;

        header = new GfuzHeader(version, codec, channels, sampleRate, frameCount, blockFrames, audioBytes, lipBytes, crc);
        return true;
    }

    public static DecodedGfuz DecodeGfuz(ReadOnlySpan<byte> data) =>
        DecodeGfuz(data, null);

    public static DecodedGfuz DecodeGfuz(ReadOnlySpan<byte> data, NativeXwmDecoder? xwmDecoder)
    {
        if (!TryReadHeader(data, out var header))
            throw new InvalidDataException("Invalid or truncated GFUZ container header.");

        var audioSpan = data.Slice(HeaderSize, header.AudioBytes);
        var lipSpan = data.Slice(HeaderSize + header.AudioBytes, header.LipBytes);
        if (ComputePayloadCrc32(audioSpan, lipSpan) != header.PayloadCrc32)
            throw new InvalidDataException("GFUZ payload CRC32 mismatch.");

        byte[]? lip = header.LipBytes > 0 ? DecompressBrotli(lipSpan) : null;
        if (header.Codec == AudioCompressionMode.NativeXwm)
            return DecodeNativeXwm(audioSpan, lip, header.Codec, xwmDecoder);

        byte[] pcm = header.Codec == AudioCompressionMode.ImaAdpcm
            ? DecodeImaAdpcm(audioSpan, header.Channels, header.FrameCount, header.BlockFrames)
            : DecodeLosslessDeltaBrotli(audioSpan, header.Channels, header.FrameCount);
        return new DecodedGfuz(pcm, header.SampleRate, header.Channels, header.FrameCount, lip, header.Codec);
    }

    private static DecodedGfuz DecodeNativeXwm(
        ReadOnlySpan<byte> audioSpan,
        byte[]? lip,
        AudioCompressionMode codec,
        NativeXwmDecoder? xwmDecoder)
    {
        if (xwmDecoder is null)
            throw new InvalidDataException("GFUZ entry uses NativeXwm codec and requires a native XWMA decoder.");
        var native = xwmDecoder(audioSpan);
        if (native.Channels is < 1 or > 2 || native.SampleRate <= 0)
            throw new InvalidDataException($"Decoded NativeXwm returned unsupported format ({native.Channels}ch {native.SampleRate}Hz).");
        int bytesPerFrame = native.Channels * 2;
        if (native.Pcm16 is null || native.Pcm16.Length == 0 || (native.Pcm16.Length % bytesPerFrame) != 0)
            throw new InvalidDataException("Decoded NativeXwm returned empty or unaligned PCM16 payload.");
        int frameCount = native.Pcm16.Length / bytesPerFrame;
        return new DecodedGfuz(native.Pcm16, native.SampleRate, native.Channels, frameCount, lip, codec);
    }

    public static byte[]? ExtractLip(ReadOnlySpan<byte> data)
    {
        if (!TryReadHeader(data, out var header) || header.LipBytes == 0)
            return null;
        var audioSpan = data.Slice(HeaderSize, header.AudioBytes);
        var lipSpan = data.Slice(HeaderSize + header.AudioBytes, header.LipBytes);
        if (ComputePayloadCrc32(audioSpan, lipSpan) != header.PayloadCrc32)
            return null;
        return DecompressBrotli(lipSpan);
    }

    private static byte[] DecodeLosslessDeltaBrotli(ReadOnlySpan<byte> encoded, int channels, int frameCount)
    {
        byte[] deltas = DecompressBrotli(encoded);
        int expected = frameCount * channels * 2;
        if (deltas.Length != expected)
            throw new InvalidDataException($"Decoded lossless PCM size {deltas.Length} does not match expected {expected}.");

        Span<int> prev = stackalloc int[2];
        for (int f = 0; f < frameCount; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                int offset = (f * channels + c) * 2;
                short diff = BinaryPrimitives.ReadInt16LittleEndian(deltas.AsSpan(offset));
                short sample = unchecked((short)(prev[c] + diff));
                prev[c] = sample;
                BinaryPrimitives.WriteInt16LittleEndian(deltas.AsSpan(offset), sample);
            }
        }
        return deltas;
    }

    private static byte[] DecodeImaAdpcm(ReadOnlySpan<byte> encoded, int channels, int totalFrames, int blockFrames)
    {
        var pcm = new byte[totalFrames * channels * 2];
        Span<int> predictor = stackalloc int[2];
        Span<int> stepIndex = stackalloc int[2];
        int src = 0;

        for (int blockStart = 0; blockStart < totalFrames; blockStart += blockFrames)
        {
            int count = Math.Min(blockFrames, totalFrames - blockStart);
            for (int c = 0; c < channels; c++)
            {
                if (src + 4 > encoded.Length)
                    throw new InvalidDataException("Truncated IMA-ADPCM block header.");
                short first = BinaryPrimitives.ReadInt16LittleEndian(encoded.Slice(src));
                int idx = Math.Clamp((int)encoded[src + 2], 0, 88);
                src += 4;
                predictor[c] = first;
                stepIndex[c] = idx;
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((blockStart * channels + c) * 2), first);
            }

            bool highNibble = false;
            byte currentByte = 0;
            for (int f = 1; f < count; f++)
            {
                int frame = blockStart + f;
                for (int c = 0; c < channels; c++)
                {
                    int nib;
                    if (!highNibble)
                    {
                        if (src >= encoded.Length)
                            throw new InvalidDataException("Truncated IMA-ADPCM payload.");
                        currentByte = encoded[src++];
                        nib = currentByte & 0x0F;
                        highNibble = true;
                    }
                    else
                    {
                        nib = (currentByte >> 4) & 0x0F;
                        highNibble = false;
                    }
                    short sample = DecodeImaNibble(nib, ref predictor[c], ref stepIndex[c]);
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((frame * channels + c) * 2), sample);
                }
            }
        }
        return pcm;
    }

    private static short DecodeImaNibble(int nibble, ref int predictor, ref int stepIndex)
    {
        int step = ImaStepTable[stepIndex];
        int delta = step >> 3;
        if ((nibble & 4) != 0) delta += step;
        if ((nibble & 2) != 0) delta += step >> 1;
        if ((nibble & 1) != 0) delta += step >> 2;
        predictor = Math.Clamp(predictor + ((nibble & 8) != 0 ? -delta : delta), short.MinValue, short.MaxValue);
        stepIndex = Math.Clamp(stepIndex + ImaIndexTable[nibble & 0x0F], 0, 88);
        return (short)predictor;
    }

    private static byte[] DecompressBrotli(ReadOnlySpan<byte> compressed)
    {
        using var input = new MemoryStream(compressed.ToArray());
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private static uint ComputePayloadCrc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, a);
        crc = UpdateCrc32(crc, b);
        return ~crc;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc;
    }
}
