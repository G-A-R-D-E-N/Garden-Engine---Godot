// Licensed under MIT (BGS-LICENSE.txt); source:https://git.nomadicinteractive.dev/GARDEN/GARDEN-TOOLS/src/commit/d33f9e1dd4143b5f49fd6f48a0213f935807812c/BGS/src/Hkx/BlendWeights.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Hkx;

public static class BlendWeights
{

    public const int Parametric = 0x10;

    public sealed record Child(int GeneratorNode, float Contribution, bool HasBoneWeights = false);

    public sealed record BoneWeightMask(IReadOnlyDictionary<string, float> Weights)
    {
        public float WeightOf(string boneName, float fallback = 1f)
        {
            if (boneName != null && Weights != null && Weights.TryGetValue(boneName, out float w) && float.IsFinite(w))
                return Math.Clamp(w, 0f, 1f);
            return float.IsFinite(fallback) ? Math.Clamp(fallback, 0f, 1f) : 0f;
        }
    }

    public sealed record Result(bool Resolved, IReadOnlyList<Child> Children, bool Supported);

    public static Result Of(HkbGraph graph, int blenderIndex) =>
        Of(graph, blenderIndex, boneMasks: null);

    public static Result Of(HkbGraph graph, int blenderIndex, IReadOnlyDictionary<int, BoneWeightMask>? boneMasks)
    {
        if ((uint)blenderIndex >= (uint)graph.Blenders.Length)
            return new Result(false, Array.Empty<Child>(), false);
        var blender = graph.Blenders[blenderIndex];
        if (blender.FirstChild < 0 || blender.ChildCount < 0 ||
            blender.FirstChild > graph.BlendChildren.Length ||
            blender.ChildCount > graph.BlendChildren.Length - blender.FirstChild)
            return new Result(false, Array.Empty<Child>(), false);
        bool supported = (blender.Flags & ~Parametric) == 0 && !blender.SubtractLastChild;

        var raw = new List<(int Node, float Weight, bool Driven, bool HasBoneWeights)>();
        for (int slot = 0; slot < blender.ChildCount; slot++)
        {
            int index = blender.FirstChild + slot;
            var child = graph.BlendChildren[index];
            bool hasMask = !child.HasBoneWeights || (boneMasks != null && boneMasks.ContainsKey(slot));
            supported &= hasMask;
            raw.Add((child.GeneratorNode, child.Weight, Bound(graph, HkbOwnerKind.BlendChild, index, "weight"), child.HasBoneWeights));
        }

        bool paramDriven = Bound(graph, HkbOwnerKind.Blender, blenderIndex, "blendParameter");
        bool resolved = supported && !paramDriven && raw.All(c => !c.Driven);
        var weights = raw.Select(c => (c.Weight, c.Driven)).ToList();
        float[] contributions = (blender.Flags & Parametric) != 0
            ? ParametricContributions(weights, blender.BlendParameter)
            : MixContributions(weights);
        return new Result(resolved, raw.Select((c, i) => new Child(c.Node, contributions[i], c.HasBoneWeights)).ToList(), supported);
    }

    public static float[] MaskedContributions(float[] weights, float[]? boneMaskWeights, bool parametric, float parameter)
    {
        var baseShares = Contributions(weights, parametric, parameter);
        if (boneMaskWeights == null || boneMaskWeights.Length == 0) return baseShares;
        var masked = new float[baseShares.Length];
        for (int i = 0; i < baseShares.Length; i++)
        {
            float mask = i < boneMaskWeights.Length && float.IsFinite(boneMaskWeights[i])
                ? Math.Clamp(boneMaskWeights[i], 0f, 1f)
                : 1f;
            masked[i] = PerBoneWeight(baseShares[i], mask);
        }
        return masked;
    }

    public static float PerBoneWeight(float childContribution, float maskWeight)
    {
        if (!float.IsFinite(childContribution) || !float.IsFinite(maskWeight)) return 0f;
        return Math.Clamp(childContribution, 0f, 1f) * Math.Clamp(maskWeight, 0f, 1f);
    }

    private static bool Bound(HkbGraph graph, HkbOwnerKind kind, int owner, string member) =>
        graph.Bindings.Any(row => row.OwnerKind == kind && row.OwnerIndex == owner && row.MemberPath == member);

    public static float[] Contributions(float[] weights, bool parametric, float parameter)
    {
        var raw = weights.Select(weight => (Weight: weight, Driven: false)).ToList();
        return parametric ? ParametricContributions(raw, parameter) : MixContributions(raw);
    }

    private static float[] MixContributions(List<(float Weight, bool Driven)> raw)
    {
        float total = raw.Where(c => !c.Driven).Sum(c => Math.Max(0, c.Weight));
        var shares = new float[raw.Count];
        if (total <= 0) return shares;
        for (int i = 0; i < raw.Count; i++)
            if (!raw[i].Driven) shares[i] = Math.Max(0, raw[i].Weight) / total;
        return shares;
    }

    private static float[] ParametricContributions(
        List<(float Weight, bool Driven)> raw, float parameter)
    {
        var shares = new float[raw.Count];
        var points = raw.Select((c, i) => (Index: i, Pos: c.Weight)).OrderBy(p => p.Pos).ToList();
        if (points.Count == 0) return shares;

        if (parameter <= points[0].Pos) { shares[points[0].Index] = 1; return shares; }
        if (parameter >= points[^1].Pos) { shares[points[^1].Index] = 1; return shares; }

        for (int i = 0; i < points.Count - 1; i++)
        {
            float lo = points[i].Pos, hi = points[i + 1].Pos;
            if (parameter < lo || parameter > hi) continue;

            float span = hi - lo;
            float t = span > 1e-9f ? (parameter - lo) / span : 0;
            shares[points[i].Index] = 1 - t;
            shares[points[i + 1].Index] = t;
            break;
        }
        return shares;
    }
}
