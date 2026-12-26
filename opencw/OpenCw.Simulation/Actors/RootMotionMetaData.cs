using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public static class RootMotionPacking
{
    public static float[] FromSamples(IReadOnlyList<RootMotionSample> deltas, float lengthSeconds)
    {
        if (deltas is null || deltas.Count == 0 || !float.IsFinite(lengthSeconds) || lengthSeconds <= 0f) return [];
        var packed = new float[1 + deltas.Count * 4];
        packed[0] = lengthSeconds;
        for (int i = 0; i < deltas.Count; i++)
        {
            if (!deltas[i].IsFinite) return [];
            packed[1 + i * 4] = deltas[i].X;
            packed[2 + i * 4] = deltas[i].Y;
            packed[3 + i * 4] = deltas[i].Z;
            packed[4 + i * 4] = deltas[i].W;
        }
        return packed;
    }

    public static RootMotionArc? ToArc(IReadOnlyList<float> packed)
    {
        if (packed is null || packed.Count < 5 || (packed.Count - 1) % 4 != 0) return null;
        var samples = new List<RootMotionSample>((packed.Count - 1) / 4);
        for (int i = 1; i + 3 < packed.Count; i += 4) samples.Add(new RootMotionSample(packed[i], packed[i + 1], packed[i + 2], packed[i + 3]));
        return RootMotionArc.Create(packed[0], samples);
    }
}
