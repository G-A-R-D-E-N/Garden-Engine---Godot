using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Core.Cloth;

public readonly record struct ClothChainLink(
    float RestLength,
    float Mass,
    float MaxSwingRadians,
    float BlendWeight);

public sealed record ClothChain(
    string RootBoneName,
    string[] BoneNames,
    ClothChainLink[] Links);

public sealed record ClothChainFrameBone(
    string Name,
    ClothVec3 ParentWorldPosition,
    ClothVec3 WorldPosition,
    ClothVec3 ParentWorldVelocityMps,
    float Blend);

public static class ClothChainSolver
{
    public const float SecondaryMotionDtClampMaxSeconds = 1f / 20f;
    public const float SecondaryMotionDtClampMinSeconds = 1e-4f;
    public const int SecondaryMotionMaxSubsteps = 4;

    public static ClothChain[] BuildChains(
        IReadOnlyList<string> skeletonBoneNames,
        IReadOnlyList<int> skeletonParents,
        IReadOnlyList<(string BoneName, float Weight)> weightedBones,
        IReadOnlyList<float> restSegmentLengthsMeters,
        float minBoneWeight,
        float minChainLengthMeters,
        float maxSwingRadians,
        float linkMassKg,
        int maxChainDepth)
    {
        ArgumentNullException.ThrowIfNull(skeletonBoneNames);
        ArgumentNullException.ThrowIfNull(skeletonParents);
        ArgumentNullException.ThrowIfNull(weightedBones);
        if (skeletonParents.Count != skeletonBoneNames.Count) return [];
        float threshold = float.IsFinite(minBoneWeight) ? Math.Clamp(minBoneWeight, 0f, 1f) : 0f;
        float swingCap = float.IsFinite(maxSwingRadians) && maxSwingRadians > 0f ? maxSwingRadians : MathF.PI;
        int depthCap = maxChainDepth > 0 ? maxChainDepth : 8;

        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < skeletonBoneNames.Count; i++)
            if (!string.IsNullOrWhiteSpace(skeletonBoneNames[i])) indexByName.TryAdd(skeletonBoneNames[i], i);

        var chainBoneIndices = new HashSet<int>();
        var rootWeights = new Dictionary<int, float>();
        for (int i = 0; i < weightedBones.Count; i++)
        {
            var (boneName, weight) = weightedBones[i];
            if (!float.IsFinite(weight) || weight <= threshold) continue;
            if (!indexByName.TryGetValue(boneName, out int boneIndex)) continue;
            if (!rootWeights.TryGetValue(boneIndex, out float existing) || weight > existing)
                rootWeights[boneIndex] = weight;
        }

        foreach (int boneIndex in rootWeights.Keys)
        {
            int current = boneIndex;
            var guard = new HashSet<int>();
            while (current >= 0 && current < skeletonBoneNames.Count && guard.Add(current))
            {
                chainBoneIndices.Add(current);
                int parent = skeletonParents[current];
                if (parent >= 0
                    && parent < skeletonBoneNames.Count
                    && !rootWeights.ContainsKey(parent)
                    && chainBoneIndices.Contains(parent))
                    break;
                current = parent;
            }
        }

        void AppendChain(int boneIndex, List<int> path, HashSet<int> visiting)
        {
            if (!visiting.Add(boneIndex)) return;
            int parent = skeletonParents[boneIndex];
            if (parent >= 0 && parent < skeletonBoneNames.Count && chainBoneIndices.Contains(parent))
                AppendChain(parent, path, visiting);
            path.Add(boneIndex);
        }

