using Godot;
using OpenCommonwealth.Core.Hkx;

namespace OpenCommonwealth.Services.Hkx;

/// <summary>
/// Godot Skeleton3D wrapper over <see cref="ActorBoneLookup"/> for unified case-insensitive
/// Head/Neck/bone resolution across eyes, voice, hair, IK, skinning, and camera code.
/// </summary>
public static class SkeletonBoneLookup
{
    public static int FindHeadBone(Skeleton3D? skeleton)
    {
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton)) return -1;
        return ActorBoneLookup.TryFindHeadBone(skeleton.FindBone, skeleton.GetBoneCount(), skeleton.GetBoneName, out int idx, out _)
            ? idx
            : -1;
    }

    public static bool TryFindHeadBone(Skeleton3D? skeleton, out int index, out string boneName)
    {
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton))
        {
            index = -1;
            boneName = string.Empty;
            return false;
        }
        return ActorBoneLookup.TryFindHeadBone(skeleton.FindBone, skeleton.GetBoneCount(), skeleton.GetBoneName, out index, out boneName);
    }

    public static int FindBoneIgnoreCase(Skeleton3D? skeleton, params string[] candidates)
    {
        if (skeleton is null || !GodotObject.IsInstanceValid(skeleton)) return -1;
        return ActorBoneLookup.FindBoneIndex(skeleton.FindBone, skeleton.GetBoneCount(), skeleton.GetBoneName, candidates);
    }
}
