using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal static class NavObstacleBinder
{
    internal const string ObstacleNodeName = "NavCutObstacle";
    internal const string DynamicTileGroup = "nav_dynamic_tile";

    internal static readonly NavObstacleRegistry Registry = new();
    private static readonly ConditionalWeakTable<Shape3D, CachedShapeAabb> ShapeAabbCache = new();

    private sealed class CachedShapeAabb(bool valid, Aabb box)
    {
        public readonly bool Valid = valid;
        public readonly Aabb Box = box;
    }

    internal static NavigationObstacle3D? Attach(Node3D host, string token, string cellKey, NavAabb? explicitLocalBounds = null, bool carve = true)
    {
        if (!GodotObject.IsInstanceValid(host) || host.IsQueuedForDeletion() || string.IsNullOrWhiteSpace(token)) return null;
        if (LiveObstacle(host) is { } existing)
        {
            Refresh(existing, host, token, cellKey, explicitLocalBounds, carve);
            if (!Registry.TryGet(token, out _) && TryComputePointsAabb(existing.Vertices, out var footprint))
            {
                var pos = footprint.Position;
                var end = footprint.End;
                var bounds = new NavAabb((float)pos.X, 0, (float)pos.Z, (float)end.X, (float)existing.Height, (float)end.Z);
                Register(host, token, cellKey, ToWorldAabb(existing, bounds), existing.CarveNavigationMesh);
            }
            return existing;
        }

        var localBounds = explicitLocalBounds ?? MeasureLocalBounds(host);
        if (localBounds is not { } box || !box.IsFinite || box.FootprintArea < 1e-4f) return null;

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

        Register(host, token, cellKey, ToWorldAabb(host, box), carve);
        obstacle.TreeExiting += () =>
        {
            if (!Registry.TryGet(token, out var prior) || !string.Equals(prior.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) return;
            Registry.Unregister(token);
            if (host.IsInsideTree() && host.GetWorld3D() is { } world)
                NavMapState.MarkTopologyChanged(world.NavigationMap, prior.Bounds);
        };
        return obstacle;
    }

    private static NavigationObstacle3D? LiveObstacle(Node3D host)
    {
        var child = host.GetNodeOrNull<NavigationObstacle3D>(ObstacleNodeName);
        if (child is null || !child.IsQueuedForDeletion()) return child;
        host.RemoveChild(child);
        return null;
    }

    private static void Register(Node3D host, string token, string cellKey, NavAabb worldBounds, bool carve)
    {
        Registry.Register(new NavObstacleFootprint(token, cellKey, worldBounds, (float)host.GlobalRotation.Y, carve));
        if (host.IsInsideTree())
            NavMapState.MarkTopologyChanged(host.GetWorld3D().NavigationMap, worldBounds);
    }

    internal static bool Refresh(NavigationObstacle3D obstacle, Node3D host, string token, string cellKey, NavAabb? explicitLocalBounds, bool carve)
    {
        var localBounds = explicitLocalBounds ?? MeasureLocalBounds(host);
        if (localBounds is not { } box || box.FootprintArea < 1e-4f) return false;
        var worldBounds = ToWorldAabb(host, box);
        Registry.TryGet(token, out var before);
        var verdict = Registry.Refresh(new NavObstacleFootprint(token, cellKey, worldBounds, (float)host.GlobalRotation.Y, carve));
        if (verdict == NavObstacleUpdate.None) return false;
        obstacle.CarveNavigationMesh = carve;
        obstacle.Height = MathF.Max(0.25f, box.SizeY);
        obstacle.Position = new Vector3(0, box.MinY, 0);
        obstacle.Vertices =
        [
            new Vector3(box.MinX, 0, box.MinZ),
            new Vector3(box.MaxX, 0, box.MinZ),
            new Vector3(box.MaxX, 0, box.MaxZ),
            new Vector3(box.MinX, 0, box.MaxZ),
        ];
        if (host.IsInsideTree())
            NavMapState.MarkTopologyChanged(host.GetWorld3D().NavigationMap, before.Bounds.Merge(worldBounds));
        return true;
    }

    internal static bool Detach(Node3D? host, string token)
    {
        bool hadRecord = Registry.TryGet(token, out var prior);
        Registry.Unregister(token);
        if (host is not null && GodotObject.IsInstanceValid(host))
        {
            if (host.GetNodeOrNull<NavigationObstacle3D>(ObstacleNodeName) is { } obstacle)
            {
                host.RemoveChild(obstacle);
                if (!obstacle.IsQueuedForDeletion()) obstacle.QueueFree();
            }
            if (hadRecord && host.IsInsideTree())
                NavMapState.MarkTopologyChanged(host.GetWorld3D().NavigationMap, prior.Bounds);
        }
        return hadRecord;
    }

    internal static bool UpdateMoved(Node3D host, string token, string cellKey, bool carve = true)
    {
        if (!GodotObject.IsInstanceValid(host) || host.IsQueuedForDeletion() || string.IsNullOrWhiteSpace(token)) return false;
        bool hadPrior = Registry.TryGet(token, out var prior);
        if (MeasureWorldBounds(host) is not { } current || !current.IsFinite || current.FootprintArea < 1e-4f)
            return Detach(host, token);
        if (LiveObstacle(host) is null)
            return Attach(host, token, cellKey, carve: carve) is not null;
        if (hadPrior && prior.Bounds.IsFinite && host.IsInsideTree() && host.GetWorld3D() is { } world)
            NavMapState.MarkTopologyChanged(world.NavigationMap, prior.Bounds);
        Register(host, token, cellKey, current, carve);
        return true;
    }

    internal static int BindExistingBuiltObjects(Node3D cellRoot, string cellKey)
    {
        int bound = 0;
        foreach (var child in cellRoot.GetChildren())
        {
            if (child is not Node3D node || !node.IsInGroup(BuiltObjectGroups.BuiltGroup)) continue;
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
            if (TryShapeLocalAabb(shape, out var localBox))
                MergeTransformed(invRoot * collider.GlobalTransform, localBox, ref merged);
        }
        else if (node is MeshInstance3D { Mesh: { } mesh } meshNode)
        {
            MergeTransformed(invRoot * meshNode.GlobalTransform, mesh.GetAabb(), ref merged);
        }
        foreach (var child in node.GetChildren())
            AccumulateLocalBounds(child, invRoot, ref merged);
    }

    internal static bool TryShapeLocalAabb(Shape3D shape, out Aabb localBox)
    {
        if (shape is BoxShape3D box)
        {
            localBox = new Aabb(-box.Size * 0.5f, box.Size);
            return true;
        }
        if (shape is SphereShape3D sphere)
        {
            var r = sphere.Radius;
            localBox = new Aabb(new Vector3(-r, -r, -r), new Vector3(r * 2f, r * 2f, r * 2f));
            return true;
        }
        if (shape is CapsuleShape3D capsule)
        {
            var r = capsule.Radius;
            var h = capsule.Height * 0.5f;
            localBox = new Aabb(new Vector3(-r, -h, -r), new Vector3(r * 2f, capsule.Height, r * 2f));
            return true;
        }
        if (shape is CylinderShape3D cylinder)
        {
            var r = cylinder.Radius;
            var h = cylinder.Height * 0.5f;
            localBox = new Aabb(new Vector3(-r, -h, -r), new Vector3(r * 2f, cylinder.Height, r * 2f));
            return true;
        }
        if (shape is ConcavePolygonShape3D concave)
        {
            var cached = ShapeAabbCache.GetValue(concave, static s =>
            {
                bool ok = TryComputePointsAabb(((ConcavePolygonShape3D)s).GetFaces(), out var bounds);
                return new CachedShapeAabb(ok, bounds);
            });
            localBox = cached.Box;
            return cached.Valid;
        }
        if (shape is ConvexPolygonShape3D convex)
        {
            var cached = ShapeAabbCache.GetValue(convex, static s =>
            {
                bool ok = TryComputePointsAabb(((ConvexPolygonShape3D)s).Points, out var bounds);
                return new CachedShapeAabb(ok, bounds);
            });
            localBox = cached.Box;
            return cached.Valid;
        }
        if (shape is HeightMapShape3D heightMap)
            return TryComputeHeightMapAabb(heightMap.MapWidth, heightMap.MapDepth, heightMap.MapData, out localBox);
        using (var debugMesh = shape.GetDebugMesh())
        {
            if (debugMesh is not null)
            {
                localBox = debugMesh.GetAabb();
                return true;
            }
        }
        localBox = default;
        return false;
    }

    internal static bool TryComputePointsAabb(ReadOnlySpan<Vector3> points, out Aabb box)
    {
        if (points.Length == 0)
        {
            box = default;
            return false;
        }
        var rented = ArrayPool<NavPoint3>.Shared.Rent(points.Length);
        try
        {
            for (int i = 0; i < points.Length; i++)
                rented[i] = new NavPoint3((float)points[i].X, (float)points[i].Y, (float)points[i].Z);
            if (!NavShapeMath.TryComputePointsBounds(rented.AsSpan(0, points.Length), out var b))
            {
                box = default;
                return false;
            }
            box = new Aabb(new Vector3(b.MinX, b.MinY, b.MinZ), new Vector3(b.SizeX, b.SizeY, b.SizeZ));
            return true;
        }
        finally
        {
            ArrayPool<NavPoint3>.Shared.Return(rented);
        }
    }

    internal static bool TryComputeHeightMapAabb(int width, int depth, ReadOnlySpan<double> mapData, out Aabb box)
    {
        if (!NavShapeMath.TryComputeHeightMapBounds(width, depth, mapData, out var b))
        {
            box = default;
            return false;
        }
        box = new Aabb(new Vector3(b.MinX, b.MinY, b.MinZ), new Vector3(b.SizeX, b.SizeY, b.SizeZ));
        return true;
    }

    internal static bool TryComputeHeightMapAabb(int width, int depth, ReadOnlySpan<float> mapData, out Aabb box)
    {
        if (!NavShapeMath.TryComputeHeightMapBounds(width, depth, mapData, out var b))
        {
            box = default;
            return false;
        }
        box = new Aabb(new Vector3(b.MinX, b.MinY, b.MinZ), new Vector3(b.SizeX, b.SizeY, b.SizeZ));
        return true;
    }

    internal static Vector3[] BuildBoxFaces(Vector3 size)
    {
        var pts = NavShapeMath.BuildBoxTrianglePoints((float)size.X, (float)size.Y, (float)size.Z);
        var result = new Vector3[pts.Length];
        for (int i = 0; i < pts.Length; i++)
            result[i] = new Vector3(pts[i].X, pts[i].Y, pts[i].Z);
        return result;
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

    private readonly NavBakeState<Node3D> _state = new(NavObstacleBinder.Registry);
    private readonly Dictionary<NavTileCoord, Node3D> _tileNodes = [];
    private static bool _warnedUnsupportedShape;
    private Node3D? _tilesRoot;
    private string? _interiorCell;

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
        _interiorCell = PlayTravelHost.CurrentInteriorCell;
        NavEditEvents.Changed += OnNavEdit;
    }

    public override void _ExitTree()
    {
        NavEditEvents.Changed -= OnNavEdit;
        ResetForTransition(null);
    }

    internal void ResetForTransition(string? destination)
    {
        _interiorCell = destination;
        _state.ResetForTransition();
        ClearAllTiles();
    }

    public override void _Process(double delta)
    {
        if (!IsInsideTree()) return;
        string? currentInterior = PlayTravelHost.CurrentInteriorCell;
        if (!string.Equals(_interiorCell, currentInterior, StringComparison.Ordinal))
        {
            ResetForTransition(currentInterior);
            return;
        }
        if (_state.Scheduler.PendingCount == 0 || EngineLiveState.IsWorldStreaming) return;
        double now = Time.GetTicksMsec() / 1000.0;
        var (px, pz) = FindPlayerPosition();
        var jobs = _state.Scheduler.DequeueReady(now, px, pz);
        if (jobs.Count == 0) return;

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < jobs.Count; i++)
        {
            if (i > 0 && sw.Elapsed.TotalMilliseconds >= MaxMainThreadMsPerFrame)
            {
                _state.Scheduler.CancelBake(jobs[i].Tile);
                _state.Scheduler.MarkDirty(jobs[i].Tile, jobs[i].CellKey, jobs[i].Bounds, now, jobs[i].Priority);
                continue;
            }
            StartAsyncBake(jobs[i]);
        }
    }

    internal void RegisterCell(Node3D cellRoot, string cellKey)
    {
        if (string.IsNullOrWhiteSpace(cellKey)) return;
        _state.RegisterCell(cellKey, cellRoot);
    }

    internal void RegisterCellIfMissing(Node3D cellRoot, string cellKey)
    {
        if (string.IsNullOrWhiteSpace(cellKey) || TryGetLoadedCell(cellKey, out _)) return;
        _state.RegisterCell(cellKey, cellRoot);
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
        _state.Scheduler.MarkBoundsDirty(cellKey, box, now, NavBakePriority.BackgroundFallback);
        return fallbackRoot;
    }

    internal void EvictCell(string cellKey)
    {
        foreach (var tile in _state.EvictCell(cellKey))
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
        _state.Scheduler.MarkBoundsDirty(edit.CellKey, edit.Bounds, now, priority);
    }

    private void StartAsyncBake(NavTileBakeJob job)
    {
        if (!TryGetLoadedCell(job.CellKey, out var cellRoot))
        {
            FinishWithoutMesh(job);
            return;
        }
        var source = new NavigationMeshSourceGeometryData3D();
        HarvestStaticGeometry(cellRoot, job.PaddedBounds, source);

        if (!source.HasData())
        {
            source.Dispose();
            FinishWithoutMesh(job);
            return;
        }

        var navMesh = CreateTileNavMesh(job.Bounds);
        long generation = _state.TransitionGeneration;
        NavigationServer3D.BakeFromSourceGeometryDataAsync(
            navMesh,
            source,
            Callable.From(() => OnBakeComplete(generation, job, navMesh, source)));
    }

    private void FinishWithoutMesh(NavTileBakeJob job)
    {
        double now = Time.GetTicksMsec() / 1000.0;
        var evicted = _state.Scheduler.CompleteBake(job.Tile, job.Revision, now, out _);
        foreach (var coord in evicted) RemoveTileNode(coord);
    }

    private void OnBakeComplete(long generation, NavTileBakeJob job, NavigationMesh navMesh, NavigationMeshSourceGeometryData3D source)
    {
        source.Dispose();
        double now = Time.GetTicksMsec() / 1000.0;
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || IsQueuedForDeletion()
            || !_state.TryCompleteBake(generation, job, now, out var evicted))
        {
            navMesh.Dispose();
            return;
        }
        foreach (var coord in evicted) RemoveTileNode(coord);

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
        if (!TryGetLoadedCell(job.CellKey, out var cellRoot)) return;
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
        const float cellSize = 0.25f;
        const float cellHeight = 0.25f;
        float maxStepHeight = cellHeight * 2.0f;
        return new NavigationMesh
        {
            AgentRadius = MathF.Ceiling(NavProfile.Biped.RadiusMeters / cellSize) * cellSize,
            AgentHeight = MathF.Ceiling(NavProfile.Biped.HeightMeters / cellHeight) * cellHeight,
            AgentMaxClimb = maxStepHeight,
            AgentMaxSlope = 45.0f,
            CellSize = cellSize,
            CellHeight = cellHeight,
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
                if (!NavObstacleBinder.TryShapeLocalAabb(shape, out var localBox)) continue;
                if (!IntersectsWorldAabb(collider.GlobalTransform, localBox, paddedBounds)) continue;
                HarvestShape(shape, collider.GlobalTransform, source);
            }
        }
        foreach (var child in node.GetChildren())
            HarvestStaticGeometry(child, paddedBounds, source);
    }

    private static void HarvestShape(Shape3D shape, Transform3D xform, NavigationMeshSourceGeometryData3D source)
    {
        if (shape is ConcavePolygonShape3D concave)
        {
            AddFiniteFaces(source, concave.GetFaces(), xform);
            return;
        }
        if (shape is BoxShape3D box)
        {
            source.AddFaces(NavObstacleBinder.BuildBoxFaces(box.Size), xform);
            return;
        }
        if (shape is CylinderShape3D cylinder)
        {
            AddNavPoints(source, NavGeometryHarvest.BuildCylinderFaces(cylinder.Radius, cylinder.Height), xform);
            return;
        }
        if (shape is CapsuleShape3D capsule)
        {
            AddNavPoints(source, NavGeometryHarvest.BuildCapsuleFaces(capsule.Radius, capsule.Height), xform);
            return;
        }
        if (shape is SphereShape3D sphere)
        {
            AddNavPoints(source, NavGeometryHarvest.BuildSphereFaces(sphere.Radius), xform);
            return;
        }
        if (shape is HeightMapShape3D heightMap)
        {
            AddNavPoints(source, NavGeometryHarvest.BuildHeightMapFaces(heightMap.MapWidth, heightMap.MapDepth, heightMap.MapData), xform);
            return;
        }
        if (shape is SeparationRayShape3D || shape is WorldBoundaryShape3D)
            return;
        using var debugMesh = shape.GetDebugMesh();
        if (debugMesh?.GetFaces() is { Length: >= 3 } debugFaces)
        {
            AddFiniteFaces(source, debugFaces, xform);
            return;
        }
        if (!_warnedUnsupportedShape)
        {
            _warnedUnsupportedShape = true;
            GD.PushWarning($"[Nav] Dynamic bake skipped non-mesh collider type {shape.GetType().Name}.");
        }
    }

    private static void AddFiniteFaces(NavigationMeshSourceGeometryData3D source, Vector3[] rawFaces, Transform3D xform)
    {
        if (rawFaces.Length < 3) return;
        var points = new NavPoint3[rawFaces.Length];
        for (int i = 0; i < rawFaces.Length; i++)
            points[i] = new NavPoint3((float)rawFaces[i].X, (float)rawFaces[i].Y, (float)rawFaces[i].Z);
        AddNavPoints(source, NavGeometryHarvest.FilterFiniteTriangles(points), xform);
    }

    private static void AddNavPoints(NavigationMeshSourceGeometryData3D source, NavPoint3[] pts, Transform3D xform)
    {
        if (pts.Length < 3) return;
        var faces = new Vector3[pts.Length];
        for (int i = 0; i < pts.Length; i++)
            faces[i] = new Vector3(pts[i].X, pts[i].Y, pts[i].Z);
        source.AddFaces(faces, xform);
    }

    private static bool IntersectsWorldAabb(Transform3D xform, Aabb local, NavAabb target)
    {
        var pos = local.Position;
        var end = local.End;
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
        return NavGeometryHarvest.IntersectsXz(new NavAabb(minX, minY, minZ, maxX, maxY, maxZ), target);
    }

    private bool TryGetLoadedCell(string cellKey, out Node3D cellRoot)
    {
        if (_state.FindCell(cellKey) is { } target && GodotObject.IsInstanceValid(target)
            && target.IsInsideTree() && !target.IsQueuedForDeletion())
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