        var chains = new List<ClothChain>();
        var emitted = new HashSet<int>();
        foreach (int root in rootWeights.Keys)
        {
            if (emitted.Contains(root)) continue;
            var path = new List<int>(depthCap + 2);
            AppendChain(root, path, new HashSet<int>());
            if (path.Count < 2) continue;
            int effectiveRoot = path[0];
            int effectiveCount = Math.Min(path.Count, depthCap + 1);
            for (int i = 0; i < effectiveCount; i++)
                emitted.Add(path[i]);
            var names = new string[effectiveCount];
            var links = new ClothChainLink[effectiveCount - 1];
            float totalLength = 0f;
            for (int i = 0; i < effectiveCount; i++)
            {
                names[i] = skeletonBoneNames[path[i]];
                if (i > 0)
                {
                    float weight = rootWeights.TryGetValue(path[i], out float w) ? w : threshold;
                    float restLength = path[i] < restSegmentLengthsMeters.Count
                        ? restSegmentLengthsMeters[path[i]] : 0f;
                    if (!float.IsFinite(restLength) || restLength < 0f) restLength = 0f;
                    totalLength += restLength;
                    float mass = float.IsFinite(linkMassKg) && linkMassKg > 0f ? linkMassKg : 0f;
                    links[i - 1] = new ClothChainLink(restLength, mass, swingCap, weight);
                }
            }
            float minLen = float.IsFinite(minChainLengthMeters) ? MathF.Max(minChainLengthMeters, 0f) : 0f;
            if (totalLength < minLen - 1e-6f) continue;
            chains.Add(new ClothChain(skeletonBoneNames[effectiveRoot], names, links));
        }

        return chains.ToArray();
    }
}

public sealed class ClothChainState
{
    private readonly ClothVec3[] _positions;
    private readonly ClothVec3[] _prevPositions;
    private readonly ClothVec3[] _velocities;

    public ClothChain Chain { get; }
    public ClothVec3[] Positions => _positions;
    public ClothVec3[] Velocities => _velocities;

    public ClothChainState(ClothChain chain, IReadOnlyList<ClothVec3> initialWorldPositions)
    {
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(initialWorldPositions);
        Chain = chain;
        int count = chain.BoneNames.Length;
        _positions = new ClothVec3[count];
        _prevPositions = new ClothVec3[count];
        _velocities = new ClothVec3[count];
        for (int i = 0; i < count && i < initialWorldPositions.Count; i++)
        {
            _positions[i] = initialWorldPositions[i];
            _prevPositions[i] = initialWorldPositions[i];
        }
    }

    public void Reset(IReadOnlyList<ClothVec3> worldPositions)
    {
        ArgumentNullException.ThrowIfNull(worldPositions);
        int count = Math.Min(_positions.Length, worldPositions.Count);
        for (int i = 0; i < count; i++)
        {
            _positions[i] = worldPositions[i];
            _prevPositions[i] = worldPositions[i];
            _velocities[i] = ClothVec3.Zero;
        }
    }

    public void Step(
        IReadOnlyList<ClothVec3> animatedWorldPositions,
        IReadOnlyList<ClothVec3> animatedParentWorldVelocitiesMps,
        in ClothVec3 gravity,
        in ClothWindState wind,
        IReadOnlyList<ClothCapsule> capsules,
        float dtSeconds,
        float velocityDampingPerSecond)
    {
        ArgumentNullException.ThrowIfNull(animatedWorldPositions);
        ArgumentNullException.ThrowIfNull(animatedParentWorldVelocitiesMps);
        if (!StepTiming(animatedWorldPositions, dtSeconds, velocityDampingPerSecond, out float sdt, out int substeps, out float dampFactor)) return;
        for (int sub = 0; sub < substeps; sub++)
            StepSubstep(animatedWorldPositions, animatedParentWorldVelocitiesMps, gravity, wind, capsules, sdt, dampFactor);
    }

