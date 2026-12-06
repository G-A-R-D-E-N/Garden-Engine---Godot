namespace OpenCommonwealth.Services.WaterBuild;

public sealed record WaterEffectSurface(bool Additive, float[] Positions, int[] Indices, float[] Alpha, float[] Uv);

public static class WaterEffectGeometry
{
    public static bool IsFlat(WaterEffectSurface surface)
    {
        var (min, max) = Extent(surface.Positions);
        return max.Y - min.Y <= 0.1f;
    }

    public static double Area(WaterEffectSurface surface)
    {
        var (min, max) = Extent(surface.Positions);
        return (max.X - min.X) * (max.Z - min.Z);
    }

    public static ((double X, double Y, double Z) Min, (double X, double Y, double Z) Max) Extent(float[] positions)
    {
        var min = (X: (double)float.MaxValue, Y: (double)float.MaxValue, Z: (double)float.MaxValue);
        var max = (X: -(double)float.MaxValue, Y: -(double)float.MaxValue, Z: -(double)float.MaxValue);
        for (int i = 0; i + 2 < positions.Length; i += 3)
        {
            min = (Math.Min(min.X, positions[i]), Math.Min(min.Y, positions[i + 1]), Math.Min(min.Z, positions[i + 2]));
            max = (Math.Max(max.X, positions[i]), Math.Max(max.Y, positions[i + 1]), Math.Max(max.Z, positions[i + 2]));
        }
        return (min, max);
    }
}
