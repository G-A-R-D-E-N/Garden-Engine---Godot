using System.Numerics;

namespace OpenCommonwealth;

public sealed record PackageFlight(float HeightMeters = 0f, float RingMeters = 0f, int Turn = 1)
{
    public Vector3 Station(Vector3 center) => center + new Vector3(0f, HeightMeters, 0f);

    /* Constraint: one call must never move further than reach. */
    public Vector3 Next(Vector3 from, Vector3 center, float reach)
    {
        if (!float.IsFinite(reach) || reach <= 0f) return from;
        var goal = Station(center);
        if (RingMeters > 0f)
        {
            var angle = MathF.Atan2(from.Z - goal.Z, from.X - goal.X) + Turn * reach / RingMeters;
            goal += new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * RingMeters;
        }
        var offset = goal - from;
        var length = offset.Length();
        if (!float.IsFinite(length) || length <= 0f) return from;
        return length <= reach ? goal : from + offset * (reach / length);
    }
}
