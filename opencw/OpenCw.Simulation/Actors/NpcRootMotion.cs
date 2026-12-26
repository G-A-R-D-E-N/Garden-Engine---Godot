using System;
using System.Collections.Generic;

namespace OpenCommonwealth;

public readonly record struct RootMotionSample(float X, float Y, float Z, float W)
{
    public bool IsFinite => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z) && float.IsFinite(W);

    public float PlanarLength => MathF.Sqrt(X * X + Z * Z);

    public float YawRadians()
    {
        float yaw = MathF.Atan2(2f * (W * Y + X * Z), 1f - 2f * (Y * Y + Z * Z));
        return float.IsFinite(yaw) ? yaw : 0f;
    }

    public static RootMotionSample operator +(RootMotionSample a, RootMotionSample b) =>
        new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);

    public static RootMotionSample operator *(RootMotionSample a, float scale) =>
        new(a.X * scale, a.Y * scale, a.Z * scale, a.W * scale);
}

public sealed class RootMotionArc
{
    private readonly RootMotionSample[] _deltas;
    private readonly float[] _planar;

    public float LengthSeconds { get; }

    public int Count => _deltas.Length;

    private RootMotionArc(float lengthSeconds, RootMotionSample[] deltas, float[] planar)
    {
        LengthSeconds = lengthSeconds;
        _deltas = deltas;
        _planar = planar;
    }

    public static RootMotionArc? Create(float lengthSeconds, IReadOnlyList<RootMotionSample> deltas)
    {
        if (!float.IsFinite(lengthSeconds) || lengthSeconds <= 0f || deltas is null || deltas.Count == 0) return null;
        var samples = new RootMotionSample[deltas.Count];
        var planar = new float[deltas.Count];
        for (int i = 0; i < deltas.Count; i++)
        {
            if (!deltas[i].IsFinite || !float.IsFinite(deltas[i].PlanarLength)) return null;
            samples[i] = deltas[i];
            planar[i] = deltas[i].PlanarLength;
        }
        return new RootMotionArc(lengthSeconds, samples, planar);
    }

    public float TotalPlanarDistance
    {
        get
        {
            float total = 0f;
            foreach (float step in _planar) total += step;
            return total;
        }
    }

    public RootMotionSample Displacement(float start01, float span01)
    {
        var total = new RootMotionSample(0f, 0f, 0f, 0f);
        foreach (var (index, weight) in Segments(start01, span01)) total += _deltas[index] * weight;
        return total;
    }

    public RootMotionSample Once(float fromSeconds, float deltaSeconds)
    {
        float from = Math.Clamp(fromSeconds / LengthSeconds, 0f, 1f);
        float to = Math.Clamp((fromSeconds + deltaSeconds) / LengthSeconds, 0f, 1f);
        return to > from ? Displacement(from, to - from) : default;
    }

    public float PlanarDistance(float start01, float span01)
    {
        float total = 0f;
        foreach (var (index, weight) in Segments(start01, span01)) total += _planar[index] * weight;
        return total;
    }

    private IEnumerable<(int Index, float Weight)> Segments(float start01, float span01)
    {
        if (!float.IsFinite(start01) || !float.IsFinite(span01) || span01 <= 0f) yield break;
        float span = MathF.Min(span01, 1f);
        float from = start01 - MathF.Floor(start01);
        float begin = from * _deltas.Length;
        float end = begin + span * _deltas.Length;
        int first = (int)MathF.Floor(begin);
        int last = (int)MathF.Ceiling(end) - 1;
        for (int i = first; i <= last; i++)
        {
            float weight = MathF.Min(end, i + 1f) - MathF.Max(begin, i);
            if (weight > 0f) yield return (Mod(i), weight);
        }
    }

    private int Mod(int index)
    {
        int wrapped = index % _deltas.Length;
        return wrapped < 0 ? wrapped + _deltas.Length : wrapped;
    }
}

public static class LungeRoute
{
    private const float Slack = 0.001f;

    // Constraint: every waypoint must lie within Slack metres of the direct chord, or the direct step cuts a navmesh corner.
    public static bool IsStraight(IReadOnlyList<(float X, float Z)> path)
    {
        if (path.Count == 0) return false;
        float dx = path[^1].X - path[0].X, dz = path[^1].Z - path[0].Z;
        float lengthSq = dx * dx + dz * dz;
        for (int i = 1; i < path.Count - 1; i++)
        {
            float px = path[i].X - path[0].X, pz = path[i].Z - path[0].Z;
            float t = lengthSq > 0f ? Math.Clamp((px * dx + pz * dz) / lengthSq, 0f, 1f) : 0f;
            float ex = px - t * dx, ez = pz - t * dz;
            if (ex * ex + ez * ez > Slack * Slack) return false;
        }
        return true;
    }
}

public static class RootBoneLookup
{
    public static int IndexOf(IReadOnlyList<string> boneNames, IReadOnlyList<int> parentIndices)
    {
        if (boneNames is null || boneNames.Count == 0) return -1;
        for (int i = 0; i < boneNames.Count; i++)
        {
            int parent = parentIndices is not null && i < parentIndices.Count ? parentIndices[i] : 0;
            if (parent < 0) return i;
        }
        return 0;
    }
}
