using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal static class NavObstacleBinder
{
    internal const string ObstacleNodeName = "NavCutObstacle";
    internal const string DynamicTileGroup = "nav_dynamic_tile";

    internal static readonly NavObstacleRegistry Registry = new();

    internal static NavigationObstacle3D? Attach(Node3D host, string token, string cellKey, NavAabb? explicitLocalBounds = null, bool carve = true)
    {
        if (!GodotObject.IsInstanceValid(host) || string.IsNullOrWhiteSpace(token)) return null;
        if (host.GetNodeOrNull<NavigationObstacle3D>(ObstacleNodeName) is { } existing) return existing;

        var localBounds = explicitLocalBounds ?? MeasureLocalBounds(host);
        if (localBounds is not { } box || box.FootprintArea < 1e-4f) return null;

        float height = MathF.Max(0.25f, box.SizeY);
        var obstacle = new NavigationObstacle3D
        {
            Name = ObstacleNodeName,
            AffectNavigationMesh = true,
            CarveNavigationMesh = carve,
            AvoidanceEnabled = true,
            Height = height,
            Position = new Vector3(0, box.MinY, 0),
            Vertices =
            [
                new Vector3(box.MinX, 0, box.MinZ),
                new Vector3(box.MaxX, 0, box.MinZ),
                new Vector3(box.MaxX, 0, box.MaxZ),
                new Vector3(box.MinX, 0, box.MaxZ),
            ],
        };
        host.AddChild(obstacle);

        var worldBounds = ToWorldAabb(host, box);
        Registry.Register(new NavObstacleFootprint(token, cellKey, worldBounds, (float)host.GlobalRotation.Y, carve));
        host.TreeExiting += () => Registry.Unregister(token);
        if (host.IsInsideTree())
            NavMapState.MarkTopologyChanged(host.GetWorld3D().NavigationMap, worldBounds);
        return obstacle;
    }

    internal static bool Detach(Node3D? host, string token)
    {
        bool hadRecord = Registry.TryGet(token, out var prior);
        Registry.Unregister(token);
        if (host is not null && GodotObject.IsInstanceValid(host))
        {
            if (host.GetNodeOrNull<NavigationObstacle3D>(ObstacleNodeName) is { } obstacle)
                obstacle.QueueFree();
            if (hadRecord && host.IsInsideTree())
                NavMapState.MarkTopologyChanged(host.GetWorld3D().NavigationMap, prior.Bounds);
        }
        return hadRecord;
    }

    internal static int BindExistingBuiltObjects(Node3D cellRoot, string cellKey)
    {
        int bound = 0;
        foreach (var child in cellRoot.GetChildren())
        {
            if (child is not Node3D node || !node.IsInGroup(BuiltObjectSpawner.BuiltGroup)) continue;
            var token = node.HasMeta("fo4_form_key") ? node.GetMeta("fo4_form_key").AsString() : node.Name.ToString();
            if (string.IsNullOrWhiteSpace(token)) continue;
            if (Attach(node, token, cellKey) is not null) bound++;
        }
        return bound;
    }

    internal static NavAabb? MeasureWorldBounds(Node3D root)
    {
        if (MeasureLocalBounds(root) is not { } local) return null;
        return ToWorldAabb(root, local);
    }

    internal static NavAabb? MeasureLocalBounds(Node3D root)
    {
        var invRoot = root.GlobalTransform.AffineInverse();
        NavAabb? merged = null;
        AccumulateLocalBounds(root, invRoot, ref merged);
        return merged;
    }

    private static void AccumulateLocalBounds(Node node, Transform3D invRoot, ref NavAabb? merged)
    {
        if (node is CollisionShape3D { Disabled: false, Shape: { } shape } collider)
        {
            if (shape.GetDebugMesh() is { } debugMesh)
                MergeTransformed(invRoot * collider.GlobalTransform, debugMesh.GetAabb(), ref merged);
        }
        else if (node is MeshInstance3D { Mesh: { } mesh } meshNode)
        {
            MergeTransformed(invRoot * meshNode.GlobalTransform, mesh.GetAabb(), ref merged);
        }
        foreach (var child in node.GetChildren())
            AccumulateLocalBounds(child, invRoot, ref merged);
    }

    private static void MergeTransformed(Transform3D xform, Aabb box, ref NavAabb? merged)
    {
        var pos = box.Position;
        var end = box.End;
        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        for (int ix = 0; ix < 2; ix++)
        {
            for (int iy = 0; iy < 2; iy++)
            {
                for (int iz = 0; iz < 2; iz++)
                {
                    var corner = xform * new Vector3(ix == 0 ? pos.X : end.X, iy == 0 ? pos.Y : end.Y, iz == 0 ? pos.Z : end.Z);
                    float x = (float)corner.X, y = (float)corner.Y, z = (float)corner.Z;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (z < minZ) minZ = z;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                    if (z > maxZ) maxZ = z;
                }
            }
        }
        var part = new NavAabb(minX, minY, minZ, maxX, maxY, maxZ);
        merged = merged is { } cur ? cur.Merge(part) : part;
    }

    private static NavAabb ToWorldAabb(Node3D node, NavAabb local)
    {
        var box = new Aabb(new Vector3(local.MinX, local.MinY, local.MinZ), new Vector3(local.SizeX, local.SizeY, local.SizeZ));
        NavAabb? world = null;
        MergeTransformed(node.GlobalTransform, box, ref world);
        return world ?? local;
    }
}

