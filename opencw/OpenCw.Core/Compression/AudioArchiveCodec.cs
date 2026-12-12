using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace OpenCommonwealth.Services.Compression;

public enum AudioCompressionMode : byte
{
    LosslessDeltaBrotli = 1,
    ImaAdpcm = 2,
}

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
    public const int DefaultAdpcmBlockFrames = 1024;
    private const ushort FormatVersion = 1;
    private const int HeaderSize = 32;
    private static readonly byte[] Magic = [(byte)'G', (byte)'F', (byte)'U', (byte)'Z'];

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

    public static byte[] EncodeGfuz(
        ReadOnlySpan<byte> pcm16,
        int sampleRate,
        int channels,
        AudioCompressionMode codec,
        ReadOnlySpan<byte> lipPayload = default,
        int blockFrames = DefaultAdpcmBlockFrames)
    {
        if (channels is < 1 or > 2)
            throw new ArgumentOutOfRangeException(nameof(channels), "Only mono (1) and stereo (2) PCM16 are supported.");
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Sample rate must be positive.");
        int bytesPerFrame = channels * 2;
        if (pcm16.Length == 0 || (pcm16.Length % bytesPerFrame) != 0)
            throw new ArgumentException("PCM16 payload must contain whole frames.", nameof(pcm16));

        int frameCount = pcm16.Length / bytesPerFrame;
        int effectiveBlock = Math.Max(64, blockFrames);
        byte[] encodedAudio = codec == AudioCompressionMode.ImaAdpcm
            ? EncodeImaAdpcm(pcm16, channels, effectiveBlock)
            : EncodeLosslessDeltaBrotli(pcm16, channels);
        byte[] encodedLip = lipPayload.Length > 0 ? CompressBrotli(lipPayload) : Array.Empty<byte>();

        uint crc = ComputePayloadCrc32(encodedAudio, encodedLip);
        var output = new byte[HeaderSize + encodedAudio.Length + encodedLip.Length];
        Magic.CopyTo(output, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4), FormatVersion);
        output[6] = (byte)codec;
        output[7] = (byte)channels;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12), frameCount);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16), effectiveBlock);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(20), encodedAudio.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24), encodedLip.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(28), crc);
        Buffer.BlockCopy(encodedAudio, 0, output, HeaderSize, encodedAudio.Length);
        if (encodedLip.Length > 0)
            Buffer.BlockCopy(encodedLip, 0, output, HeaderSize + encodedAudio.Length, encodedLip.Length);
        return output;
    }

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

        if (version != FormatVersion
            || (codec != AudioCompressionMode.LosslessDeltaBrotli && codec != AudioCompressionMode.ImaAdpcm)
            || channels is < 1 or > 2
            || sampleRate <= 0
            || frameCount <= 0
            || blockFrames <= 0
            || audioBytes < 0
            || lipBytes < 0
            || (long)HeaderSize + audioBytes + lipBytes > data.Length)
            return false;

        header = new GfuzHeader(version, codec, channels, sampleRate, frameCount, blockFrames, audioBytes, lipBytes, crc);
        return true;
    }

    public static DecodedGfuz DecodeGfuz(ReadOnlySpan<byte> data)
    {
        if (!TryReadHeader(data, out var header))
            throw new InvalidDataException("Invalid or truncated GFUZ container header.");

        var audioSpan = data.Slice(HeaderSize, header.AudioBytes);
        var lipSpan = data.Slice(HeaderSize + header.AudioBytes, header.LipBytes);
        if (ComputePayloadCrc32(audioSpan, lipSpan) != header.PayloadCrc32)
            throw new InvalidDataException("GFUZ payload CRC32 mismatch.");

        byte[] pcm = header.Codec == AudioCompressionMode.ImaAdpcm
            ? DecodeImaAdpcm(audioSpan, header.Channels, header.FrameCount, header.BlockFrames)
            : DecodeLosslessDeltaBrotli(audioSpan, header.Channels, header.FrameCount);
        byte[]? lip = header.LipBytes > 0 ? DecompressBrotli(lipSpan) : null;
        return new DecodedGfuz(pcm, header.SampleRate, header.Channels, header.FrameCount, lip, header.Codec);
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

    private static byte[] EncodeLosslessDeltaBrotli(ReadOnlySpan<byte> pcm16, int channels)
    {
        int frameCount = pcm16.Length / (channels * 2);
        var deltas = new byte[pcm16.Length];
        Span<int> prev = stackalloc int[2];
        for (int f = 0; f < frameCount; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                int offset = (f * channels + c) * 2;
                short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice(offset));
                short diff = unchecked((short)(sample - prev[c]));
                prev[c] = sample;
                BinaryPrimitives.WriteInt16LittleEndian(deltas.AsSpan(offset), diff);
            }
        }
        return CompressBrotli(deltas);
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

    private static byte[] EncodeImaAdpcm(ReadOnlySpan<byte> pcm16, int channels, int blockFrames)
    {
        int totalFrames = pcm16.Length / (channels * 2);
        using var ms = new MemoryStream(pcm16.Length / 3 + 64);
        Span<int> predictor = stackalloc int[2];
        Span<int> stepIndex = stackalloc int[2];
        Span<byte> hdr = stackalloc byte[4];

        for (int blockStart = 0; blockStart < totalFrames; blockStart += blockFrames)
        {
            int count = Math.Min(blockFrames, totalFrames - blockStart);
            for (int c = 0; c < channels; c++)
            {
                short first = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice((blockStart * channels + c) * 2));
                predictor[c] = first;
                if (blockStart == 0)
                    stepIndex[c] = 0;
                BinaryPrimitives.WriteInt16LittleEndian(hdr, first);
                hdr[2] = (byte)stepIndex[c];
                hdr[3] = 0;
                ms.Write(hdr);
            }

            int nibbleCount = (count - 1) * channels;
            byte packed = 0;
            bool highNibble = false;
            for (int f = 1; f < count; f++)
            {
                int frame = blockStart + f;
                for (int c = 0; c < channels; c++)
                {
                    short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm16.Slice((frame * channels + c) * 2));
                    int nib = EncodeImaNibble(sample, ref predictor[c], ref stepIndex[c]);
                    if (!highNibble)
                    {
                        packed = (byte)(nib & 0x0F);
                        highNibble = true;
                    }
                    else
                    {
                        packed |= (byte)((nib & 0x0F) << 4);
                        ms.WriteByte(packed);
                        highNibble = false;
                    }
                }
            }
            if (highNibble && nibbleCount > 0)
                ms.WriteByte(packed);
        }
        return ms.ToArray();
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

    private static int EncodeImaNibble(short sample, ref int predictor, ref int stepIndex)
    {
        int step = ImaStepTable[stepIndex];
        int diff = sample - predictor;
        int nibble = 0;
        if (diff < 0)
        {
            nibble = 8;
            diff = -diff;
        }
        int delta = step >> 3;
        if (diff >= step) { nibble |= 4; diff -= step; delta += step; }
        step >>= 1;
        if (diff >= step) { nibble |= 2; diff -= step; delta += step; }
        step >>= 1;
        if (diff >= step) { nibble |= 1; delta += step; }

        predictor = Math.Clamp(predictor + ((nibble & 8) != 0 ? -delta : delta), short.MinValue, short.MaxValue);
        stepIndex = Math.Clamp(stepIndex + ImaIndexTable[nibble], 0, 88);
        return nibble;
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

    private static byte[] CompressBrotli(ReadOnlySpan<byte> input)
    {
        using var ms = new MemoryStream(input.Length / 2 + 32);
        using (var brotli = new BrotliStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            brotli.Write(input);
        return ms.ToArray();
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
