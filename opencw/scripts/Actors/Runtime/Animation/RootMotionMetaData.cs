using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

public static class RootMotionMetaData
{
    public const string MetaKey = PlainRigBuilder.RootMotionMeta;

    public static float[] FromDeltas(IReadOnlyList<Vector4> deltas, float lengthSeconds)
    {
        var samples = new List<RootMotionSample>(deltas?.Count ?? 0);
        if (deltas is not null)
            foreach (var delta in deltas) samples.Add(new RootMotionSample((float)delta.X, (float)delta.Y, (float)delta.Z, (float)delta.W));
        return RootMotionPacking.FromSamples(samples, lengthSeconds);
    }

    public static RootMotionArc? ArcOf(Animation? clip)
    {
        if (clip is null || !clip.HasMeta(MetaKey)) return null;
        using var meta = clip.GetMeta(MetaKey);
        return meta.VariantType == Variant.Type.PackedFloat32Array ? RootMotionPacking.ToArc(meta.AsFloat32Array()) : null;
    }

    public static string RootBoneName(Skeleton3D? skeleton)
    {
        if (skeleton is null || skeleton.GetBoneCount() == 0) return "Root";
        var names = new List<string>(skeleton.GetBoneCount());
        var parents = new List<int>(skeleton.GetBoneCount());
        for (int i = 0; i < skeleton.GetBoneCount(); i++)
        {
            names.Add(skeleton.GetBoneName(i));
            parents.Add(skeleton.GetBoneParent(i));
        }
        int index = RootBoneLookup.IndexOf(names, parents);
        return index >= 0 && index < names.Count ? names[index] : "Root";
    }
}
