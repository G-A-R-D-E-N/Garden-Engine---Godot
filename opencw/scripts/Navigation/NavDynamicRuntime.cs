using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

public static class NavObstacleBinder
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
            if (GodotObject.IsInstanceValid(host) && host.IsInsideTree() && host.GetWorld3D() is { } world)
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

    private static StringName? _formKeyMetaSn;
    private static StringName? _builtGroupSn;
    private static StringName FormKeyMetaSn => _formKeyMetaSn ??= new("fo4_form_key");
    private static StringName BuiltGroupSn => _builtGroupSn ??= new(BuiltObjectGroups.BuiltGroup);

    internal static int BindExistingBuiltObjects(Node3D cellRoot, string cellKey)
    {
        int bound = 0;
        var builtGroup = BuiltGroupSn;
        var formKeyMeta = FormKeyMetaSn;
        for (int i = 0, count = cellRoot.GetChildCount(); i < count; i++)
        {
            if (cellRoot.GetChild(i) is not Node3D node || !node.IsInGroup(builtGroup) || NavAuthoredRuntime.IsEmbedded(node)) continue;
            string token = node.HasMeta(formKeyMeta) ? ReadFormKeyMeta(node) : node.Name.ToString();
            if (!string.IsNullOrWhiteSpace(token) && Attach(node, token, cellKey) is not null) bound++;
        }
        return bound;
    }

    private static string ReadFormKeyMeta(Node node) { using var m = node.GetMeta(FormKeyMetaSn); return m.AsString(); }

    internal static NavAabb? MeasureWorldBounds(Node3D root)
    {
        if (MeasureLocalBounds(root) is not { } local) return null;
        return ToWorldAabb(root, local);
    }

    internal static NavAabb? MeasureLocalBounds(Node3D root)
    {
        if (DoorSwingPlayer.ClosedBoundsOf(root) is { } closed) return closed;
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
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            AccumulateLocalBounds(node.GetChild(i), invRoot, ref merged);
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
        {
            var cached = ShapeAabbCache.GetValue(heightMap, static s =>
            {
                var hm = (HeightMapShape3D)s;
                bool ok = TryComputeHeightMapAabb(hm.MapWidth, hm.MapDepth, hm.MapData, out var bounds);
                return new CachedShapeAabb(ok, bounds);
            });
            localBox = cached.Box;
            return cached.Valid;
        }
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

    public static NavAabb TransformAabb(Transform3D xform, Aabb box)
    {
        var half = box.Size * 0.5f;
        var center = xform * (box.Position + half);
        var b = xform.Basis;
        double ex = Math.Abs(b.X.X) * half.X + Math.Abs(b.Y.X) * half.Y + Math.Abs(b.Z.X) * half.Z;
        double ey = Math.Abs(b.X.Y) * half.X + Math.Abs(b.Y.Y) * half.Y + Math.Abs(b.Z.Y) * half.Z;
        double ez = Math.Abs(b.X.Z) * half.X + Math.Abs(b.Y.Z) * half.Y + Math.Abs(b.Z.Z) * half.Z;
        return new NavAabb(
            (float)(center.X - ex), (float)(center.Y - ey), (float)(center.Z - ez),
            (float)(center.X + ex), (float)(center.Y + ey), (float)(center.Z + ez));
    }

    private static void MergeTransformed(Transform3D xform, Aabb box, ref NavAabb? merged)
    {
        var part = TransformAabb(xform, box);
        merged = merged is { } cur ? cur.Merge(part) : part;
    }

    private static NavAabb ToWorldAabb(Node3D node, NavAabb local)
    {
        var box = new Aabb(new Vector3(local.MinX, local.MinY, local.MinZ), new Vector3(local.SizeX, local.SizeY, local.SizeZ));
        return TransformAabb(node.GlobalTransform, box);
    }
}

internal sealed partial class NavTileBaker : Node
{
    internal const string BakerNodeName = "DynamicNavTileBaker";
    internal const string DynamicTilesRootName = "DynamicNavTiles";
    internal const string DynamicFallbackMeta = "fo4_nav_dynamic_fallback";
    private const double MaxMainThreadMsPerFrame = 2.0;

    private readonly record struct CompletedBake(long Generation, NavTileBakeJob Job, NavigationMesh NavMesh);

