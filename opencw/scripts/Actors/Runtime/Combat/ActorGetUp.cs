using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal readonly record struct ThreeBonePose(
    Vector3 PelvisUp,
    Vector3 TorsoUp,
    Vector3 HeadUp,
    Vector3 PelvisForward = default)
{
    public static ThreeBonePose FromTransforms(Transform3D pelvis, Transform3D? torso, Transform3D? head)
    {
        var pelvisBasis = pelvis.Basis.Orthonormalized();
        Vector3 pelvisUp = pelvisBasis.Inverse() * Vector3.Up;
        Vector3 pelvisForward = pelvisBasis * Vector3.Forward;
        Vector3 torsoUp = torso is { } t ? t.Basis.Orthonormalized().Inverse() * Vector3.Up : Vector3.Zero;
        Vector3 headUp = head is { } h ? h.Basis.Orthonormalized().Inverse() * Vector3.Up : Vector3.Zero;
        return new ThreeBonePose(pelvisUp, torsoUp, headUp, pelvisForward);
    }
}

internal readonly record struct ThreeBonePoseAlignment(
    float MatchScore,
    float AngularErrorRadians,
    float YawCorrectionRadians);

internal static class ActorGetUp
{
    private const float PelvisWeight = 0.50f;
    private const float TorsoWeight = 0.30f;
    private const float HeadWeight = 0.20f;

    public static ThreeBonePoseAlignment EvaluateThreeBoneAlignment(ThreeBonePose rested, ThreeBonePose clipStart)
    {
        float weightedDot = 0f;
        float weightedAngle = 0f;
        float totalWeight = 0f;

        AccumulateBone(rested.PelvisUp, clipStart.PelvisUp, PelvisWeight, ref weightedDot, ref weightedAngle, ref totalWeight);
        AccumulateBone(rested.TorsoUp, clipStart.TorsoUp, TorsoWeight, ref weightedDot, ref weightedAngle, ref totalWeight);
        AccumulateBone(rested.HeadUp, clipStart.HeadUp, HeadWeight, ref weightedDot, ref weightedAngle, ref totalWeight);

        float matchScore = totalWeight > 0f ? weightedDot / totalWeight : -1f;
        float angularError = totalWeight > 0f ? weightedAngle / totalWeight : MathF.PI;
        float yaw = ComputeYawCorrection(rested.PelvisForward, clipStart.PelvisForward);
        return new ThreeBonePoseAlignment(matchScore, angularError, yaw);
    }

    private static void AccumulateBone(
        Vector3 a,
        Vector3 b,
        float weight,
        ref float weightedDot,
        ref float weightedAngle,
        ref float totalWeight)
    {
        if (!a.IsFinite() || !b.IsFinite()) return;
        double lenASq = a.LengthSquared();
        double lenBSq = b.LengthSquared();
        if (!double.IsFinite(lenASq) || !double.IsFinite(lenBSq) || lenASq <= 1e-8 || lenBSq <= 1e-8)
            return;
        float dot = Math.Clamp((float)(a.Dot(b) / Math.Sqrt(lenASq * lenBSq)), -1f, 1f);
        weightedDot += dot * weight;
        weightedAngle += MathF.Acos(dot) * weight;
        totalWeight += weight;
    }

    private static float ComputeYawCorrection(Vector3 restedForward, Vector3 clipForward)
    {
        if (!restedForward.IsFinite() || !clipForward.IsFinite()) return 0f;
        double rx = restedForward.X, rz = restedForward.Z;
        double cx = clipForward.X, cz = clipForward.Z;
        double rLenSq = rx * rx + rz * rz;
        double cLenSq = cx * cx + cz * cz;
        if (!double.IsFinite(rLenSq) || !double.IsFinite(cLenSq) || rLenSq <= 1e-6 || cLenSq <= 1e-6)
            return 0f;
        // Right-handed Y-up: positive angle rotates clipForward toward restedForward around +Y.
        double crossY = cz * rx - cx * rz;
        double dot = cx * rx + cz * rz;
        float angle = MathF.Atan2((float)crossY, (float)dot);
        return float.IsFinite(angle) ? angle : 0f;
    }

