using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public static class ActivationTargets
{
    private static string ActivationTargetText(Node3D node, string key)
    {
        if (!node.HasMeta(key)) return "";
        using var meta = node.GetMeta(key);
        return meta.AsString();
    }

    private static string? ActivationTargetOptionalText(Node3D node, string key)
    {
        if (!node.HasMeta(key)) return null;
        using var meta = node.GetMeta(key);
        return meta.AsString();
    }

    private static int ActivationTargetInt(Node3D node, string key)
    {
        if (!node.HasMeta(key)) return 0;
        using var meta = node.GetMeta(key);
        return meta.AsInt32();
    }

    private static bool ActivationTargetBool(Node3D node, string key)
    {
        if (!node.HasMeta(key)) return false;
        using var meta = node.GetMeta(key);
        return meta.AsBool();
    }

    public static ActivationTarget From(Node3D node)
    {
        var groups = new HashSet<string>(StringComparer.Ordinal);
        if (!GodotObject.IsInstanceValid(node))
        {
            GD.PushWarning("[Activation] activation target node is freed; using an empty target.");
            return new ActivationTarget("", "", "", groups, 0, null, false, 0, node);
        }
        foreach (var group in node.GetGroups()) groups.Add(group.ToString());
        var refKey = ActivationTargetText(node, "fo4_form_key");
        var target = new ActivationTarget(
            refKey, ActivationTargetText(node, "fo4_base_form_key"), ActivationTargetText(node, "fo4_base_type"), groups,
            ActivationTargetInt(node, "fo4_count"),
            ActivationTargetOptionalText(node, "fo4_owner"),
            ActivationTargetBool(node, "fo4_owner_no_crime"),
            ActivationTargetInt(node, "fo4_owner_rank"),
            node);
        return ReferenceOverrides.Current.TryGetOwner(refKey, out var held)
            ? target with { Owner = held.Owner, OwnerNoCrime = held.NoCrime, OwnerRank = 0 }
            : target;
    }
}