    private bool StepTiming(
        IReadOnlyList<ClothVec3> animatedWorldPositions,
        float dtSeconds,
        float velocityDampingPerSecond,
        out float sdt,
        out int substeps,
        out float dampFactor)
    {
        sdt = 0f;
        substeps = 0;
        dampFactor = 0f;
        if (_positions.Length < 2 || animatedWorldPositions.Count < _positions.Length) return false;
        if (!float.IsFinite(dtSeconds) || dtSeconds <= 1e-6f) return false;
        float clampedDt = Math.Clamp(dtSeconds, ClothChainSolver.SecondaryMotionDtClampMinSeconds, ClothChainSolver.SecondaryMotionDtClampMaxSeconds);
        substeps = Math.Clamp((int)MathF.Ceiling(clampedDt / (1f / 60f)), 1, ClothChainSolver.SecondaryMotionMaxSubsteps);
        sdt = clampedDt / substeps;
        float safeDamping = float.IsFinite(velocityDampingPerSecond) && velocityDampingPerSecond > 0f ? velocityDampingPerSecond : 0f;
        dampFactor = MathF.Exp(-safeDamping * sdt);
        return true;
    }

    private void StepSubstep(
        IReadOnlyList<ClothVec3> animatedWorldPositions,
        IReadOnlyList<ClothVec3> animatedParentWorldVelocitiesMps,
        in ClothVec3 gravity,
        in ClothWindState wind,
        IReadOnlyList<ClothCapsule> capsules,
        float sdt,
        float dampFactor)
    {
        PinRoot(animatedWorldPositions);
        Integrate(animatedParentWorldVelocitiesMps, gravity, wind, sdt, dampFactor);
        for (int iter = 0; iter < 3; iter++)
        {
            EnforceLinks(animatedWorldPositions);
            ResolveCapsules(capsules);
        }
        RefreshVelocities(sdt);
    }

    private void PinRoot(IReadOnlyList<ClothVec3> animatedWorldPositions)
    {
        _positions[0] = animatedWorldPositions[0];
        _prevPositions[0] = animatedWorldPositions[0];
        _velocities[0] = ClothVec3.Zero;
    }

    private void Integrate(
        IReadOnlyList<ClothVec3> parentVelocities,
        in ClothVec3 gravity,
        in ClothWindState wind,
        float sdt,
        float dampFactor)
    {
        float windScale = WindAccelerationScale(wind);
        for (int i = 1; i < _positions.Length; i++)
        {
            _prevPositions[i] = _positions[i];
            ClothVec3 parentVelocity = ParentVelocity(parentVelocities, i);
            ClothVec3 accel = Acceleration(i, wind, gravity, parentVelocity, windScale);
            _velocities[i] = ClampedSpeed(_velocities[i] * dampFactor + accel * sdt);
            _positions[i] = _prevPositions[i] + _velocities[i] * sdt;
        }
    }

    private static ClothVec3 ParentVelocity(IReadOnlyList<ClothVec3> parentVelocities, int index) =>
        index - 1 < parentVelocities.Count ? parentVelocities[index - 1] : ClothVec3.Zero;

    private ClothVec3 Acceleration(int index, in ClothWindState wind, in ClothVec3 gravity, ClothVec3 parentVelocity, float windScale)
    {
        ClothVec3 windAt = ClothCollisionMath.EvaluateWindAt(_positions[index], wind);
        return gravity + (windAt - parentVelocity) * windScale;
    }

    private static ClothVec3 ClampedSpeed(ClothVec3 velocity)
    {
        float speed = velocity.Length;
        return speed > 22f ? velocity * (22f / speed) : velocity;
    }

    private void EnforceLinks(IReadOnlyList<ClothVec3> animatedWorldPositions)
    {
        for (int i = 1; i < _positions.Length; i++)
            EnforceLink(i, animatedWorldPositions);
    }

    private void EnforceLink(int index, IReadOnlyList<ClothVec3> animatedWorldPositions)
    {
        var link = Chain.Links[index - 1];
        if (link.RestLength <= 1e-6f) return;
        ClothVec3 anchor = index == 1 ? animatedWorldPositions[0] : _positions[index - 1];
        ClothVec3 diff = SwingLimitedDiff(index, _positions[index] - anchor, animatedWorldPositions, link);
        if (diff.Length <= 1e-7f) return;
        float corr = (diff.Length - link.RestLength) / diff.Length;
        float blend = ClampBlend(link.BlendWeight);
        _positions[index] = anchor + diff * (1f - corr * blend);
        if (link.BlendWeight < 1f)
            _positions[index] = ClothVec3.Lerp(animatedWorldPositions[index], _positions[index], blend);
    }

