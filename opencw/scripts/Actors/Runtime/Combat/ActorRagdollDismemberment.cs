using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal static class ActorRagdollDismemberment
{
    public static bool Sever(Node puppet, DismemberHit hit)
    {
        if (hit is null || !hit.IsDismember) return false;
        bool cut = false;
        if (hit.GeometrySegmentIndex is { } segment) { NifSkinSegments.Sever(puppet, segment); cut = true; }
        return ReleaseBoneForPart(puppet, hit.PartType) || cut;
    }

    public static void ApplyImpulse(Node puppet, float magnitude, Vector3 origin, bool lethal)
    {
        if (!float.IsFinite(magnitude) || magnitude <= 0f || !GodotObject.IsInstanceValid(puppet)) return;
        var ragdoll = ActorRagdoll.Of(puppet);
        if (ragdoll is null && lethal) ragdoll = ActorRagdoll.Begin(puppet);
        if (ragdoll is not { Simulating: true }) return;
        Kick(ragdoll.Simulator, origin, magnitude);
    }

    public static void RestoreSeveredBones(ActorRagdoll ragdoll)
    {
        var skeleton = ragdoll.Skeleton;
        if (!GodotObject.IsInstanceValid(skeleton)) return;
        foreach (var severed in ragdoll.SeveredRest)
        {
            if (severed.Bone < 0 || severed.Bone >= skeleton.GetBoneCount()) continue;
            skeleton.SetBoneParent(severed.Bone, severed.Parent);
            skeleton.SetBoneRest(severed.Bone, severed.RestPose);
            skeleton.SetBonePose(severed.Bone, severed.Pose);
            if (skeleton.GetBonePoseScale(severed.Bone).LengthSquared() < 1e-8f)
                skeleton.SetBonePoseScale(severed.Bone, severed.Pose.Basis.Scale);
            ragdoll.SeveredBones.Remove(severed.Bone);
        }
        ragdoll.SeveredRest.Clear();
    }

    private static bool ReleaseBoneForPart(Node puppet, byte partType)
    {
        if (partType == 0 || ActorRagdoll.FindSkeletonFor(puppet) is not { } skeleton) return false;
        var service = ActorHealth.RagdollService();
        var identity = ActorCombat.Of(puppet)?.Identity;
        string? nodeName = identity is not null ? service.PartFor(identity.NpcKey, partType)?.Node : null;
        int index = !string.IsNullOrWhiteSpace(nodeName) ? skeleton.FindBone(nodeName) : -1;
        if (index < 0) return false;
        var ragdoll = ActorRagdoll.Of(puppet);
        bool severed = ragdoll is not null ? DetachBone(ragdoll, skeleton, index) : DetachBoneStatic(skeleton, index);
        if (!severed) return false;
        if (ragdoll is not null && !ReferenceEquals(ragdoll.Skeleton, skeleton) && !ragdoll.SeveredBones.Contains(index))
            ragdoll.SeveredBones.Add(index);
        return true;
    }

    private static bool DetachBoneStatic(Skeleton3D skeleton, int index)
    {
        var global = skeleton.GetBoneGlobalPose(index);
        skeleton.SetBoneParent(index, -1);
        skeleton.SetBoneRest(index, global);
        skeleton.SetBonePosePosition(index, global.Origin);
        skeleton.SetBoneGlobalPose(index, global);
        skeleton.SetBonePoseScale(index, Vector3.Zero);
        return true;
    }

    private static bool DetachBone(ActorRagdoll ragdoll, Skeleton3D skeleton, int index)
    {
        if (!ReferenceEquals(skeleton, ragdoll.Skeleton)) return DetachBoneStatic(skeleton, index);
        if (!ragdoll.SeveredBones.Contains(index))
        {
            ragdoll.SeveredRest.Add((index, skeleton.GetBoneParent(index), skeleton.GetBoneRest(index), skeleton.GetBonePose(index)));
            DetachBoneStatic(skeleton, index);
            ragdoll.SeveredBones.Add(index);
        }
        return true;
    }

    private static void Kick(PhysicalBoneSimulator3D simulator, Vector3 origin, float magnitude)
    {
        foreach (var child in simulator.GetChildren())
        {
            if (child is not PhysicalBone3D body || !GodotObject.IsInstanceValid(body)) continue;
            var away = body.GlobalPosition - origin;
            if (away.LengthSquared() < 1e-6f) away = Vector3.Up;
            body.ApplyCentralImpulse(away.Normalized() * magnitude);
        }
    }
}
