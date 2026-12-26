using System;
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

    public static RootMotionSample SampleStep(RootMotionArc? arc, float prevTime, float dt)
    {
        if (arc is null || !float.IsFinite(prevTime) || !float.IsFinite(dt) || dt <= 0f)
            return default;
        return arc.Once(prevTime, dt);
    }

    public static Vector3 SampleOffset(RootMotionArc? arc, float elapsed, float duration)
    {
        if (arc is null || arc.Count == 0) return Vector3.Zero;
        if (arc.Count == 1 || duration <= 0f)
        {
            var full = arc.Displacement(0f, 1f);
            return new Vector3(full.X, full.Y, full.Z);
        }
        float t01 = Math.Clamp(elapsed / duration, 0f, 1f);
        var d = arc.Displacement(0f, t01);
        return new Vector3(d.X, d.Y, d.Z);
    }

    public static float? YawRateOf(RootMotionArc? arc)
    {
        if (arc is null || !float.IsFinite(arc.LengthSeconds) || arc.LengthSeconds <= 0.01f)
            return null;
        float totalYaw = arc.Displacement(0f, 1f).W;
        if (!float.IsFinite(totalYaw))
            return null;
        float rate = MathF.Abs(totalYaw) / arc.LengthSeconds;
        return float.IsFinite(rate) && rate >= 0.05f ? rate : null;
    }

    public static Vector3 ApplyRootMotionArc(Node3D actor, RootMotionArc? arc, float prevTime, float dt)
    {
        if (actor is null || !GodotObject.IsInstanceValid(actor) || arc is null)
            return Vector3.Zero;
        var step = SampleStep(arc, prevTime, dt);
        var localDelta = new Vector3(step.X, step.Y, step.Z);
        if (localDelta != Vector3.Zero)
            actor.GlobalPosition += actor.GlobalBasis * localDelta;
        return localDelta;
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
