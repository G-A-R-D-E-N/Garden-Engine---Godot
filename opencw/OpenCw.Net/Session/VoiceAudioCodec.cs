using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Net.Session;

public static class VoiceAudioCodec
{
    public const int DefaultSampleRateHz = 16000;
    public const int DefaultFrameSamples = 320;
    public const byte CodecIdImaAdpcm = 1;
    private const int HeaderBytes = 4;

    private static readonly int[] IndexTable =
    {
        -1, -1, -1, -1, 2, 4, 6, 8,
        -1, -1, -1, -1, 2, 4, 6, 8,
    };

    private static readonly int[] StepTable =
    {
        7, 8, 9, 10, 11, 12, 13, 14,
        16, 17, 19, 21, 23, 25, 28, 31,
        34, 37, 41, 45, 50, 55, 60, 66,
        73, 80, 88, 97, 107, 118, 130, 143,
        157, 173, 190, 209, 230, 253, 279, 307,
        337, 371, 408, 449, 494, 544, 598, 658,
        724, 796, 876, 963, 1060, 1166, 1282, 1411,
        1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
        3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
        7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
        15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794,
        32767,
    };

    public static byte[] EncodeImaAdpcm(ReadOnlySpan<short> pcm)
    {
        if (pcm.Length == 0)
        {
            return Array.Empty<byte>();
        }

        int encodedSamples = pcm.Length;
        int nibbleBytes = (encodedSamples + 1) / 2;
        var output = new byte[HeaderBytes + nibbleBytes];

        int predictor = pcm[0];
        int stepIndex = 0;

        output[0] = (byte)(predictor & 0xFF);
        output[1] = (byte)((predictor >> 8) & 0xFF);
        output[2] = (byte)stepIndex;
        output[3] = 0;

        int byteIndex = HeaderBytes;
        bool highNibble = false;
        byte packed = 0;

        for (int i = 0; i < encodedSamples; i++)
        {
            int sample = pcm[i];
            int step = StepTable[stepIndex];
            int diff = sample - predictor;
            int nibble = 0;
            if (diff < 0)
            {
                nibble = 8;
                diff = -diff;
            }

            int delta = step >> 3;
            if (diff >= step)
            {
                nibble |= 4;
                diff -= step;
                delta += step;
            }

            step >>= 1;
            if (diff >= step)
            {
                nibble |= 2;
                diff -= step;
                delta += step;
            }

            step >>= 1;
            if (diff >= step)
            {
                nibble |= 1;
                delta += step;
            }

            if ((nibble & 8) != 0)
            {
                predictor -= delta;
            }
            else
            {
                predictor += delta;
            }

            predictor = Math.Clamp(predictor, short.MinValue, short.MaxValue);
            stepIndex = Math.Clamp(stepIndex + IndexTable[nibble & 0x0F], 0, StepTable.Length - 1);

            if (!highNibble)
            {
                packed = (byte)(nibble & 0x0F);
                highNibble = true;
            }
            else
            {
                packed |= (byte)((nibble & 0x0F) << 4);
                output[byteIndex++] = packed;
                packed = 0;
                highNibble = false;
            }
        }

        if (highNibble && byteIndex < output.Length)
        {
            output[byteIndex] = packed;
        }

        return output;
    }

    public static short[] DecodeImaAdpcm(ReadOnlySpan<byte> encoded, int maxSamples = 1024)
    {
        if (encoded.Length < HeaderBytes || maxSamples <= 0)
        {
            return Array.Empty<short>();
        }

        int predictor = (short)(encoded[0] | (encoded[1] << 8));
        int stepIndex = Math.Clamp(encoded[2], 0, StepTable.Length - 1);
        int availableSamples = (encoded.Length - HeaderBytes) * 2;
        int sampleCount = Math.Min(availableSamples, maxSamples);
        var output = new short[sampleCount];

        int outIndex = 0;
        for (int i = HeaderBytes; i < encoded.Length && outIndex < sampleCount; i++)
        {
            byte packed = encoded[i];
            output[outIndex++] = DecodeNibble(packed & 0x0F, ref predictor, ref stepIndex);
            if (outIndex < sampleCount)
            {
                output[outIndex++] = DecodeNibble((packed >> 4) & 0x0F, ref predictor, ref stepIndex);
            }
        }

        return output;
    }

