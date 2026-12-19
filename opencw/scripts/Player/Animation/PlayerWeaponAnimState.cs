using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

public static class UpperBodyBoneMask
{
    public static IReadOnlyList<string> Collect(Skeleton3D skeleton)
    {
        if (!GodotObject.IsInstanceValid(skeleton)) return [];
        var names = new List<string>();
        var parents = new List<int>();
        int count = skeleton.GetBoneCount();
        for (int i = 0; i < count; i++)
        {
            names.Add(skeleton.GetBoneName(i));
            parents.Add(skeleton.GetBoneParent(i));
        }
        return UpperBodyBoneMaskRules.ResolveUpperBodyBones(names, parents);
    }

    public static bool ApplyToNode(AnimationNode node, Skeleton3D skeleton, string skeletonNodeName = "Skeleton3D")
    {
        if (!GodotObject.IsInstanceValid(node) || !GodotObject.IsInstanceValid(skeleton))
        {
            GD.PushWarning("[UpperBodyBoneMask] ApplyToNode skipped: animation node or skeleton is freed; upper-body filter not applied.");
            return false;
        }
        var bones = Collect(skeleton);
        bool enabled = bones.Count > 0;
        foreach (string name in bones)
            node.SetFilterPath(new NodePath($"{skeletonNodeName}:{name}"), true);
        node.FilterEnabled = enabled;
        return enabled;
    }
}