    private static ClothVec3 SwingLimitedDiff(int index, ClothVec3 diff, IReadOnlyList<ClothVec3> animatedWorldPositions, ClothChainLink link)
    {
        if (link.MaxSwingRadians >= MathF.PI) return diff;
        float dist = diff.Length;
        if (dist <= 1e-7f) return diff;
        ClothVec3 restDir = (animatedWorldPositions[index] - animatedWorldPositions[index - 1]).Normalized();
        if (restDir.LengthSquared <= 0.5f) return diff;
        return ClampSwing(diff, dist, restDir, MathF.Max(link.MaxSwingRadians, 0f));
    }

    private static ClothVec3 ClampSwing(ClothVec3 diff, float dist, ClothVec3 restDir, float cap)
    {
        ClothVec3 desiredDir = diff / dist;
        float dot = Math.Clamp(ClothVec3.Dot(desiredDir, restDir), -1f, 1f);
        float angle = MathF.Acos(dot);
        if (angle <= cap || angle <= 1e-5f) return diff;
        ClothVec3 axis = SwingAxis(restDir, desiredDir);
        if (axis.LengthSquared <= 0.5f) return diff;
        return Rotate(desiredDir, axis, -(angle - cap)) * dist;
    }

    private static ClothVec3 SwingAxis(ClothVec3 restDir, ClothVec3 desiredDir)
    {
        ClothVec3 axis = ClothVec3.Cross(restDir, desiredDir);
        if (axis.LengthSquared > 1e-10f) return axis.Normalized();
        axis = MathF.Abs(restDir.Y) < 0.9f
            ? ClothVec3.Cross(restDir, ClothVec3.UnitY)
            : ClothVec3.Cross(restDir, new ClothVec3(1f, 0f, 0f));
        return axis.Normalized();
    }

    private void ResolveCapsules(IReadOnlyList<ClothCapsule> capsules)
    {
        for (int i = 1; i < _positions.Length; i++)
        {
            if (Chain.Links[i - 1].BlendWeight <= 0f) continue;
            ResolveCapsuleAt(i, capsules);
        }
    }

    private void ResolveCapsuleAt(int index, IReadOnlyList<ClothCapsule> capsules)
    {
        for (int capIdx = 0; capIdx < capsules.Count; capIdx++)
        {
            if (ClothCollisionMath.ResolveCapsule(_positions[index], _prevPositions[index], capsules[capIdx], 0.012f, out var corrected))
                _positions[index] = corrected;
        }
    }

    private void RefreshVelocities(float sdt)
    {
        float invSdt = 1f / sdt;
        for (int i = 1; i < _positions.Length; i++)
            _velocities[i] = ClampedSpeed((_positions[i] - _prevPositions[i]) * invSdt);
    }

    private static float ClampBlend(float blend) => float.IsFinite(blend) ? Math.Clamp(blend, 0f, 1f) : 0f;

    private static float WindAccelerationScale(in ClothWindState wind)
    {
        float speed = wind.VelocityMps.Length;
        return speed <= 1e-4f ? 0f : Math.Clamp(speed * 0.35f, 0f, 4f);
    }

    private static ClothVec3 Rotate(ClothVec3 vector, ClothVec3 axis, float radians)
    {
        float cos = MathF.Cos(radians);
        float sin = MathF.Sin(radians);
        return vector * cos + ClothVec3.Cross(axis, vector) * sin + axis * (ClothVec3.Dot(axis, vector) * (1f - cos));
    }
}

public sealed record ClothHairCalibration(
    ClothSimParams Parameters,
    float MinBoneWeight,
    float MinChainLengthMeters,
    float MaxSwingRadians,
    int MaxChainDepth,
    float LinkMassKg,
    float VelocityDampingPerSecond,
    float GravityScale,
    string SourceBodyKind);
