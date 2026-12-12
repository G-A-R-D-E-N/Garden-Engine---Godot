using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class DroppedRefSpawner
{
    public const string DroppedMeta = "fo4_dropped";

    public static string NodeName(string token) => "Dropped_" + token[DroppedItemStates.TokenPrefix.Length..];

    public static void Mark(Node3D node, string token, string id, string baseType, int count)
    {
        node.Name = NodeName(token);
        node.SetMeta("fo4_form_key", token);
        node.SetMeta("fo4_base_form_key", id);
        node.SetMeta("fo4_base_type", baseType);
        node.SetMeta("fo4_count", count);
        node.SetMeta("fo4_dynamic_ref", true);
        node.SetMeta(DroppedMeta, true);
        if (baseType is { Length: > 0 } && ItemRecordTypes.PickupBaseTypes.Contains(baseType))
            node.AddToGroup("movable");
        if (!BuiltObjectSpawner.HasCollision(node)) node.AddChild(BuiltObjectSpawner.Body(node));
    }

    internal static void PromoteClutter(Node3D node)
    {
        if (!PlayRecordAccess.HasRecords)
        {
            ClutterBodies.TryPromote(node);
            return;
        }
        PlayRecordAccess.TryReadRecords(
            records => ClutterBodies.TryPromote(node, new RadicleRecordReader(records)),
            ex => GD.PushWarning($"[Drop] clutter promotion failed: {ex.Message}"));
    }

    public static Node3D? Spawn(Node3D cell, DroppedRef drop)
    {
        if (cell.HasNode(NodeName(drop.Token))) return cell.GetNode<Node3D>(NodeName(drop.Token));
        using var scene = BuiltObjectSpawner.SceneOf(drop.Id);
        if (scene is null || BuiltObjectSpawner.InstantiateBuilt(scene) is not { } node) return null;
        Mark(node, drop.Token, drop.Id, drop.BaseType, drop.Count);
        cell.AddChild(node);
        node.Position = new Vector3((float)drop.X, (float)drop.Y, (float)drop.Z);
        node.Rotation = new Vector3(0f, (float)drop.Yaw, 0f);
        PromoteClutter(node);
        return node;
    }

    // Requires: Restore reads DroppedItemStates.Current, so a load must have applied its section first; rebuild frees every live dropped item before respawning from the registry.
    public static void Restore(Node root, bool rebuild = false)
    {
        if (!GodotObject.IsInstanceValid(root)) return;
        if (root is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            Reconcile(cell, rebuild);
            return;
        }
        foreach (var child in root.GetChildren()) Restore(child, rebuild);
    }

    private static void Reconcile(Node3D cell, bool rebuild)
    {
        if (!GodotObject.IsInstanceValid(cell)) return;
        var live = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var child in cell.GetChildren())
        {
            if (!GodotObject.IsInstanceValid(child) || !child.HasMeta(DroppedMeta)) continue;
            using var tokenMeta = child.GetMeta("fo4_form_key");
            if (tokenMeta.AsString() is { Length: > 0 } token) live[token] = child;
        }
        IReadOnlyCollection<string> kept = rebuild ? Array.Empty<string>() : live.Keys;
        using var cellMeta = cell.GetMeta(CellCompiler.CellFormKeyMetadata);
        var plan = DroppedItemStates.Current.Reconcile(cellMeta.AsString(), kept);
        foreach (var token in rebuild ? live.Keys.ToArray() : plan.Free)
        {
            if (!live.TryGetValue(token, out var existing) || !GodotObject.IsInstanceValid(existing))
            {
                GD.PushWarning($"[Drop] {token}: skipped freeing unresolved dropped item node");
                continue;
            }
            cell.RemoveChild(existing);
            existing.QueueFree();
        }
        foreach (var drop in plan.Spawn)
            if (Spawn(cell, drop) is null) GD.PushWarning($"[Drop] {drop.Token}: its model is not converted; the dropped item is left out");
    }

    // Requires: node is not yet in the tree with its final transform; the result is the lowest model point in the node's own space.
    public static double ModelMinY(Node3D node)
    {
        var low = double.PositiveInfinity;
        Grow(node, Transform3D.Identity, ref low);
        return double.IsFinite(low) ? low : 0;
    }

    private static void Grow(Node node, Transform3D to, ref double low)
    {
        foreach (var child in node.GetChildren())
        {
            var local = child is Node3D spatial ? to * spatial.Transform : to;
            if (child is MeshInstance3D { Mesh: { } mesh })
            {
                var part = local * mesh.GetAabb();
                low = Math.Min(low, part.Position.Y);
            }
            Grow(child, local, ref low);
        }
    }
}
