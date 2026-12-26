using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class DoorTravelStep
{
    private static readonly string[] DoorGroups = ["teleport_doors", "doors"];

    public static string? RefKeyOf(Node3D node) =>
        node.HasMeta(DoorToggle.FormKeyMeta) ? node.GetMeta(DoorToggle.FormKeyMeta).AsString() : null;

    public static Transform3D? LandingOf(Node3D door, DoorOutcome outcome)
    {
        if (door.HasMeta(DoorInteraction.TeleportTransformMeta)) return door.GetMeta(DoorInteraction.TeleportTransformMeta).AsTransform3D();
        if (outcome.Landing is { } random) return RandomLandingTransform(random);
        return null;
    }

    public static Node3D? TargetOf(Node3D door, DoorDestination destination, Transform3D? landing) =>
        landing is { } ? FindIn(door, destination.DoorKey) : null;

    public static void TeleportInCell(Node3D door, Node3D player, Action<Vector3, float> teleport, Transform3D landing, Node3D target)
    {
        var place = CellPlace(landing, target);
        if (door.GetTree()?.CurrentScene is { } scene) CompanionCarry.Rescue(scene, true);
        teleport(place.Origin, (float)place.Basis.GetEuler().Y);
        CompanionCarry.Arrived(player);
        PapyrusRuntime.Find(player)?.PlayerSession.RaisePlayerTeleport((long)Engine.GetProcessFrames());
    }

    private static Transform3D RandomLandingTransform(RandomLanding landing) =>
        new(CellTscnWriter.PlacementBasis(landing.Rotation.X, landing.Rotation.Y, landing.Rotation.Z, 1f),
            new Vector3(landing.Position.X, landing.Position.Z, -landing.Position.Y) * WorldScale.Fo4ToGodot);

    private static Transform3D CellPlace(Transform3D landing, Node3D target)
    {
        var root = CellRootOf(target);
        var world = (root as Node3D)?.GlobalTransform ?? Transform3D.Identity;
        return world * landing;
    }

    public static string? CellKeyOf(Node3D node) =>
        CellOf(node) is { } cell ? cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() : null;

    private static Node? CellRootOf(Node3D target)
    {
        var cell = CellOf(target);
        if (cell is null) return null;
        if (cell.HasMeta(CellCompiler.WorldspaceFormKeyMetadata)) return cell.GetParent();
        return cell;
    }

    private static Node? CellOf(Node3D target)
    {
        Node? cell = target;
        while (cell != null && !cell.HasMeta(CellCompiler.CellFormKeyMetadata)) cell = cell.GetParent();
        return cell;
    }

    private static Node3D? FindIn(Node3D from, string key)
    {
        if (!GodotObject.IsInstanceValid(from)) return null;
        if (from.GetTree() is not { } tree) return null;
        return FindInGroups(tree, key);
    }

    private static Node3D? FindInGroups(SceneTree tree, string key)
    {
        foreach (var group in DoorGroups)
            if (FindInGroup(tree, group, key) is { } found) return found;
        return null;
    }

    private static Node3D? FindInGroup(SceneTree tree, string group, string key)
    {
        foreach (var node in tree.GetNodesInGroup(group))
            if (MatchOf(node, key) is { } hit) return hit;
        return null;
    }

    private static Node3D? MatchOf(Node node, string key)
    {
        if (node is not Node3D candidate) return null;
        if (!GodotObject.IsInstanceValid(candidate)) return null;
        if (!string.Equals(RefKeyOf(candidate), key, StringComparison.OrdinalIgnoreCase)) return null;
        return candidate;
    }
}