internal sealed partial class NavTileBaker : Node
{
    internal const string BakerNodeName = "DynamicNavTileBaker";
    internal const string DynamicTilesRootName = "DynamicNavTiles";
    internal const string DynamicFallbackMeta = "fo4_nav_dynamic_fallback";
    private const double MaxMainThreadMsPerFrame = 2.0;

    private readonly NavDirtyScheduler _scheduler = new();
    private readonly Dictionary<NavTileCoord, Node3D> _tileNodes = [];
    private readonly Dictionary<string, WeakReference<Node3D>> _cells = new(StringComparer.OrdinalIgnoreCase);
    private Node3D? _tilesRoot;

    internal static NavTileBaker? EnsureFor(Node host)
    {
        if (!GodotObject.IsInstanceValid(host) || !host.IsInsideTree() || host.GetTree()?.Root is not { } root)
            return null;
        if (root.GetNodeOrNull<NavTileBaker>(BakerNodeName) is { } existing)
            return existing;
        var baker = new NavTileBaker { Name = BakerNodeName };
        root.AddChild(baker);
        return baker;
    }

    public override void _EnterTree()
    {
        NavEditEvents.Changed += OnNavEdit;
    }

    public override void _ExitTree()
    {
        NavEditEvents.Changed -= OnNavEdit;
        ClearAllTiles();
    }

