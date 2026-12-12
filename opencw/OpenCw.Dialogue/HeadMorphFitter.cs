namespace OpenCommonwealth.Services.Audio
{
using System;

public sealed record HeadMorphFit(int[] SourceVertex, int[] Axis, int[] Sign, float MeanResidual)
{
    public float[] Expand(ReadOnlySpan<float> triValues)
    {
        var result = new float[SourceVertex.Length * 3];
        for (int v = 0; v < SourceVertex.Length; v++)
            for (int a = 0; a < 3; a++)
                result[v * 3 + a] = Sign[a] * triValues[SourceVertex[v] * 3 + Axis[a]];
        return result;
    }
}

public static class HeadMorphFitter
{
    public const float MaxMeanResidual = 0.015f;
    public const float MaxDuplicateGap = 0.002f;

    private static readonly (int[] Axis, int[] Sign)[] Frames = BuildFrames();

    public static HeadMorphFit? Fit(ReadOnlySpan<float> part, ReadOnlySpan<float> tri)
    {
        int partCount = part.Length / 3, triCount = tri.Length / 3;
        if (triCount == 0 || partCount < triCount || part.Length % 3 != 0 || tri.Length % 3 != 0) return null;
        HeadMorphFit? best = null;
        foreach (var (axis, sign) in Frames)
        {
            float residual = MeanResidual(part, tri, triCount, axis, sign);
            if (best is null || residual < best.MeanResidual) best = new HeadMorphFit([], axis, sign, residual);
        }
        if (best is null || !(best.MeanResidual <= MaxMeanResidual)) return null;
        var source = new int[partCount];
        for (int v = 0; v < triCount; v++) source[v] = v;
        for (int v = triCount; v < partCount; v++)
        {
            int nearest = -1;
            float gap = float.MaxValue;
            for (int i = 0; i < triCount; i++)
            {
                float dx = part[v * 3] - part[i * 3], dy = part[v * 3 + 1] - part[i * 3 + 1], dz = part[v * 3 + 2] - part[i * 3 + 2];
                float d = dx * dx + dy * dy + dz * dz;
                if (d < gap) { gap = d; nearest = i; }
            }
            if (nearest < 0 || MathF.Sqrt(gap) > MaxDuplicateGap) return null;
            source[v] = nearest;
        }
        return best with { SourceVertex = source };
    }

    private static float MeanResidual(ReadOnlySpan<float> part, ReadOnlySpan<float> tri, int count, int[] axis, int[] sign)
    {
        Span<double> shift = stackalloc double[3];
        shift.Clear();
        for (int v = 0; v < count; v++)
            for (int a = 0; a < 3; a++)
                shift[a] += part[v * 3 + a] - sign[a] * tri[v * 3 + axis[a]];
        for (int a = 0; a < 3; a++) shift[a] /= count;
        double sum = 0;
        for (int v = 0; v < count; v++)
        {
            double sq = 0;
            for (int a = 0; a < 3; a++)
            {
                double d = part[v * 3 + a] - sign[a] * tri[v * 3 + axis[a]] - shift[a];
                sq += d * d;
            }
            sum += Math.Sqrt(sq);
        }
        return (float)(sum / count);
    }

    private static (int[] Axis, int[] Sign)[] BuildFrames()
    {
        var frames = new System.Collections.Generic.List<(int[], int[])>();
        int[][] perms = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];
        int[] parity = [1, -1, -1, 1, 1, -1];
        for (int p = 0; p < perms.Length; p++)
            for (int bits = 0; bits < 8; bits++)
            {
                int[] sign = [(bits & 1) != 0 ? -1 : 1, (bits & 2) != 0 ? -1 : 1, (bits & 4) != 0 ? -1 : 1];
                if (parity[p] * sign[0] * sign[1] * sign[2] == 1) frames.Add((perms[p], sign));
            }
        return frames.ToArray();
    }
}

public static class HeadMorphSources
{
    private const string Assets = "Meshes/Actors/Character/CharacterAssets/";

    public static string? TriPathFor(string partName)
    {
        if (partName.Equals("MaleHeadHuman", StringComparison.OrdinalIgnoreCase)) return Assets + "BaseMaleHead.tri";
        if (partName.Equals("FemaleHeadHuman", StringComparison.OrdinalIgnoreCase)) return Assets + "BaseFemaleHead.tri";
        if (partName.StartsWith("MaleMouthHumanoid", StringComparison.OrdinalIgnoreCase)) return Assets + "FaceParts/MouthHuman.tri";
        if (partName.StartsWith("FemaleMouthHumanoid", StringComparison.OrdinalIgnoreCase)) return Assets + "FaceParts/FemaleMouth.tri";
        return null;
    }
}
}