    public static float ComputeRms(ReadOnlySpan<short> pcm)
    {
        if (pcm.Length == 0)
        {
            return 0f;
        }

        double sumSq = 0.0;
        const double invScale = 1.0 / 32768.0;
        for (int i = 0; i < pcm.Length; i++)
        {
            double normalized = pcm[i] * invScale;
            sumSq += normalized * normalized;
        }

        return (float)Math.Sqrt(sumSq / pcm.Length);
    }

    private static short DecodeNibble(int nibble, ref int predictor, ref int stepIndex)
    {
        int step = StepTable[stepIndex];
        int delta = step >> 3;
        if ((nibble & 4) != 0)
        {
            delta += step;
        }
        if ((nibble & 2) != 0)
        {
            delta += step >> 1;
        }
        if ((nibble & 1) != 0)
        {
            delta += step >> 2;
        }

        if ((nibble & 8) != 0)
        {
            predictor -= delta;
        }
        else
        {
            predictor += delta;
        }

        predictor = Math.Clamp(predictor, short.MinValue, short.MaxValue);
        stepIndex = Math.Clamp(stepIndex + IndexTable[nibble & 0x0F], 0, StepTable.Length - 1);
        return (short)predictor;
    }
}

public sealed class VoiceActivityGate
{
    public const float DefaultThresholdRms = 0.015f;
    public const int DefaultHangoverFrames = 8;

    private int _hangoverRemaining;

    public float ThresholdRms { get; set; } = DefaultThresholdRms;

    public int HangoverFrames { get; set; } = DefaultHangoverFrames;

    public bool ShouldTransmit(ReadOnlySpan<short> pcm)
    {
        float rms = VoiceAudioCodec.ComputeRms(pcm);
        if (rms >= ThresholdRms)
        {
            _hangoverRemaining = Math.Max(0, HangoverFrames);
            return true;
        }

        if (_hangoverRemaining > 0)
        {
            _hangoverRemaining--;
            return true;
        }

        return false;
    }

    public void Reset()
    {
        _hangoverRemaining = 0;
    }
}

public sealed class VoiceJitterBuffer
{
    public const int MaxBufferedFrames = 8;
    private const int GapSkipThreshold = 3;

    private readonly object _sync = new();
    private readonly SortedDictionary<uint, short[]> _frames = new();
    private bool _hasPopped;
    private uint _expectedNextSequence;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _frames.Count;
            }
        }
    }

    public void Push(uint sequence, short[] pcm)
    {
        if (pcm is null || pcm.Length == 0)
        {
            return;
        }

        lock (_sync)
        {
            if (_hasPopped && sequence < _expectedNextSequence)
            {
                return;
            }

            _frames[sequence] = pcm;
            while (_frames.Count > MaxBufferedFrames)
            {
                uint oldestKey = GetSmallestKeyLocked();
                _frames.Remove(oldestKey);
                if (_hasPopped && oldestKey >= _expectedNextSequence)
                {
                    _expectedNextSequence = oldestKey + 1u;
                }
            }
        }
    }

    public bool TryPopNext(out short[] pcm)
    {
        pcm = Array.Empty<short>();
        lock (_sync)
        {
            if (_frames.Count == 0)
            {
                return false;
            }

            uint smallestKey = GetSmallestKeyLocked();
            if (!_hasPopped)
            {
                if (_frames.Count < GapSkipThreshold && smallestKey > 0u)
                {
                    return false;
                }

                _hasPopped = true;
                _expectedNextSequence = smallestKey;
            }

            if (_frames.TryGetValue(_expectedNextSequence, out var exact))
            {
                _frames.Remove(_expectedNextSequence);
                _expectedNextSequence++;
                pcm = exact;
                return true;
            }

            if (_frames.Count >= GapSkipThreshold)
            {
                pcm = _frames[smallestKey];
                _frames.Remove(smallestKey);
                _expectedNextSequence = smallestKey + 1u;
                return true;
            }

            return false;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _frames.Clear();
            _hasPopped = false;
            _expectedNextSequence = 0u;
        }
    }

    private uint GetSmallestKeyLocked()
    {
        foreach (var key in _frames.Keys)
        {
            return key;
        }

        return 0u;
    }
}
