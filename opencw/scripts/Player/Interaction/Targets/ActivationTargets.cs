using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public static class ActivationTargets
{
    private static string Text(Node3D node, string key) => node.HasMeta(key) ? node.GetMeta(key).AsString() : "";

    public static ActivationTarget From(Node3D node)
    {
        var groups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in node.GetGroups()) groups.Add(group.ToString());
        return new ActivationTarget(
            Text(node, "fo4_form_key"), Text(node, "fo4_base_form_key"), Text(node, "fo4_base_type"), groups,
            node.HasMeta("fo4_count") ? node.GetMeta("fo4_count").AsInt32() : 0,
            node.HasMeta("fo4_owner") ? node.GetMeta("fo4_owner").AsString() : null,
            node.HasMeta("fo4_owner_no_crime") && node.GetMeta("fo4_owner_no_crime").AsBool(),
            node.HasMeta("fo4_owner_rank") ? node.GetMeta("fo4_owner_rank").AsInt32() : 0,
            node);
    }
}
