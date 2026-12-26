using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal sealed class NavDynamicColliderCache
{
    internal readonly record struct CachedCollider(Shape3D Shape, Transform3D Transform, NavAabb WorldBox);

    private readonly Dictionary<string, List<CachedCollider>> _cellColliders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<Shape3D, Vector3[]> FilteredFaceCache = new();
    private static StringName? _actorsGroupSn;
    private static StringName ActorsGroupSn => _actorsGroupSn ??= new("actors");
    private static bool _warnedUnsupportedShape;

    internal void Clear() => _cellColliders.Clear();

    internal void Invalidate(string? cellKey)
    {
        if (string.IsNullOrWhiteSpace(cellKey)) _cellColliders.Clear();
        else _cellColliders.Remove(cellKey);
    }

    internal NavAabb? MeasureFallbackBounds(string cellKey, Node3D cellRoot)
    {
        NavAabb? box = TryMeasureTerrainBounds(cellRoot);
        var colliders = GetOrBuild(cellKey, cellRoot);
        for (int i = 0; i < colliders.Count; i++)
        {
            var wb = colliders[i].WorldBox;
            if (!wb.IsFinite) continue;
            box = box is { } cur ? cur.Merge(wb) : wb;
        }
        return box ?? NavObstacleBinder.MeasureWorldBounds(cellRoot);
    }

    internal void HarvestStaticGeometry(string cellKey, Node3D cellRoot, NavAabb paddedBounds, NavigationMeshSourceGeometryData3D source)
    {
        var colliders = GetOrBuild(cellKey, cellRoot);
        int index = 0;
        HarvestStaticGeometrySlice(colliders, paddedBounds, source, ref index, 0, double.PositiveInfinity);
    }

    internal List<CachedCollider> GetSnapshot(string cellKey, Node3D cellRoot) => GetOrBuild(cellKey, cellRoot);

    internal static bool HarvestStaticGeometrySlice(
        List<CachedCollider> colliders,
        NavAabb paddedBounds,
        NavigationMeshSourceGeometryData3D source,
        ref int index,
        long startTicks,
        double budgetMs)
    {
        int visited = 0;
        while (index < colliders.Count)
        {
            if (visited > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds >= budgetMs)
                return false;
            var entry = colliders[index++];
            visited++;
            if (!NavGeometryHarvest.IntersectsXz(entry.WorldBox, paddedBounds)) continue;
            if (!GodotObject.IsInstanceValid(entry.Shape)) continue;
            HarvestShape(entry.Shape, entry.Transform, source);
        }
        return true;
    }

    private List<CachedCollider> GetOrBuild(string cellKey, Node3D cellRoot)
    {
        if (!_cellColliders.TryGetValue(cellKey, out var colliders))
        {
            colliders = new List<CachedCollider>(128);
            CollectCellColliders(cellRoot, colliders);
            _cellColliders[cellKey] = colliders;
        }
        return colliders;
    }

    private static NavAabb? TryMeasureTerrainBounds(Node3D cellRoot)
    {
        if (cellRoot.GetNodeOrNull<MeshInstance3D>("Terrain") is not { Mesh: { } mesh } terrain) return null;
        var box = NavObstacleBinder.TransformAabb(terrain.GlobalTransform, mesh.GetAabb());
        return box.IsFinite && box.FootprintArea >= 1.0f
            ? new NavAabb(box.MinX, box.MinY - 4f, box.MinZ, box.MaxX, box.MaxY + 128f, box.MaxZ)
            : null;
    }

    private static bool IsNonColliderLeaf(Node node) =>
        node is CollisionShape3D or OccluderInstance3D
            or NavigationRegion3D or NavigationObstacle3D or Light3D or ReflectionProbe
            or Marker3D or AudioStreamPlayer3D or GpuParticles3D;

    private static void CollectCellColliders(Node node, List<CachedCollider> colliders)
    {
        if (IsNonColliderLeaf(node) || node is CharacterBody3D or Area3D || node.IsInGroup(ActorsGroupSn)) return;
        if (node is StaticBody3D body && (body.CollisionLayer & PhysicsLayers.FlightMask) != 0)
        {
            for (int i = 0, count = body.GetChildCount(); i < count; i++)
            {
                if (body.GetChild(i) is not CollisionShape3D { Disabled: false, Shape: { } shape } collider) continue;
                if (!NavObstacleBinder.TryShapeLocalAabb(shape, out var localBox)) continue;
                var xform = collider.GlobalTransform;
                colliders.Add(new CachedCollider(shape, xform, NavObstacleBinder.TransformAabb(xform, localBox)));
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectCellColliders(node.GetChild(i), colliders);
    }

    private static void HarvestShape(Shape3D shape, Transform3D xform, NavigationMeshSourceGeometryData3D source)
    {
        if (shape is ConcavePolygonShape3D concave)
        {
            var faces = FilteredFaceCache.GetValue(concave, static s => NavTileBaker.FilterFiniteFaces(((ConcavePolygonShape3D)s).GetFaces()));
            if (faces.Length >= 3) source.AddFaces(faces, xform);
            return;
        }
        if (shape is BoxShape3D box) { source.AddFaces(NavObstacleBinder.BuildBoxFaces(box.Size), xform); return; }
        if (shape is CylinderShape3D cylinder) { AddNavPoints(source, NavGeometryHarvest.BuildCylinderFaces(cylinder.Radius, cylinder.Height), xform); return; }
        if (shape is CapsuleShape3D capsule) { AddNavPoints(source, NavGeometryHarvest.BuildCapsuleFaces(capsule.Radius, capsule.Height), xform); return; }
        if (shape is SphereShape3D sphere) { AddNavPoints(source, NavGeometryHarvest.BuildSphereFaces(sphere.Radius), xform); return; }
        if (shape is HeightMapShape3D heightMap) { AddNavPoints(source, NavGeometryHarvest.BuildHeightMapFaces(heightMap.MapWidth, heightMap.MapDepth, heightMap.MapData), xform); return; }
        if (shape is SeparationRayShape3D || shape is WorldBoundaryShape3D) return;
        var debugFaces = FilteredFaceCache.GetValue(shape, static s =>
        {
            using var debugMesh = s.GetDebugMesh();
            return debugMesh?.GetFaces() is { Length: >= 3 } raw ? NavTileBaker.FilterFiniteFaces(raw) : Array.Empty<Vector3>();
        });
        if (debugFaces.Length >= 3) { source.AddFaces(debugFaces, xform); return; }
        if (!_warnedUnsupportedShape)
        {
            _warnedUnsupportedShape = true;
            GD.PushWarning($"[Nav] Dynamic bake skipped non-mesh collider type {shape.GetType().Name}.");
        }
    }

    private static void AddNavPoints(NavigationMeshSourceGeometryData3D source, NavPoint3[] pts, Transform3D xform)
    {
        if (pts.Length < 3) return;
        var faces = new Vector3[pts.Length];
        for (int i = 0; i < pts.Length; i++)
            faces[i] = new Vector3(pts[i].X, pts[i].Y, pts[i].Z);
        source.AddFaces(faces, xform);
    }
}
