using Godot;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal sealed class PlayCellSpawnSearch
{
    private static readonly Vector3[] CardinalDirections = [Vector3.Right, Vector3.Left, Vector3.Forward, Vector3.Back];

    private readonly Node3D _host;
    private readonly float _standingHeight;
    private readonly float _shoulderWidth;
    private readonly Aabb _bounds;

    internal PlayCellSpawnSearch(Node3D host, float standingHeight, float shoulderWidth, Aabb bounds)
    {
        _host = host;
        _standingHeight = standingHeight;
        _shoulderWidth = shoulderWidth;
        _bounds = bounds;
    }

    internal static Aabb BoundsOf(Node root)
    {
        Aabb? gathered = null;
        GatherBounds(root, ref gathered);
        return gathered ?? new Aabb(Vector3.Zero, Vector3.One);
    }

    internal static IEnumerable<Node3D> GroupNodes(SceneTree tree, string group)
    {
        foreach (var node in tree.GetNodesInGroup(group))
            if (node is Node3D node3d) yield return node3d;
    }

    internal static Node3D? DoorByKey(SceneTree tree, string doorKey)
    {
        return FindDoorInGroup(tree, "teleport_doors", doorKey) ?? FindDoorInGroup(tree, "doors", doorKey);
    }

    private static Node3D? FindDoorInGroup(SceneTree tree, string group, string doorKey)
    {
        foreach (var door in GroupNodes(tree, group))
        {
            if (!GodotObject.IsInstanceValid(door) || !door.HasMeta(CellTscnWriter.FormKeyMeta)) continue;
            using var meta = door.GetMeta(CellTscnWriter.FormKeyMeta);
            if (string.Equals(meta.AsString(), doorKey, System.StringComparison.OrdinalIgnoreCase))
                return door;
        }
        return null;
    }

    internal (Vector3, float)? FindSpawn(Vector3 spawnPoint) =>
        FromSpawnPoint(spawnPoint) ?? FromCocMarker() ?? FromTeleportDoors() ?? FromMarkers() ?? FromGrid();

    private static void GatherBounds(Node node, ref Aabb? bounds)
    {
        if (node is VisualInstance3D vis and not Light3D)
        {
            Aabb world = vis.GlobalTransform * vis.GetAabb();
            bounds = bounds is Aabb b ? b.Merge(world) : world;
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            GatherBounds(node.GetChild(i), ref bounds);
    }

    private IEnumerable<Node3D> GroupNodes(string group) =>
        GodotObject.IsInstanceValid(_host) && _host.GetTree() is { } tree ? GroupNodes(tree, group) : [];

    private (Vector3, float)? FromSpawnPoint(Vector3 spawnPoint)
    {
        if (spawnPoint == Vector3.Zero) return null;
        float spawnX = (float)spawnPoint.X;
        float spawnY = (float)spawnPoint.Y;
        float spawnZ = (float)spawnPoint.Z;
        var origin = spawnPoint;
        float? settled = SpawnSettle.ResolveSpawn(
            spawnY,
            (above, below) => SettleOnFloor(origin, above, below, out var body) is Vector3 feet ? new SettleFloor((float)feet.Y, (long)body.Id) : null,
            (fromY, feetY) => RayUp(origin, fromY, feetY),
            (above, depth) => HasCollisionNear(origin, above, depth));
        if (settled is float y)
        {
            var point = new Vector3(spawnX, y, spawnZ);
            GD.Print($"[PlayCell] using the manual SpawnPoint {spawnPoint}, settled to {point}.");
            return (point, 0f);
        }
        GD.PushWarning($"[PlayCell] the manual SpawnPoint {spawnPoint} has no standable floor under it; ignoring it.");
        return null;
    }

    private bool _warnedMissingWorld;

    private World3D? ResolveWorld(string caller)
    {
        if (GodotObject.IsInstanceValid(_host) && _host.GetWorld3D() is { } world) return world;
        if (!_warnedMissingWorld)
        {
            _warnedMissingWorld = true;
            GD.PushWarning($"[PlayCell] {caller} skipped: spawn search host is invalid or has no World3D.");
        }
        return null;
    }

    private bool HasCollisionNear(Vector3 point, float above, float depth)
    {
        if (ResolveWorld(nameof(HasCollisionNear)) is not { } world || world.DirectSpaceState is not { } space) return false;
        using var query = PhysicsRayQueryParameters3D.Create(point + Vector3.Up * above, point + Vector3.Down * depth, PhysicsLayers.PlayerMask);
        using var hit = space.IntersectRay(query);
        return hit.Count > 0;
    }

    private SettleRayHit? RayUp(Vector3 point, float fromY, float feetY)
    {
        if (ResolveWorld(nameof(RayUp)) is not { } world || world.DirectSpaceState is not { } space) return null;
        var from = new Vector3(point.X, fromY, point.Z);
        var feet = new Vector3(point.X, feetY, point.Z);
        using var query = PhysicsRayQueryParameters3D.Create(from, feet, PhysicsLayers.PlayerMask);
        using var hit = space.IntersectRay(query);
        if (hit.Count == 0) return null;
        using var ridVar = hit["rid"];
        using var posVar = hit["position"];
        return new SettleRayHit((long)ridVar.AsRid().Id, (float)posVar.AsVector3().Y);
    }

    private (Vector3, float)? FromCocMarker()
    {
        foreach (var marker in CocMarkers())
        {
            float yaw = (float)marker.GlobalRotation.Y;
            for (int i = 0; i < SpawnFloorSearchRules.CocStartHeights.Count; i++)
                if (SettleOnFloor(marker.GlobalPosition, SpawnFloorSearchRules.CocStartHeights[i]) is Vector3 point)
                {
                    GD.Print($"[PlayCell] spawning on the cell's marker heading {marker.Name}.");
                    return (point, yaw);
                }
            GD.Print($"[PlayCell] marker heading {marker.Name} has no floor under it, trying something else.");
        }
        return null;
    }

    private IEnumerable<Node3D> CocMarkers()
    {
        foreach (var node in GroupNodes("coc_markers")) yield return node;
        foreach (var node in Descendants(_host))
            if (!node.IsInGroup("coc_markers") &&
                SpawnFloorSearchRules.IsCocMarkerName(node.Name.ToString(), Services.CellCompiler.CocMarkerEditorId))
                yield return node;
    }

    private static IEnumerable<Node3D> Descendants(Node node)
    {
        for (int i = 0; i < node.GetChildCount(); i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Node3D node3d) yield return node3d;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private (Vector3, float)? FromTeleportDoors()
    {
        foreach (var door in GroupNodes("teleport_doors"))
        {
            var forward = door.GlobalTransform.Basis.Z.Normalized();
            float yaw = (float)door.GlobalRotation.Y;
            for (int i = 0; i < SpawnFloorSearchRules.TeleportDoorOffsets.Count; i++)
                if (SettleOnFloor(door.GlobalPosition + forward * SpawnFloorSearchRules.TeleportDoorOffsets[i], 2.5f) is Vector3 point)
                {
                    GD.Print($"[PlayCell] spawning at teleport door {door.Name}.");
                    return (point, yaw);
                }
        }
        return null;
    }

    private (Vector3, float)? FromMarkers()
    {
        for (int i = 0; i < SpawnFloorSearchRules.SpawnMarkerGroups.Count; i++)
        {
            string group = SpawnFloorSearchRules.SpawnMarkerGroups[i];
            foreach (var marker in GroupNodes(group))
                if (SettleOnFloor(marker.GlobalPosition, 3f) is Vector3 point)
                {
                    GD.Print($"[PlayCell] spawning at {group} marker {marker.Name}.");
                    return (point, (float)marker.GlobalRotation.Y);
                }
        }
        return null;
    }

    private (Vector3, float)? FromGrid()
    {
        Vector3 centre = _bounds.GetCenter();
        Vector3? best = null;
        double bestScore = double.MaxValue;
        const int gridDiv = SpawnFloorSearchRules.GridDivisions;

        for (int i = 0; i < gridDiv; i++)
            for (int j = 0; j < gridDiv; j++)
            {
                double x = SpawnFloorSearchRules.ComputeGridSampleCoord(_bounds.Position.X, _bounds.End.X, i, gridDiv);
                double z = SpawnFloorSearchRules.ComputeGridSampleCoord(_bounds.Position.Z, _bounds.End.Z, j, gridDiv);
                var start = new Vector3((float)x, (float)_bounds.End.Y, (float)z);

                if (SettleOnFloor(start, 5f) is not Vector3 floor) continue;
                if (SpawnFloorSearchRules.IsCloserToCenter(floor.X, floor.Z, centre.X, centre.Z, bestScore, out double score))
                {
                    bestScore = score;
                    best = floor;
                }
            }

        if (best is not Vector3 point) return null;
        GD.Print("[PlayCell] no usable marker, fell back to a floor scan.");
        return (point, 0f);
    }

    private Vector3? SettleOnFloor(Vector3 candidate, float startAbove, float maxBelow = 80f) => SettleOnFloor(candidate, startAbove, maxBelow, out _);

    private Vector3? SettleOnFloor(Vector3 candidate, float startAbove, float maxBelow, out Rid floorBody)
    {
        floorBody = default;
        if (ResolveWorld(nameof(SettleOnFloor)) is not { } world || world.DirectSpaceState is not { } space) return null;
        var from = candidate + Vector3.Up * startAbove;
        var to = candidate + Vector3.Down * maxBelow;

        Vector3 floor;
        using (var downQuery = PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.PlayerMask))
        using (var hit = space.IntersectRay(downQuery))
        {
            if (hit.Count == 0) return null;
            using var normalVar = hit["normal"];
            if (!SpawnFloorSearchRules.IsStandableFloorNormal((float)normalVar.AsVector3().Y)) return null;
            using var posVar = hit["position"];
            using var ridVar = hit["rid"];
            floor = posVar.AsVector3();
            floorBody = ridVar.AsRid();
        }
        Vector3 feet = floor + Vector3.Up * SpawnFloorSearchRules.FloorFootClearance;

        using (var headQuery = PhysicsRayQueryParameters3D.Create(
            feet + Vector3.Up * SpawnFloorSearchRules.HeadRayStartOffset, feet + Vector3.Up * _standingHeight, PhysicsLayers.PlayerMask))
        using (var head = space.IntersectRay(headQuery))
            if (head.Count > 0) return null;

        Vector3 chest = feet + Vector3.Up * SpawnFloorSearchRules.ChestHeightOffset;
        int blocked = 0;
        foreach (var dir in CardinalDirections)
        {
            using var sideQuery = PhysicsRayQueryParameters3D.Create(chest, chest + dir * _shoulderWidth, PhysicsLayers.PlayerMask);
            using var side = space.IntersectRay(sideQuery);
            if (side.Count > 0) blocked++;
        }
        return SpawnFloorSearchRules.HasSideClearance(blocked) ? feet : null;
    }
}