    public override void _Process(double delta)
    {
        if (_scheduler.PendingCount == 0 || !IsInsideTree()) return;
        double now = Time.GetTicksMsec() / 1000.0;
        var (px, pz) = FindPlayerPosition();
        var jobs = _scheduler.DequeueReady(now, px, pz);
        if (jobs.Count == 0) return;

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < jobs.Count; i++)
        {
            if (i > 0 && sw.Elapsed.TotalMilliseconds >= MaxMainThreadMsPerFrame)
            {
                _scheduler.CancelBake(jobs[i].Tile);
                _scheduler.MarkDirty(jobs[i].Tile, jobs[i].CellKey, jobs[i].Bounds, now, jobs[i].Priority);
                continue;
            }
            StartAsyncBake(jobs[i]);
        }
    }

    internal void RegisterCell(Node3D cellRoot, string cellKey)
    {
        if (string.IsNullOrWhiteSpace(cellKey)) return;
        _cells[cellKey] = new WeakReference<Node3D>(cellRoot);
    }

    internal Node3D? EnqueueCellFallback(Node3D cellRoot, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || !cellRoot.IsInsideTree()) return null;
        var bounds = NavObstacleBinder.MeasureWorldBounds(cellRoot);
        if (bounds is not { } box || box.FootprintArea < 1.0f) return null;

        RegisterCell(cellRoot, cellKey);
        var fallbackRoot = cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName);
        if (fallbackRoot is null)
        {
            fallbackRoot = new Node3D { Name = NavmeshBuilder.RootName };
            fallbackRoot.SetMeta(DynamicFallbackMeta, true);
            cellRoot.AddChild(fallbackRoot);
        }
        double now = Time.GetTicksMsec() / 1000.0;
        _scheduler.MarkBoundsDirty(cellKey, box, now, NavBakePriority.BackgroundFallback);
        return fallbackRoot;
    }

    internal void EvictCell(string cellKey)
    {
        _cells.Remove(cellKey);
        NavObstacleBinder.Registry.RemoveCell(cellKey);
        foreach (var tile in _scheduler.EvictCell(cellKey))
            RemoveTileNode(tile);
    }

    private void OnNavEdit(NavEditEvent edit)
    {
        var mode = NavEditClassifier.Classify(edit.Kind, edit.Bounds);
        if (mode != NavUpdateMode.TileRebake) return;
        double now = Time.GetTicksMsec() / 1000.0;
        var priority = edit.Kind == NavEditKind.CellFallback
            ? NavBakePriority.BackgroundFallback
            : NavBakePriority.ImmediateNearPlayer;
        _scheduler.MarkBoundsDirty(edit.CellKey, edit.Bounds, now, priority);
    }

    private void StartAsyncBake(NavTileBakeJob job)
    {
        var source = new NavigationMeshSourceGeometryData3D();
        if (TryGetCell(job.CellKey, out var cellRoot))
            HarvestStaticGeometry(cellRoot, job.PaddedBounds, source);
        else if (GetTree()?.Root is { } sceneRoot)
            HarvestStaticGeometry(sceneRoot, job.PaddedBounds, source);

        if (!source.HasData())
        {
            FinishWithoutMesh(job);
            return;
        }

        var navMesh = CreateTileNavMesh(job.Bounds);
        NavigationServer3D.BakeFromSourceGeometryDataAsync(
            navMesh,
            source,
            Callable.From(() => OnBakeComplete(job, navMesh)));
    }

    private void FinishWithoutMesh(NavTileBakeJob job)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        var evicted = _scheduler.CompleteBake(job.Tile, job.Revision, now, out _);
        foreach (var coord in evicted) RemoveTileNode(coord);
    }

    private void OnBakeComplete(NavTileBakeJob job, NavigationMesh navMesh)
    {
        if (!IsInsideTree()) return;
        double now = Time.GetTicksMsec() / 1000.0;
        var evicted = _scheduler.CompleteBake(job.Tile, job.Revision, now, out bool stale);
        foreach (var coord in evicted) RemoveTileNode(coord);
        if (stale) return;

        EnsureTilesRoot();
        RemoveTileNode(job.Tile);

        var holder = new Node3D { Name = $"Tile_{job.Tile.X}_{job.Tile.Z}" };
        holder.AddToGroup(NavObstacleBinder.DynamicTileGroup);
        var region = new NavigationRegion3D
        {
            Name = "Region",
            NavigationMesh = navMesh,
            NavigationLayers = NavmeshBuilder.BothLayers,
        };
        holder.AddChild(region);
        AddBoundaryPortals(holder, job, navMesh);
        _tilesRoot!.AddChild(holder);
        _tileNodes[job.Tile] = holder;

        if (_tilesRoot.GetWorld3D() is { } world)
            NavMapState.MarkTopologyChanged(world.NavigationMap, job.Bounds);
    }

    private void AddBoundaryPortals(Node3D holder, NavTileBakeJob job, NavigationMesh navMesh)
    {
        if (!TryGetCell(job.CellKey, out var cellRoot)) return;
        var dynEdges = ExtractBorderEdges(navMesh, job.Bounds, fromDynamic: true);
        if (dynEdges.Count == 0) return;

        var staticEdges = new List<NavBorderEdge>();
        var layer0 = cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName);
        if (layer0 is not null && !layer0.HasMeta(DynamicFallbackMeta))
        {
            foreach (var child in layer0.GetChildren())
            {
                if (child is not NavigationRegion3D { Enabled: true, NavigationMesh: { } staticMesh } reg) continue;
                if (reg.HasMeta(NavmeshBuilder.DoorMeta)) continue;
                staticEdges.AddRange(ExtractBorderEdges(staticMesh, job.PaddedBounds, fromDynamic: false, reg.GlobalTransform));
            }
        }
        if (staticEdges.Count == 0) return;

        var portals = NavBoundaryStitcher.FindPortals(dynEdges, staticEdges);
        for (int i = 0; i < portals.Count; i++)
        {
            var portal = portals[i];
            holder.AddChild(new NavigationLink3D
            {
                Name = $"Stitch_{i}",
                Bidirectional = true,
                NavigationLayers = NavmeshBuilder.BothLayers,
                StartPosition = new Vector3(portal.Start.X, portal.Start.Y, portal.Start.Z),
                EndPosition = new Vector3(portal.End.X, portal.End.Y, portal.End.Z),
            });
        }
    }

    private static List<NavBorderEdge> ExtractBorderEdges(NavigationMesh mesh, NavAabb box, bool fromDynamic, Transform3D? transform = null)
    {
        var edges = new List<NavBorderEdge>();
        var verts = mesh.GetVertices();
        if (verts.Length < 3) return edges;
        int polyCount = mesh.GetPolygonCount();
        var xform = transform ?? Transform3D.Identity;
        const float borderTolerance = 0.6f;

        for (int p = 0; p < polyCount; p++)
        {
            var poly = mesh.GetPolygon(p);
            for (int k = 0; k < poly.Length; k++)
            {
                int i0 = poly[k];
                int i1 = poly[(k + 1) % poly.Length];
                if (i0 < 0 || i1 < 0 || i0 >= verts.Length || i1 >= verts.Length) continue;
                var a = xform * verts[i0];
                var b = xform * verts[i1];
                float mx = (float)(a.X + b.X) * 0.5f;
                float mz = (float)(a.Z + b.Z) * 0.5f;
                if (!box.ContainsXz(mx, mz)) continue;
                bool nearEdge = MathF.Abs(mx - box.MinX) <= borderTolerance
                    || MathF.Abs(mx - box.MaxX) <= borderTolerance
                    || MathF.Abs(mz - box.MinZ) <= borderTolerance
                    || MathF.Abs(mz - box.MaxZ) <= borderTolerance;
                if (nearEdge)
                    edges.Add(new NavBorderEdge(
                        new NavPoint3((float)a.X, (float)a.Y, (float)a.Z),
                        new NavPoint3((float)b.X, (float)b.Y, (float)b.Z),
                        fromDynamic));
            }
        }
        return edges;
    }

    private static NavigationMesh CreateTileNavMesh(NavAabb tileBounds)
    {
        var yMin = tileBounds.MinY - 4.0f;
        var yMax = tileBounds.MaxY + 8.0f;
        return new NavigationMesh
        {
            AgentRadius = NavProfile.Biped.RadiusMeters,
            AgentHeight = NavProfile.Biped.HeightMeters,
            AgentMaxClimb = 0.5f,
            AgentMaxSlope = 45.0f,
            CellSize = 0.25f,
            CellHeight = 0.2f,
            BorderSize = 0.5f,
            FilterLedgeSpans = true,
            FilterLowHangingObstacles = true,
            FilterWalkableLowHeightSpans = true,
            FilterBakingAabb = new Aabb(
                new Vector3(tileBounds.MinX, yMin, tileBounds.MinZ),
                new Vector3(tileBounds.SizeX, MathF.Max(2.0f, yMax - yMin), tileBounds.SizeZ)),
        };
    }

    private static void HarvestStaticGeometry(Node node, NavAabb paddedBounds, NavigationMeshSourceGeometryData3D source)
    {
        if (node is CharacterBody3D || node is Area3D || node.IsInGroup("actors")) return;
        if (node is StaticBody3D body && (body.CollisionLayer & PhysicsLayers.FlightMask) != 0)
        {
            foreach (var child in body.GetChildren())
            {
                if (child is not CollisionShape3D { Disabled: false, Shape: { } shape } collider) continue;
                if (shape.GetDebugMesh() is not { } debugMesh) continue;
                var localBox = debugMesh.GetAabb();
                if (!IntersectsWorldAabb(collider.GlobalTransform, localBox, paddedBounds)) continue;
                source.AddMesh(debugMesh, collider.GlobalTransform);
            }
        }
        foreach (var child in node.GetChildren())
            HarvestStaticGeometry(child, paddedBounds, source);
    }

    private static bool IntersectsWorldAabb(Transform3D xform, Aabb local, NavAabb target)
    {
        var center = xform * local.GetCenter();
        float radius = (float)local.Size.Length() * 0.5f;
        return (float)center.X + radius >= target.MinX
            && (float)center.X - radius <= target.MaxX
            && (float)center.Z + radius >= target.MinZ
            && (float)center.Z - radius <= target.MaxZ;
    }

    private bool TryGetCell(string cellKey, out Node3D cellRoot)
    {
        if (_cells.TryGetValue(cellKey, out var weak) && weak.TryGetTarget(out var target) && GodotObject.IsInstanceValid(target))
        {
            cellRoot = target;
            return true;
        }
        cellRoot = null!;
        return false;
    }

    private (float X, float Z) FindPlayerPosition()
    {
        if (GetTree()?.GetFirstNodeInGroup("player") is Node3D player && GodotObject.IsInstanceValid(player))
            return ((float)player.GlobalPosition.X, (float)player.GlobalPosition.Z);
        return (0f, 0f);
    }

    private void EnsureTilesRoot()
    {
        if (_tilesRoot is not null && GodotObject.IsInstanceValid(_tilesRoot)) return;
        _tilesRoot = new Node3D { Name = DynamicTilesRootName };
        AddChild(_tilesRoot);
    }

    private void RemoveTileNode(NavTileCoord tile)
    {
        if (_tileNodes.Remove(tile, out var node) && GodotObject.IsInstanceValid(node))
            node.QueueFree();
    }

    private void ClearAllTiles()
    {
        foreach (var node in _tileNodes.Values)
            if (GodotObject.IsInstanceValid(node)) node.QueueFree();
        _tileNodes.Clear();
    }
}