    private static int FindBoneByKeywords(Skeleton3D skeleton, params string[] keywords)
    {
        int count = skeleton.GetBoneCount();
        for (int k = 0; k < keywords.Length; k++)
        {
            string keyword = keywords[k];
            for (int i = 0; i < count; i++)
            {
                string name = skeleton.GetBoneName(i);
                if (!string.IsNullOrWhiteSpace(name) && name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    public static void Advance(Node3D puppet, StaggerClock clock, double delta)
    {
        if (ActorRagdoll.Of(puppet) is not { } ragdoll) return;
        if (!ragdoll.Released)
        {
            clock.ForceRecovering(delta * 2);
            return;
        }
        var hips = ragdoll.RestedHips;
        var skeleton = ragdoll.Skeleton;
        int torsoBone = GodotObject.IsInstanceValid(skeleton) ? FindBoneByKeywords(skeleton, "chest", "spine2", "spine1", "spine") : -1;
        int headBone = GodotObject.IsInstanceValid(skeleton) ? FindBoneByKeywords(skeleton, "head", "neck") : -1;
        Transform3D? restedTorso = GodotObject.IsInstanceValid(skeleton) && torsoBone >= 0 ? skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(torsoBone) : null;
        Transform3D? restedHead = GodotObject.IsInstanceValid(skeleton) && headBone >= 0 ? skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(headBone) : null;
        ActorRagdoll.Reset(puppet);
        NpcPickBody.RefitToStanding(puppet);
        if (hips is not { } rest || !GodotObject.IsInstanceValid(skeleton) || PairedRuntime.ModelOfNode(puppet) is not { } model) return;

        var restedPose = ThreeBonePose.FromTransforms(rest.World, restedTorso, restedHead);

        var skeletonEntry = PairedRuntime.SkeletonOf(model);
        (string Entry, Animation Clip, Transform3D Hips)? best = null;
        var bestMatch = float.MinValue;
        foreach (var entry in EntriesFor(skeletonEntry))
        {
            if (PairedRuntime.ClipAt(entry, skeletonEntry) is not { } clip) continue;
            var start = skeleton.GlobalTransform * StartPose(skeleton, clip, rest.Bone);
            Transform3D? startTorso = torsoBone >= 0 ? skeleton.GlobalTransform * StartPose(skeleton, clip, torsoBone) : null;
            Transform3D? startHead = headBone >= 0 ? skeleton.GlobalTransform * StartPose(skeleton, clip, headBone) : null;
            var alignment = EvaluateThreeBoneAlignment(restedPose, ThreeBonePose.FromTransforms(start, startTorso, startHead));
            if (alignment.MatchScore <= bestMatch) continue;
            bestMatch = alignment.MatchScore;
            best = (entry, clip, start);
        }

        var clipHips = best?.Hips ?? skeleton.GlobalTransform * skeleton.GetBoneGlobalRest(rest.Bone);
        var turn = (rest.World.Basis.Orthonormalized() * clipHips.Basis.Orthonormalized().Inverse()).GetRotationQuaternion();
        var spin = best is null ? Basis.Identity : new Basis(Vector3.Up, 2f * MathF.Atan2((float)turn.Y, (float)turn.W));
        var origin = puppet.GlobalPosition;
        var moved = rest.World.Origin - spin * (clipHips.Origin - origin);
        moved.Y = GroundUnder(puppet, rest.World.Origin, (float)skeleton.GetBoneGlobalRest(rest.Bone).Origin.Length()) ?? origin.Y;
        puppet.GlobalTransform = new Transform3D(spin * puppet.GlobalBasis, moved);

        if (best is not { } chosen) return;
        ActorIdlePlayback.Play(model, chosen.Entry, chosen.Clip, static () => false);
        clock.ForceRecovering(chosen.Clip.Length);
    }

    private static IEnumerable<string> EntriesFor(string skeletonEntry) =>
        CreatureBehaviorDiscovery.BehaviorsFolderOf(skeletonEntry) is not { } folder
            ? []
            : KillMoveRecordFacts.Shared.GraphsIn(folder)
                .SelectMany(file => GetUpClips.In(file.Graph))
                .Select(clip => KillClipResolver.EntryOf(folder, clip))
                .Distinct(StringComparer.OrdinalIgnoreCase);

    private static Transform3D StartPose(Skeleton3D skeleton, Animation clip, int bone)
    {
        var pose = Transform3D.Identity;
        for (var current = bone; current >= 0; current = skeleton.GetBoneParent(current))
        {
            var local = skeleton.GetBoneRest(current);
            var path = new NodePath($"Skeleton3D:{skeleton.GetBoneName(current)}");
            var position = clip.FindTrack(path, Animation.TrackType.Position3D);
            var rotation = clip.FindTrack(path, Animation.TrackType.Rotation3D);
            var turned = rotation < 0 ? local.Basis : new Basis(clip.RotationTrackInterpolate(rotation, 0));
            var placed = position < 0 ? local.Origin : clip.PositionTrackInterpolate(position, 0);
            pose = new Transform3D(turned, placed) * pose;
        }
        return pose;
    }

    internal static float? GroundUnder(Node3D puppet, Vector3 hips, float reach)
    {
        using var query = PhysicsRayQueryParameters3D.Create(hips + Vector3.Up * reach, hips + Vector3.Down * reach, PhysicsLayers.PlayerMask);
        using var hit = puppet.GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0) return null;
        using var position = hit["position"];
        return (float)position.AsVector3().Y;
    }
}
