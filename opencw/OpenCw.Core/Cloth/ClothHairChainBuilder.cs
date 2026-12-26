using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Cloth;

public static class ClothHairChainBuilder
{
    public static (string[] BoneNames, int[] Parents, float[] RestSegmentLengthsMeters) RestSegments(
        IReadOnlyList<string> boneNames,
        IReadOnlyList<int> parents,
        IReadOnlyList<ClothVec3> restTranslationsMeters)
    {
        ArgumentNullException.ThrowIfNull(boneNames);
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(restTranslationsMeters);
        int count = Math.Min(boneNames.Count, Math.Min(parents.Count, restTranslationsMeters.Count));
        var names = new string[count];
        var chainParents = new int[count];
        var lengths = new float[count];
        for (int i = 0; i < count; i++)
        {
            names[i] = boneNames[i] ?? string.Empty;
            chainParents[i] = parents[i];
            lengths[i] = RestLength(restTranslationsMeters[i]);
        }
        return (names, chainParents, lengths);
    }

    public static float RestLength(in ClothVec3 translation)
    {
        float length = translation.Length;
        return float.IsFinite(length) && length > 0f ? length : 0f;
    }

    public static (string BoneName, float Weight)[] WeightedBones(
        IReadOnlyList<string?> skinBoneNames,
        IReadOnlyList<int> boneIndices,
        IReadOnlyList<float> boneWeights)
    {
        ArgumentNullException.ThrowIfNull(skinBoneNames);
        ArgumentNullException.ThrowIfNull(boneIndices);
        ArgumentNullException.ThrowIfNull(boneWeights);
        int links = Math.Min(boneIndices.Count, boneWeights.Count);
        var totals = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < links; i++)
        {
            int index = boneIndices[i];
            float weight = boneWeights[i];
            if (index < 0 || index >= skinBoneNames.Count) continue;
            if (!float.IsFinite(weight) || weight <= 0f) continue;
            string? name = skinBoneNames[index];
            if (string.IsNullOrWhiteSpace(name)) continue;
            totals[name] = totals.TryGetValue(name, out float existing) ? existing + weight : weight;
        }
        var result = new List<(string, float)>(totals.Count);
        foreach (var pair in totals)
            result.Add((pair.Key, pair.Value));
        return result.ToArray();
    }

    public static HashSet<string> LagBones(
        IReadOnlyList<(string BoneName, float Weight)> weightedBones,
        IReadOnlyCollection<string> animatedBoneNames,
        float minBoneWeight)
    {
        ArgumentNullException.ThrowIfNull(weightedBones);
        ArgumentNullException.ThrowIfNull(animatedBoneNames);
        float threshold = float.IsFinite(minBoneWeight) ? Math.Clamp(minBoneWeight, 0f, 1f) : 0f;
        var animated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in animatedBoneNames)
            if (!string.IsNullOrWhiteSpace(name))
                animated.Add(name);
        var lag = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (boneName, weight) in weightedBones)
        {
            if (IsLagBone(boneName, weight, threshold, animated)) lag.Add(boneName);
        }
        return lag;
    }

    private static bool IsLagBone(string? boneName, float weight, float threshold, HashSet<string> animated) =>
        !string.IsNullOrWhiteSpace(boneName) && float.IsFinite(weight) && weight > threshold && !animated.Contains(boneName);

    public static ClothChain[] BuildLagChains(
        IReadOnlyList<string> skeletonBoneNames,
        IReadOnlyList<int> skeletonParents,
        IReadOnlyList<ClothVec3> restTranslationsMeters,
        IReadOnlyList<(string BoneName, float Weight)> weightedBones,
        IReadOnlyCollection<string> animatedBoneNames,
        ClothHairCalibration calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        var (names, parents, lengths) = RestSegments(skeletonBoneNames, skeletonParents, restTranslationsMeters);
        return BuildLagChains(names, parents, lengths, weightedBones, animatedBoneNames, calibration);
    }

    public static ClothChain[] BuildLagChains(
        IReadOnlyList<string> skeletonBoneNames,
        IReadOnlyList<int> skeletonParents,
        IReadOnlyList<float> restSegmentLengthsMeters,
        IReadOnlyList<(string BoneName, float Weight)> weightedBones,
        IReadOnlyCollection<string> animatedBoneNames,
        ClothHairCalibration calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        var lag = LagBones(weightedBones, animatedBoneNames, calibration.MinBoneWeight);
        if (lag.Count == 0) return [];
        var restLengths = new float[skeletonBoneNames.Count];
        for (int i = 0; i < restLengths.Length && i < restSegmentLengthsMeters.Count; i++)
            restLengths[i] = FiniteOrZero(restSegmentLengthsMeters[i]);
        var filtered = new List<(string BoneName, float Weight)>();
        foreach (var pair in weightedBones)
            if (lag.Contains(pair.BoneName))
                filtered.Add(pair);
        var built = ClothChainSolver.BuildChains(
            skeletonBoneNames, skeletonParents, filtered, restLengths,
            calibration.MinBoneWeight, calibration.MinChainLengthMeters,
            calibration.MaxSwingRadians, calibration.LinkMassKg, calibration.MaxChainDepth);
        return AnchoredChains(built, animatedBoneNames, calibration.MaxChainDepth);
    }

    private static ClothChain[] AnchoredChains(
        ClothChain[] built,
        IReadOnlyCollection<string> animatedBoneNames,
        int maxChainDepth)
    {
        var anchored = new List<ClothChain>();
        foreach (var chain in built)
        {
            var trimmed = TrimToAnimatedParent(chain, animatedBoneNames, maxChainDepth);
            if (trimmed is not null) anchored.Add(trimmed);
        }
        return MaximalChains(anchored);
    }

    private static ClothChain? TrimToAnimatedParent(
        ClothChain chain,
        IReadOnlyCollection<string> animatedBoneNames,
        int maxChainDepth)
    {
        var animated = new HashSet<string>(animatedBoneNames, StringComparer.OrdinalIgnoreCase);
        for (int i = chain.BoneNames.Length - 1; i >= 1; i--)
        {
            if (!animated.Contains(chain.BoneNames[i - 1])) continue;
            int count = chain.BoneNames.Length - i + 1;
            count = Math.Min(count, (maxChainDepth > 0 ? maxChainDepth : 8) + 1);
            if (count < 2) return null;
            return TrimChain(chain, i - 1, count);
        }
        return null;
    }

    private static ClothChain TrimChain(ClothChain chain, int start, int count)
    {
        var names = new string[count];
        var links = new ClothChainLink[count - 1];
        Array.Copy(chain.BoneNames, start, names, 0, count);
        Array.Copy(chain.Links, start, links, 0, count - 1);
        return new ClothChain(names[0], names, links);
    }

    private static ClothChain[] MaximalChains(List<ClothChain> chains)
    {
        var result = new List<ClothChain>();
        foreach (var chain in chains)
        {
            bool covered = false;
            foreach (var other in chains)
            {
                if (chain.BoneNames.Length < other.BoneNames.Length && Covers(other, chain))
                {
                    covered = true;
                    break;
                }
            }
            if (!covered) result.Add(chain);
        }
        return result.ToArray();
    }

    private static bool Covers(ClothChain outer, ClothChain inner)
    {
        if (inner.BoneNames.Length == 0 || inner.BoneNames.Length > outer.BoneNames.Length) return false;
        int offset = IndexOfName(outer, inner.BoneNames[0]);
        if (offset < 0 || offset + inner.BoneNames.Length > outer.BoneNames.Length) return false;
        for (int i = 0; i < inner.BoneNames.Length; i++)
            if (!string.Equals(outer.BoneNames[offset + i], inner.BoneNames[i], StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    private static int IndexOfName(ClothChain chain, string boneName)
    {
        for (int i = 0; i < chain.BoneNames.Length; i++)
            if (string.Equals(chain.BoneNames[i], boneName, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    public static ClothHairCalibration Calibrate(
        ClothSimParams preset,
        float? capsuleMassKg,
        float areaLinkMassKg,
        string sourceBodyKind)
    {
        ArgumentNullException.ThrowIfNull(preset);
        float linkMass = PositiveOrZero(capsuleMassKg ?? 0f);
        float derived = PositiveOrZero(areaLinkMassKg);
        if (linkMass <= 0f) linkMass = derived;
        if (linkMass <= 0f) linkMass = PositiveOrZero(preset.ArealDensityKgM2);
        return new ClothHairCalibration(
            preset,
            MinBoneWeight: 0f,
            MinChainLengthMeters: 0f,
            MaxSwingRadians: 0f,
            MaxChainDepth: 0,
            LinkMassKg: linkMass,
            VelocityDampingPerSecond: preset.VelocityDamping,
            GravityScale: 1f,
            SourceBodyKind: sourceBodyKind ?? string.Empty);
    }

    public static ClothHairCalibration Calibrate(
        ClothMaterialClass materialClass,
        float? capsuleMassKg,
        float areaLinkMassKg,
        string sourceBodyKind) =>
        Calibrate(ClothPresets.For(materialClass), capsuleMassKg, areaLinkMassKg, sourceBodyKind);

    private static float PositiveOrZero(float value) => float.IsFinite(value) && value > 0f ? value : 0f;

    public static float MeshArea(IReadOnlyList<ClothVec3> positions, IReadOnlyList<int> indices)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(indices);
        double area = 0.0;
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (!InRange(a, positions.Count) || !InRange(b, positions.Count) || !InRange(c, positions.Count)) continue;
            ClothVec3 ab = positions[b] - positions[a];
            ClothVec3 ac = positions[c] - positions[a];
            double cross = ClothVec3.Cross(ab, ac).Length;
            if (double.IsFinite(cross)) area += cross * 0.5;
        }
        return (float)area;
    }

    public static float LinkMassFromArea(float areaM2, float arealDensityKgM2, float linkCount)
    {
        if (!float.IsFinite(areaM2) || areaM2 <= 0f) return 0f;
        if (!float.IsFinite(arealDensityKgM2) || arealDensityKgM2 <= 0f) return 0f;
        if (!float.IsFinite(linkCount) || linkCount <= 0f) return 0f;
        return areaM2 * arealDensityKgM2 / linkCount;
    }

    private static bool InRange(int index, int count) => index >= 0 && index < count;

    private static float FiniteOrZero(float value) => float.IsFinite(value) && value > 0f ? value : 0f;
}
