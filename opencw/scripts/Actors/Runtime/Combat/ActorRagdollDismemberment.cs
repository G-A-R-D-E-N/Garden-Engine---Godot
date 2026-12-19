using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class ActorRagdollDismemberment
{
    private static readonly ConditionalWeakTable<Skeleton3D, List<(int Bone, (int Parent, Transform3D RestPose, Transform3D Pose) State)>> StaticSeveredRest = new();

    public static bool TryRecordSeveredBone<T>(List<(int Bone, T State)> records, int bone, T state)
    {
        for (int i = 0; i < records.Count; i++)
            if (records[i].Bone == bone) return false;
        records.Add((bone, state));
        return true;
    }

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
        RestoreEntries(skeleton, ragdoll.SeveredRest, ragdoll.SeveredBones);
        RestoreStaticSeveredBones(skeleton);
    }

    public static void RestoreStaticSeveredBones(Skeleton3D skeleton)
    {
        if (!GodotObject.IsInstanceValid(skeleton) || !StaticSeveredRest.TryGetValue(skeleton, out var entries)) return;
        foreach (var severed in entries)
            RestoreBone(skeleton, severed.Bone, severed.State.Parent, severed.State.RestPose, severed.State.Pose);
        entries.Clear();
    }

    private static void RestoreEntries(
        Skeleton3D skeleton,
        List<(int Bone, int Parent, Transform3D RestPose, Transform3D Pose)> entries,
        List<int>? severedBones)
    {
        foreach (var severed in entries)
        {
            if (RestoreBone(skeleton, severed.Bone, severed.Parent, severed.RestPose, severed.Pose))
                severedBones?.Remove(severed.Bone);
        }
        entries.Clear();
    }

    private static bool RestoreBone(Skeleton3D skeleton, int bone, int parent, Transform3D restPose, Transform3D pose)
    {
        if (bone < 0 || bone >= skeleton.GetBoneCount()) return false;
        skeleton.SetBoneParent(bone, parent);
        skeleton.SetBoneRest(bone, restPose);
        skeleton.SetBonePose(bone, pose);
        if (skeleton.GetBonePoseScale(bone).LengthSquared() < 1e-8f)
            skeleton.SetBonePoseScale(bone, pose.Basis.Scale);
        return true;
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
        return ragdoll is not null ? DetachBone(ragdoll, skeleton, index) : DetachBoneStatic(skeleton, index);
    }

    private static bool DetachBoneStatic(Skeleton3D skeleton, int index)
    {
        var entries = StaticSeveredRest.GetOrCreateValue(skeleton);
        TryRecordSeveredBone(entries, index, (skeleton.GetBoneParent(index), skeleton.GetBoneRest(index), skeleton.GetBonePose(index)));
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