    private readonly NavBakeState<Node3D> _state = new(NavObstacleBinder.Registry);
    private readonly Dictionary<NavTileCoord, Node3D> _tileNodes = [];
    private readonly Queue<CompletedBake> _completedBakes = new();
    private readonly NavDynamicColliderCache _colliders = new();
    private static StringName? _playerGroupSn;
    private Node3D? _tilesRoot;
    private string? _interiorCell;
    private PendingHarvest? _activeHarvest;

    private sealed class PendingHarvest(
        NavTileBakeJob job,
        NavigationMeshSourceGeometryData3D source,
        long generation,
        List<NavDynamicColliderCache.CachedCollider> colliders)
    {
        public readonly NavTileBakeJob Job = job;
        public readonly NavigationMeshSourceGeometryData3D Source = source;
        public readonly long Generation = generation;
        public readonly List<NavDynamicColliderCache.CachedCollider> Colliders = colliders;
        public int Index;
    }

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

    internal static event Action<string?>? CellGeometryChanged;
    internal static void NotifyCellGeometryChanged(string? cellKey) => CellGeometryChanged?.Invoke(cellKey);

    public override void _EnterTree()
    {
        _interiorCell = PlayTravelHost.CurrentInteriorCell;
        NavEditEvents.Changed += OnNavEdit;
        CellGeometryChanged += OnCellGeometryChanged;
    }

    public override void _ExitTree()
    {
        NavEditEvents.Changed -= OnNavEdit;
        CellGeometryChanged -= OnCellGeometryChanged;
        ResetForTransition(null);
    }

    private void OnCellGeometryChanged(string? cellKey) => _colliders.Invalidate(cellKey);

    internal void ResetForTransition(string? destination)
    {
        _interiorCell = destination;
        CancelActiveHarvest();
        _state.ResetForTransition();
        _colliders.Clear();
        ClearPendingCompletedBakes();
        ClearAllTiles();
    }

    private void CancelActiveHarvest()
    {
        if (_activeHarvest is null) return;
        _activeHarvest.Source.Dispose();
        _activeHarvest = null;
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
        if (_completedBakes.Count == 0 && _activeHarvest is null && (_state.Scheduler.PendingCount == 0 || EngineLiveState.IsWorldStreaming)) return;
        double now = Time.GetTicksMsec() / 1000.0;
        long startTicks = Stopwatch.GetTimestamp();
        DrainCompletedBakes(now, startTicks);
        if (EngineLiveState.IsWorldStreaming) return;
        if (_activeHarvest is not null)
        {
            ContinueActiveHarvest(startTicks);
            if (_activeHarvest is not null) return;
        }
        if (_state.Scheduler.PendingCount == 0) return;
        if (Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds >= MaxMainThreadMsPerFrame) return;
        var (px, pz) = FindPlayerPosition();
        var jobs = _state.Scheduler.DequeueReady(now, px, pz);
        if (jobs.Count == 0) return;

        for (int i = 0; i < jobs.Count; i++)
        {
            if (i > 0 && (_activeHarvest is not null || Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds >= MaxMainThreadMsPerFrame))
            {
                _state.Scheduler.CancelBake(jobs[i].Tile);
                _state.Scheduler.MarkDirty(jobs[i].Tile, jobs[i].CellKey, jobs[i].Bounds, now, jobs[i].Priority);
                continue;
            }
            StartAsyncBake(jobs[i], startTicks);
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
        var bounds = _colliders.MeasureFallbackBounds(cellKey, cellRoot);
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
        _colliders.Invalidate(cellKey);
        foreach (var tile in _state.EvictCell(cellKey))
            RemoveTileNode(tile);
    }

    private void OnNavEdit(NavEditEvent edit)
    {
        var mode = NavEditClassifier.Classify(edit.Kind, edit.Bounds);
        if (mode != NavUpdateMode.TileRebake) return;
        _colliders.Invalidate(edit.CellKey);
        double now = Time.GetTicksMsec() / 1000.0;
        var priority = edit.Kind == NavEditKind.CellFallback
            ? NavBakePriority.BackgroundFallback
            : NavBakePriority.ImmediateNearPlayer;
        _state.Scheduler.MarkBoundsDirty(edit.CellKey, edit.Bounds, now, priority);
    }

    private void StartAsyncBake(NavTileBakeJob job, long startTicks)
    {
        if (!TryGetLoadedCell(job.CellKey, out var cellRoot))
        {
            FinishWithoutMesh(job);
            return;
        }
        _activeHarvest = new PendingHarvest(
            job,
            new NavigationMeshSourceGeometryData3D(),
            _state.TransitionGeneration,
            _colliders.GetSnapshot(job.CellKey, cellRoot));
        ContinueActiveHarvest(startTicks);
    }

    private void ContinueActiveHarvest(long startTicks)
    {
        var active = _activeHarvest;
        if (active is null) return;
        if (active.Generation != _state.TransitionGeneration || !TryGetLoadedCell(active.Job.CellKey, out _))
        {
            CancelActiveHarvest();
            if (active.Generation == _state.TransitionGeneration) FinishWithoutMesh(active.Job);
            return;
        }
        if (!NavDynamicColliderCache.HarvestStaticGeometrySlice(active.Colliders, active.Job.PaddedBounds, active.Source, ref active.Index, startTicks, MaxMainThreadMsPerFrame))
            return;
        _activeHarvest = null;
        if (!active.Source.HasData())
        {
            active.Source.Dispose();
            FinishWithoutMesh(active.Job);
            return;
        }
        var navMesh = CreateTileNavMesh(active.Job.Bounds);
        NavigationServer3D.BakeFromSourceGeometryDataAsync(
            navMesh,
            active.Source,
            Callable.From(() => OnBakeComplete(active.Generation, active.Job, navMesh, active.Source)));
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
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || IsQueuedForDeletion() || generation != _state.TransitionGeneration)
        {
            navMesh.Dispose();
            return;
        }
        _completedBakes.Enqueue(new CompletedBake(generation, job, navMesh));
    }

    private void DrainCompletedBakes(double now, long startTicks)
    {
        int applied = 0;
        while (_completedBakes.Count > 0 && (applied == 0 || Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds < MaxMainThreadMsPerFrame))
        {
            var item = _completedBakes.Dequeue();
            ApplyCompletedBake(item.Generation, item.Job, item.NavMesh, now);
            applied++;
        }
    }

    private void ApplyCompletedBake(long generation, NavTileBakeJob job, NavigationMesh navMesh, double now)
    {
        if (!_state.TryCompleteBake(generation, job, now, out var evicted))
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

    private void ClearPendingCompletedBakes()
    {
        while (_completedBakes.Count > 0)
            _completedBakes.Dequeue().NavMesh.Dispose();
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
            for (int i = 0, count = layer0.GetChildCount(); i < count; i++)
            {
                if (layer0.GetChild(i) is not NavigationRegion3D { Enabled: true, NavigationMesh: { } staticMesh } reg) continue;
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

    private static bool IsValidTriangle(Vector3 a, Vector3 b, Vector3 c) =>
        a.IsFinite() && b.IsFinite() && c.IsFinite() && a != b && b != c && c != a;

    internal static Vector3[] FilterFiniteFaces(ReadOnlySpan<Vector3> rawFaces)
    {
        int triCount = rawFaces.Length / 3;
        if (triCount == 0) return Array.Empty<Vector3>();
        int validTris = 0;
        for (int t = 0; t < triCount; t++)
            if (IsValidTriangle(rawFaces[t * 3], rawFaces[t * 3 + 1], rawFaces[t * 3 + 2])) validTris++;
        if (validTris == 0) return Array.Empty<Vector3>();
        if (validTris == triCount && rawFaces.Length == triCount * 3) return rawFaces.ToArray();
        var filtered = new Vector3[validTris * 3];
        int write = 0;
        for (int t = 0; t < triCount; t++)
        {
            int idx = t * 3;
            if (!IsValidTriangle(rawFaces[idx], rawFaces[idx + 1], rawFaces[idx + 2])) continue;
            filtered[write++] = rawFaces[idx];
            filtered[write++] = rawFaces[idx + 1];
            filtered[write++] = rawFaces[idx + 2];
        }
        return filtered;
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
        var group = _playerGroupSn ??= new("player");
        if (GetTree()?.GetFirstNodeInGroup(group) is Node3D player && GodotObject.IsInstanceValid(player))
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
