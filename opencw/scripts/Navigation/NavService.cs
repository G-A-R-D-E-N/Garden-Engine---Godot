using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using NavObstacleBounds = OpenCommonwealth.Services.Navigation.NavObstacleBounds;

namespace OpenCommonwealth;

public static class NavService
{
    public const string WalkerName = "NavWalker";
    public static readonly NodePath WalkerPath = new(WalkerName);
    public const float ReachTolerance = NavMapState.ReachTolerance;

    public static IDoorVerdictSource DoorVerdicts { get; set; } = Services.Navigation.RadicleDoorVerdictSource.Instance;

    internal static readonly DynamicNavcutRegistry Navcuts = new();

    internal static int NavcutCount => Navcuts.Count;

    public static INavGlobalMapService GlobalMapService { get; set; } = NavGlobalMapService.Instance;

    private static readonly Dictionary<string, HashSet<NavigationRegion3D>> DoorRegions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, NavAabb> PlatformBounds = new(StringComparer.OrdinalIgnoreCase);
    private static bool _pluginsWarned;
    private const string NavcutBoundMeta = "fo4_navcut_bound";
    private const string PlatformBoundMeta = "fo4_platform_bound";
    private static readonly HashSet<ulong> NavAwaitingResume = new();

    internal static int DoorRevision(Rid map) => NavMapState.DoorRevision(map);

    internal static bool DoorUpdatePending(Rid map) => NavMapState.DoorUpdatePending(map);

    static NavService()
    {
        Services.Ui.Trade.ContainerLedger.Current.LockChanged += RefreshDoors;
        Services.Interaction.ScriptedLockLevels.Changed += RefreshDoors;
        NavigationServer3D.MapChanged += NavMapState.PublishDoorMap;
        ContainerLedger.Current.TakenChanged += NavAuthoredRuntime.QueueRefresh;
        ActorEnableState.Changed += NavAuthoredRuntime.QueueRefresh;
    }

    public static Node3D? AttachCell(Node3D cellRoot, string cellScenePath)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return null;
        if (cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName) is { } existing) return existing;
        var cellKey = CellKeyOf(cellRoot, cellScenePath);
        var path = NavmeshCache.ResolveSidecarPath(cellScenePath, static p => ResourceLoader.Exists(p));
        if (!ResourceLoader.Exists(path))
            return TryAttachRadicleNavmesh(cellRoot, cellKey) ?? AttachFallbackNav(cellRoot, cellKey);
        try
        {
            using var packed = GD.Load<PackedScene>(path);
            return AttachLoadedSidecar(cellRoot, cellKey, path, packed);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Nav] {path}: {ex.Message}");
            EngineLiveState.Readiness.Fail(Services.Papyrus.LiveState.Subsystem.Nav, ex);
            return null;
        }
    }

    public static void AttachCellAsync(Node3D cellRoot, string cellScenePath)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName) is not null)
            return;
        var cellKey = CellKeyOf(cellRoot, cellScenePath);
        var path = NavmeshCache.ResolveSidecarPath(cellScenePath, static p => ResourceLoader.Exists(p));
        if (!ResourceLoader.Exists(path))
        {
            BuildRadicleNavmeshInBackground(cellRoot.GetInstanceId(), cellKey);
            return;
        }
        if (ResourceLoader.HasCached(path))
        {
            AttachCell(cellRoot, cellScenePath);
            return;
        }
        if (NavSidecarLoader.EnsureFor(cellRoot) is { } loader)
        {
            loader.Enqueue(cellRoot, cellKey, path);
            return;
        }
        AttachCell(cellRoot, cellScenePath);
    }

    internal static Node3D? AttachLoadedSidecar(Node3D cellRoot, string cellKey, string path, PackedScene? packed)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return null;
        if (cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName) is { } existing) return existing;
        try
        {
            if (packed?.Instantiate<Node3D>() is not { } nav)
            {
                EngineLiveState.Readiness.Fail(Services.Papyrus.LiveState.Subsystem.Nav, new InvalidDataException($"{path}: the sidecar did not load as a scene"));
                return null;
            }
            if (NavmeshBuilder.VersionOf(nav) != NavmeshBuilder.Version)
            {
                GD.PrintErr($"[Nav] {path}: sidecar version {NavmeshBuilder.VersionOf(nav)}, expected {NavmeshBuilder.Version}");
                EngineLiveState.Readiness.Fail(Services.Papyrus.LiveState.Subsystem.Nav, new InvalidDataException($"{path}: sidecar version {NavmeshBuilder.VersionOf(nav)}, expected {NavmeshBuilder.Version}"));
                nav.Free();
                return null;
            }
            WarnPluginsChanged(path, nav, cellKey);
            cellRoot.AddChild(nav);
            BindDynamicCell(cellRoot, cellKey, nav);
            return nav;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Nav] {path}: {ex.Message}");
            EngineLiveState.Readiness.Fail(Services.Papyrus.LiveState.Subsystem.Nav, ex);
            return null;
        }
    }

    private static void BuildRadicleNavmeshInBackground(ulong cellId, string cellKey) =>
        Task.Run(() =>
        {
            Node3D? nav = null;
            try
            {
                nav = NavRadicleRuntime.BuildCellNavmesh(cellKey);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                GD.PushWarning($"[Nav] {cellKey}: runtime NAVM build failed: {ex.Message}");
            }
            finally
            {
                Callable.From(() => AttachBuiltNavmesh(cellId, cellKey, nav)).CallDeferred();
            }
        });

    private static void AttachBuiltNavmesh(ulong cellId, string cellKey, Node3D? nav)
    {
        if (GodotObject.InstanceFromId(cellId) is not Node3D cellRoot || cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName) is not null)
        {
            nav?.Free();
            return;
        }
        if (!cellRoot.IsInsideTree())
        {
            nav?.Free();
            NavAwaitingResume.Add(cellId);
            return;
        }
        if (nav is null)
        {
            AttachFallbackNav(cellRoot, cellKey);
            return;
        }
        cellRoot.AddChild(nav);
        BindDynamicCell(cellRoot, cellKey, nav);
    }

    private static Node3D? TryAttachRadicleNavmesh(Node3D cellRoot, string cellKey)
    {
        var nav = NavRadicleRuntime.TryBuildCellNavmesh(cellRoot, cellKey);
        if (nav is not null) BindDynamicCell(cellRoot, cellKey, nav);
        return nav;
    }

    public static Node3D? AttachFallbackNav(Node3D cellRoot, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || !cellRoot.IsInsideTree()) return null;
        var baker = NavTileBaker.EnsureFor(cellRoot);
        if (baker is null) return null;
        var fallback = baker.EnqueueCellFallback(cellRoot, cellKey);
        if (fallback is not null) BindDynamicCell(cellRoot, cellKey, fallback);
        return fallback;
    }

    internal static void ResumeCells(IEnumerable<Node3D> cells)
    {
        foreach (var cellRoot in cells)
        {
            var key = CellKeyOf(cellRoot, cellRoot.SceneFilePath);
            NavObstacleBinder.BindExistingBuiltObjects(cellRoot, key);
            if (cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName) is not { } nav)
            {
                if (NavAwaitingResume.Contains(cellRoot.GetInstanceId())) AttachCellAsync(cellRoot, cellRoot.SceneFilePath);
                continue;
            }
            RegisterDoorRegions(nav);
            if (NavTileBaker.EnsureFor(cellRoot) is not { } baker) continue;
            if (nav.HasMeta(NavTileBaker.DynamicFallbackMeta)) baker.EnqueueCellFallback(cellRoot, key);
            else baker.RegisterCell(cellRoot, key);
        }
        NavAwaitingResume.Clear();
        RefreshDoors(null);
    }

    public static void NotifyObjectPlaced(Node3D node, string token, string cellKey, bool isStructural = false)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(token)) return;
        var worldBounds = NavObstacleBinder.MeasureWorldBounds(node) ?? default;
        if (NavAuthoredRuntime.TryEmbed(node))
        {
            NotifyNavMeshTopologyChanged(node, worldBounds);
            return;
        }
        if (worldBounds.FootprintArea < 1e-4f) return;
        SyncMovingPlatform(node, token, worldBounds);
        SyncNavcutFromRecords(node, token, cellKey, false);
        string? baseKey = node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : null;
        var facts = RadicleObstacleFacts.Of(baseKey);
        bool structural = isStructural || facts.Structural;
        NavObstacleBinder.Attach(node, token, cellKey, MeasureCutBounds(node, facts), NavObstacleBounds.ShouldCarve(facts.Signature, structural, worldBounds));
        var kind = structural ? NavEditKind.StructureAdded : NavEditKind.ObstacleAdded;
        if (NavEditClassifier.Classify(kind, worldBounds) == NavUpdateMode.TileRebake)
        {
            if (NavTileBaker.EnsureFor(node) is { } baker) RegisterOwningCell(baker, node, cellKey);
            NavEditEvents.Publish(new NavEditEvent(token, cellKey, kind, worldBounds, (float)node.GlobalRotation.Y));
        }
    }

    private static NavAabb? MeasureCutBounds(Node3D node, RadicleObstacleFacts facts)
    {
        if (!GodotObject.IsInstanceValid(node)) return null;
        var local = facts.LocalBounds();
        return local is { } b ? new NavAabb(b.MinX, b.MinY, b.MinZ, b.MaxX, b.MaxY, b.MaxZ) : null;
    }

    public static void RefreshObject(Node3D node, string token, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(token)) return;
        if (node.GetNodeOrNull<NavigationObstacle3D>(NavObstacleBinder.ObstacleNodeName) is not { } obstacle) return;
        var worldBounds = NavObstacleBinder.MeasureWorldBounds(node) ?? default;
        if (worldBounds.FootprintArea < 1e-4f) return;
        string? baseKey = node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : null;
        var facts = RadicleObstacleFacts.Of(baseKey);
        var resolvedCell = string.IsNullOrEmpty(cellKey) ? NavDoorCarve.CellKeyFor(node) : cellKey;
        NavTileBaker.NotifyCellGeometryChanged(resolvedCell);
        NavObstacleBinder.Refresh(obstacle, node, token, resolvedCell, MeasureCutBounds(node, facts), NavObstacleBounds.ShouldCarve(facts.Signature, facts.Structural, worldBounds));
    }

    public static void NotifyObjectMoved(Node3D node, string token, string cellKey)
    {
        if (GodotObject.IsInstanceValid(node))
        {
            NavTileBaker.NotifyCellGeometryChanged(string.IsNullOrEmpty(cellKey) ? NavDoorCarve.CellKeyFor(node) : cellKey);
            NavAuthoredRuntime.PublishEmbedded(node);
            if (NavObstacleBinder.MeasureWorldBounds(node) is { IsFinite: true } movedBounds)
                SyncMovingPlatform(node, token, movedBounds);
        }
        RefreshObject(node, token, cellKey);
        SyncNavcutFromRecords(node, token, cellKey, true);
    }

    internal static bool SegmentBlockedByNavcut(Vector3 from, Vector3 to, string cellKey) =>
        NavcutBlocking.SegmentBlocked(
            new NavPoint3((float)from.X, (float)from.Y, (float)from.Z),
            new NavPoint3((float)to.X, (float)to.Y, (float)to.Z),
            Navcuts, cellKey, ignoreContainingStart: true);

    private static void SyncNavcutFromRecords(Node3D node, string token, string cellKey, bool allowMove)
    {
        if (!node.HasMeta("fo4_base_form_key") || NavAuthoredRuntime.IsEmbedded(node)) return;
        var baseKey = node.GetMeta("fo4_base_form_key").AsString();
        if (string.IsNullOrWhiteSpace(baseKey) || string.IsNullOrWhiteSpace(token)) return;
        var read = PlayRecordAccess.TryReadActiveRecords(records => NavcutRecords.TryReadLocalBounds(new RadicleRecordReader(records), baseKey, out var local) ? local : (NavAabb?)null, out var localBounds, ex => GD.PushWarning($"NavService.SyncNavcut record read failed: {ex.Message}"));
        if (!read)
        {
            GD.PushWarning($"NavService.SyncNavcut {token} base {baseKey}: record read failed; navcut bounds unavailable.");
            return;
        }
        if (localBounds is not { } local)
        {
            GD.PushWarning($"NavService.SyncNavcut {token} base {baseKey}: no OBND navcut bounds; dynamic cut not registered.");
            return;
        }
        var pos = node.GlobalPosition;
        var footprint = NavcutFootprint.WorldFromLocal(token, cellKey, local, (float)pos.X, (float)pos.Y, (float)pos.Z, (float)node.GlobalRotation.Y);
        if (allowMove && Navcuts.TryGet(token, out _)) Navcuts.Move(token, footprint.Bounds, footprint.YawRadians);
        else Navcuts.Register(footprint);
        BindNavcutLifetime(node, token);
        NotifyNavMeshTopologyChanged(node, footprint.Bounds);
    }

    private static void BindNavcutLifetime(Node3D node, string token)
    {
        if (node.HasMeta(NavcutBoundMeta)) return;
        node.SetMeta(NavcutBoundMeta, true);
        NavcutFootprint? parked = null;
        node.TreeExiting += () =>
        {
            if (!Navcuts.TryGet(token, out var cut)) return;
            parked = cut;
            Navcuts.Remove(token);
        };
        node.TreeEntered += () =>
        {
            if (parked is not { } cut || ContainerLedger.Current.IsTaken(token)) return;
            parked = null;
            Navcuts.Register(cut);
            NotifyNavMeshTopologyChanged(node, cut.Bounds);
        };
    }

    private static void SyncMovingPlatform(Node3D node, string token, NavAabb currentBounds, NavAabb? previousBounds = null)
    {
        if (!currentBounds.IsFinite || !node.HasMeta("fo4_base_form_key")) return;
        string baseKey = node.GetMeta("fo4_base_form_key").AsString();
        if (string.IsNullOrWhiteSpace(baseKey)) return;
        if (!NavcutRecords.IsMovingPlatformSignature(RadicleObstacleFacts.Of(baseKey).Signature)) return;
        NavAabb prev = previousBounds is { IsFinite: true } pb
            ? pb
            : (PlatformBounds.TryGetValue(token, out var saved) ? saved : currentBounds);
        float dx = ((currentBounds.MinX + currentBounds.MaxX) - (prev.MinX + prev.MaxX)) * 0.5f;
        float dy = ((currentBounds.MinY + currentBounds.MaxY) - (prev.MinY + prev.MaxY)) * 0.5f;
        float dz = ((currentBounds.MinZ + currentBounds.MaxZ) - (prev.MinZ + prev.MaxZ)) * 0.5f;
        PlatformBounds[token] = currentBounds;
        NavWalkerMotion.Platforms.Update(token, currentBounds, dx, dy, dz);
        if (!node.HasMeta(PlatformBoundMeta))
        {
            node.SetMeta(PlatformBoundMeta, true);
            node.TreeExiting += () => RemoveMovingPlatform(token);
        }
    }

    private static void RemoveMovingPlatform(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        PlatformBounds.Remove(token);
        NavWalkerMotion.Platforms.Remove(token);
    }

    private static void NotifyNavMeshTopologyChanged(Node3D node, NavAabb bounds)
    {
        if (GodotObject.IsInstanceValid(node) && node.IsInsideTree()) NavMapState.MarkTopologyChanged(node.GetWorld3D().NavigationMap, bounds);
    }

    public static void NotifyObjectRemoved(Node3D? node, string token, string cellKey, NavAabb worldBounds, bool isStructural = false)
    {
        RemoveMovingPlatform(token);
        if (Navcuts.Remove(token) && node is not null && GodotObject.IsInstanceValid(node)) NotifyNavMeshTopologyChanged(node, worldBounds);
        NavObstacleBinder.Detach(node, token);
        if (node is not null && GodotObject.IsInstanceValid(node) && NavAuthoredRuntime.IsEmbedded(node))
        {
            NavAuthoredRuntime.SetEmbeddedActive(node, false);
            return;
        }
        var kind = isStructural ? NavEditKind.StructureRemoved : NavEditKind.ObstacleRemoved;
        if (NavEditClassifier.Classify(kind, worldBounds) == NavUpdateMode.TileRebake)
        {
            if (node is not null && GodotObject.IsInstanceValid(node) && NavTileBaker.EnsureFor(node) is { } baker)
                RegisterOwningCell(baker, node, cellKey);
            NavEditEvents.Publish(new NavEditEvent(token, cellKey, kind, worldBounds));
        }
    }

    public static void NotifyObjectMoved(Node3D node, string token, string cellKey, NavAabb previousBounds, bool isStructural = false)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(token)) return;
        if (NavObstacleBinder.MeasureWorldBounds(node) is not { } currentBounds || !currentBounds.IsFinite)
        {
            NotifyObjectRemoved(node, token, cellKey, previousBounds, isStructural);
            return;
        }
        if (NavAuthoredRuntime.IsEmbedded(node))
        {
            NotifyNavMeshTopologyChanged(node, previousBounds.IsFinite ? previousBounds.Merge(currentBounds) : currentBounds);
            return;
        }
        SyncMovingPlatform(node, token, currentBounds, previousBounds);
        SyncNavcutFromRecords(node, token, cellKey, true);
        var kind = isStructural ? NavEditKind.StructureAdded : NavEditKind.ObstacleMoved;
        if (NavEditClassifier.Classify(kind, currentBounds) == NavUpdateMode.ObstacleCut
            && (!previousBounds.IsFinite || NavEditClassifier.Classify(kind, previousBounds) == NavUpdateMode.ObstacleCut))
        {
            NavObstacleBinder.UpdateMoved(node, token, cellKey);
            return;
        }
        NavObstacleBinder.Detach(node, token);
        if (NavTileBaker.EnsureFor(node) is { } baker) RegisterOwningCell(baker, node, cellKey);
        if (previousBounds.IsFinite)
            NavEditEvents.Publish(new NavEditEvent(token, cellKey, NavEditKind.ObstacleRemoved, previousBounds));
        NavEditEvents.Publish(new NavEditEvent(token, cellKey, kind, currentBounds, (float)node.GlobalRotation.Y));
    }

    internal static void NotifyNodeMoved(Node3D node, string token, NavAabb? previousBounds)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(token)) return;
        string cellKey = OwningCellKey(node) ?? string.Empty;
        var prev = previousBounds ?? new NavAabb(float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN);
        NotifyObjectMoved(node, token, cellKey, prev);
    }

    public static void NotifyDoorStateChanged(Node3D door, bool isOpen)
    {
        if (!GodotObject.IsInstanceValid(door) || door.IsQueuedForDeletion() || door.IsInGroup("teleport_doors")) return;
        var doorKey = DoorOpenAccess.KeyOf(door);
        if (string.IsNullOrWhiteSpace(doorKey)) return;
        ApplyDoorState(doorKey, door, isOpen);
    }

    private static void ApplyDoorState(string key, Node3D? door, bool? isOpen = null)
    {
        bool teleport = door?.IsInGroup("teleport_doors") == true;
        var state = NavDoorObstaclePolicy.Resolve(key, ContainerLedger.Current, DoorVerdicts, isOpen, teleport);
        if (door is not null && !teleport)
        {
            string token = NavDoorObstaclePolicy.DoorObstacleToken(key);
            if (state.CutObstacle)
                NavObstacleBinder.Attach(door, token, OwningCellKey(door) ?? string.Empty);
            else
                NavObstacleBinder.Detach(door, token);
        }
        if (!DoorRegions.TryGetValue(key, out var regions)) return;
        foreach (var region in regions)
        {
            if (region.Enabled == state.RegionEnabled) continue;
            region.Enabled = state.RegionEnabled;
            if (region.IsInsideTree() && region.GetWorld3D() is { } world) NavMapState.MarkDoorChanged(world.NavigationMap);
        }
    }

    public static void NotifyStaticScrapped(Node3D context, string token, string cellKey, NavAabb worldBounds)
    {
        if (Navcuts.Remove(token) && GodotObject.IsInstanceValid(context)) NotifyNavMeshTopologyChanged(context, worldBounds);
        if (GodotObject.IsInstanceValid(context) && NavTileBaker.EnsureFor(context) is { } baker)
            RegisterOwningCell(baker, context, cellKey);
        NavEditEvents.Publish(new NavEditEvent(token, cellKey, NavEditKind.StaticScrapped, worldBounds));
    }

    public static NavGlobalMap? FindGlobalMap() =>
        PlayRecordAccess.TryReadActiveRecords(records => RadicleNavGlobalTrips.FindGlobalMapFor(records), out var map,
            ex => GD.PushWarning($"NavService.FindGlobalMap record read failed: {ex.Message}")) ? map : null;

    public static NavGlobalMap? CachedGlobalMap() =>
        PlayRecordAccess.TryReadActiveRecords(records => RadicleNavGlobalTrips.CachedGlobalMapFor(records), out var cached,
            ex => GD.PushWarning($"NavService.CachedGlobalMap record read failed: {ex.Message}")) ? cached : null;

    public static bool SameNavIsland(string fromNavmesh, string toNavmesh) =>
        PlayRecordAccess.TryReadActiveRecords(records => RadicleNavGlobalTrips.SameIslandFor(records, fromNavmesh, toNavmesh), out var same,
            ex => GD.PushWarning($"NavService.SameNavIsland record read failed: {ex.Message}")) && same;

    public static bool IsCrossCellNavmesh(string fromNavmesh, string toNavmesh) =>
        PlayRecordAccess.TryReadActiveRecords(records => RadicleNavGlobalTrips.IsCrossCellFor(records, fromNavmesh, toNavmesh), out var cross,
            ex => GD.PushWarning($"NavService.IsCrossCellNavmesh record read failed: {ex.Message}")) && cross;

    public static IReadOnlyList<NavGlobalConnection> CrossCellNavPortals(string? cell = null) =>
        PlayRecordAccess.TryReadActiveRecords(records => RadicleNavGlobalTrips.CrossCellPortalsFor(records, cell), out var portals,
            ex => GD.PushWarning($"NavService.CrossCellNavPortals record read failed: {ex.Message}")) ? portals : [];

    public static bool CanWalkLeg(Node3D puppet, string? fromNavmesh, string? toNavmesh) =>
        GodotObject.IsInstanceValid(puppet) && NavGlobalMapGate.AllowsCrossCell(fromNavmesh, toNavmesh);

    public static bool AllowsWalkTo(Node3D puppet, Vector3 fromPosition, Vector3 toPosition)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        var cellKey = OwningCellKey(puppet);
        var toCellKey = NavRadicleRuntime.ResolveDestinationCellKey(cellKey, toPosition);
        float[] from = [(float)fromPosition.X, (float)fromPosition.Y, (float)fromPosition.Z];
        float[] to = [(float)toPosition.X, (float)toPosition.Y, (float)toPosition.Z];
        var request = new NavGlobalTripRequest(cellKey, toCellKey, from, to, null);
        if (!PlayRecordAccess.TryReadActiveRecords(records => RadicleNavGlobalTrips.AllowsWalkFor(records, request), out var allowed,
                ex => GD.PushWarning($"NavService.AllowsWalkTo record read failed: {ex.Message}")))
            return true;
        return allowed;
    }

    public static bool TripStaysWithinIsland(NavTrip? trip, string? fromNavmesh, string? toNavmesh)
    {
        var map = CachedGlobalMap();
        return CrossCellExitPolicy.TripStaysWithinIsland(map, trip, fromNavmesh, toNavmesh);
    }

    private static void RegisterOwningCell(NavTileBaker baker, Node3D context, string cellKey)
    {
        Node? cur = context;
        Node3D fallback = context;
        while (cur is not null && GodotObject.IsInstanceValid(cur))
        {
            if (cur is Node3D n3d)
            {
                if (n3d.HasMeta(Services.CellCompiler.CellFormKeyMetadata))
                {
                    baker.RegisterCellIfMissing(n3d, cellKey);
                    return;
                }
                fallback = n3d;
            }
            cur = cur.GetParent();
        }
        if (GodotObject.IsInstanceValid(fallback))
            baker.RegisterCellIfMissing(fallback, cellKey);
    }

    private static void BindDynamicCell(Node3D cellRoot, string cellKey, Node3D nav)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RegisterDoorRegions(nav, keys);
        if (nav.GetNodeOrNull<Node>(NavmeshBuilder.CoverRootName) is { } coverRoot)
            NavmeshBuilder.RegisterCoverRoot(coverRoot);
        var cellDoors = CollectCellDoors(cellRoot);
        ApplyDoorVerdicts(keys, cellRoot, cellDoors);
        NavObstacleBinder.BindExistingBuiltObjects(cellRoot, cellKey);
        if (!nav.HasMeta(NavTileBaker.DynamicFallbackMeta)) NavAuthoredRuntime.Attach(nav, cellKey);
        if (cellDoors != null) NavDoorCarve.RefreshDoorList(cellDoors, null);
        else RefreshDoorCarves(cellRoot, null);
        if (NavTileBaker.EnsureFor(cellRoot) is { } baker)
        {
            if (!nav.HasMeta(NavTileBaker.DynamicFallbackMeta)) baker.RegisterCell(cellRoot, cellKey);
            cellRoot.TreeExiting += () =>
            {
                if (GodotObject.IsInstanceValid(baker)) baker.EvictCell(cellKey);
            };
        }
    }

    private static string CellKeyOf(Node3D cellRoot, string cellScenePath)
    {
        if (!cellRoot.HasMeta(Services.CellCompiler.CellFormKeyMetadata)) return cellScenePath;
        using var meta = cellRoot.GetMeta(Services.CellCompiler.CellFormKeyMetadata);
        return meta.AsString();
    }

    public static Vector3[] FindPath(World3D world, Vector3 from, Vector3 to, NavProfile? profile = null) =>
        NavMapState.FindPath(world, from, to, profile);

    public static bool TryFindPath(World3D world, Vector3 from, Vector3 to, out Vector3[] path, float tolerance = ReachTolerance, NavProfile? profile = null) =>
        NavMapState.TryFindPath(world, from, to, out path, tolerance, profile);

    public static NavTrip? PlanTrip(Node3D puppet, string targetRefKey, Vector3 target)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return null;
        var cellKey = OwningCellKey(puppet);
        if (cellKey is null || !RadicleNavGlobalTrips.IsValidKey(cellKey) || !RadicleNavGlobalTrips.IsValidKey(targetRefKey)) return null;
        var here = puppet.GlobalPosition;
        float[] fromPos = [(float)here.X, (float)here.Y, (float)here.Z];
        float[] toPos = [(float)target.X, (float)target.Y, (float)target.Z];
        return PlayRecordAccess.TryReadActiveRecords<NavTrip?>(records =>
        {
            var toCell = RadicleNavGlobalTrips.CellKeyOfReferenceFor(records, targetRefKey);
            return toCell is null ? null : RadicleNavGlobalTrips.PlanTripFor(records, new NavGlobalTripRequest(cellKey, toCell, fromPos, toPos, ActorKeyOf(puppet)));
        }, out var trip, ex => GD.PushWarning($"NavService.PlanTrip record read failed: {ex.Message}")) ? trip : null;
    }

    public static NavTrip? PlanTripToCell(Node3D puppet, string targetCellKey, Vector3 target)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return null;
        var cellKey = OwningCellKey(puppet);
        if (cellKey is null || !RadicleNavGlobalTrips.IsValidKey(cellKey) || !RadicleNavGlobalTrips.IsValidKey(targetCellKey)) return null;
        var here = puppet.GlobalPosition;
        float[] fromPos = [(float)here.X, (float)here.Y, (float)here.Z];
        float[] toPos = [(float)target.X, (float)target.Y, (float)target.Z];
        return PlayRecordAccess.TryReadActiveRecords<NavTrip?>(records => RadicleNavGlobalTrips.PlanTripFor(records, new NavGlobalTripRequest(cellKey, targetCellKey, fromPos, toPos, ActorKeyOf(puppet))),
            out var trip, ex => GD.PushWarning($"NavService.PlanTripToCell record read failed: {ex.Message}")) ? trip : null;
    }

    internal static string? CellKeyOfNode(Node? node)
    {
        if (node is null || !GodotObject.IsInstanceValid(node)) return null;
        return OwningCellKey(node);
    }

    public static Vector3? DoorCentroid(NavTripLeg? leg)
    {
        if (leg is null || !RadicleNavGlobalTrips.IsValidKey(leg.To.Navmesh)) return null;
        var read = PlayRecordAccess.TryReadActiveRecords<float[]?>(records => RadicleNavGlobalTrips.DoorCentroidFor(records, leg.To.Navmesh, leg.To.Triangle),
            out var point, ex => GD.PushWarning($"NavService.DoorCentroid record read failed: {ex.Message}"));
        if (!read || point is null) return null;
        return new Vector3(point[0], point[1], point[2]);
    }

    public static Transform3D? TeleportLanding(string destinationDoorKey)
    {
        if (string.IsNullOrWhiteSpace(destinationDoorKey) || !RadicleNavGlobalTrips.IsValidKey(destinationDoorKey)) return null;
        return PlayRecordAccess.TryReadActiveRecords<Transform3D?>(records =>
        {
            var placement = RadicleNavGlobalTrips.TeleportPlacementFor(records, destinationDoorKey);
            if (placement is null) return null;
            var basis = Services.PlacedRefBasis.EulerBasis(placement.Rotation[0], placement.Rotation[1], placement.Rotation[2], 1f);
            var origin = new Vector3(placement.Position[0], placement.Position[2], -placement.Position[1]) * Services.WorldScale.Fo4ToGodot;
            return new Transform3D(basis, origin);
        }, out var landing, ex => GD.PushWarning($"NavService.TeleportLanding record read failed: {ex.Message}")) ? landing : null;
    }

    private static string? ActorKeyOf(Node3D puppet)
    {
        if (TryMetaKey(puppet, "fo4_form_key") is { } refKey) return refKey;
        return TryMetaKey(puppet, "fo4_base_form_key");
    }

    private static string? TryMetaKey(Node3D puppet, string metaName)
    {
        if (!puppet.HasMeta(metaName)) return null;
        using var meta = puppet.GetMeta(metaName);
        var key = meta.AsString();
        return !string.IsNullOrWhiteSpace(key) && RadicleNavGlobalTrips.IsValidKey(key) ? key : null;
    }

    private static string? OwningCellKey(Node? node)
    {
        for (var cur = node; cur is not null && GodotObject.IsInstanceValid(cur); cur = cur.GetParent())
        {
            if (!cur.HasMeta(Services.CellCompiler.CellFormKeyMetadata)) continue;
            using var meta = cur.GetMeta(Services.CellCompiler.CellFormKeyMetadata);
            return meta.AsString();
        }
        return null;
    }

    public static NavWalker? WalkTo(Node3D puppet, Vector3 target, float speed = NavWalker.DefaultSpeed, NavProfile? profile = null, OpenCommonwealth.Services.Interaction.PathOwner owner = OpenCommonwealth.Services.Interaction.PathOwner.None)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        var walker = puppet.GetNodeOrNull<NavWalker>(WalkerName);
        if (walker == null)
        {
            walker = new NavWalker { Name = WalkerName };
            puppet.AddChild(walker);
        }
        return walker.GoTo(target, speed, profile, owner) ? walker : null;
    }

    public static int SetDoorOpen(Node root, string doorFormKey, bool open) => NavDoorCarve.ApplyDoorCarve(root, doorFormKey, open, out _);

    internal static bool CarveDoor(Node3D door, bool shouldCarve) => NavDoorCarve.CarveDoor(door, shouldCarve);

    internal static void RefreshDoorCarves(Node root, string? doorFormKey) => NavDoorCarve.RefreshDoorCarves(root, doorFormKey);

    private static readonly StringName NavDoorMetaName = new(NavmeshBuilder.DoorMeta);
    private static StringName? _doorsGroupName;

    private static void RegisterDoorRegions(Node3D nav, HashSet<string>? keys = null)
    {
        RegisterDoorRegionsInSubtree(nav, keys);
    }

    private static void RegisterDoorRegionsInSubtree(Node node, HashSet<string>? keys)
    {
        if (!GodotObject.IsInstanceValid(node) || node is MeshInstance3D or MultiMeshInstance3D or CollisionShape3D
            or StaticBody3D or OccluderInstance3D or Light3D or Marker3D or AudioStreamPlayer3D or GpuParticles3D) return;
        if (node is NavigationRegion3D region && region.HasMeta(NavDoorMetaName))
        {
            using var meta = region.GetMeta(NavDoorMetaName);
            var key = meta.AsString();
            if (!string.IsNullOrWhiteSpace(key))
            {
                keys?.Add(key);
                if (!DoorRegions.TryGetValue(key, out var regions)) DoorRegions[key] = regions = [];
                if (regions.Add(region))
                {
                    region.TreeExiting += Unregister;
                    void Unregister()
                    {
                        region.TreeExiting -= Unregister;
                        regions.Remove(region);
                        if (regions.Count == 0) DoorRegions.Remove(key);
                    }
                }
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            RegisterDoorRegionsInSubtree(node.GetChild(i), keys);
    }

    private static void RefreshDoors(string? key)
    {
        if (key is null) ApplyDoorVerdicts(new HashSet<string>(DoorRegions.Keys, StringComparer.OrdinalIgnoreCase), null);
        else RefreshDoor(key);
    }

    private static void RefreshDoor(string key)
    {
        var door = ReferenceEnable.Find(key) ?? DoorOpenAccess.Find(key);
        if (door is not null && !door.IsQueuedForDeletion() && DoorInteraction.IsDoor(door))
            ApplyDoorState(DoorOpenAccess.KeyOf(door) ?? key, door);
        else if (DoorRegions.ContainsKey(key))
            ApplyDoorState(key, null);
    }

    private static void WarnPluginsChanged(string path, Node nav, string cellKey)
    {
        if (_pluginsWarned) return;
        var recorded = NavmeshBuilder.PluginsOf(nav);
        var current = Services.GameLoader.ActivePluginsFor(recorded, [cellKey], null, []);
        if (!Services.PluginStamp.Mismatch(recorded, current)) return;
        _pluginsWarned = true;
        GD.PushWarning(string.IsNullOrEmpty(current)
            ? $"[Nav] {path}: {Services.CellCompileStamp.UncomputableReason}, so its navmesh cannot be checked for staleness. Recompile the cells with --force once the load order reads cleanly."
            : $"[Nav] {path} was baked against another plugin set than the loaded one; navmesh sidecars may be stale. Recompile the cells with --force.");
    }

    private static List<Node3D>? CollectCellDoors(Node3D cellRoot)
    {
        if (!cellRoot.IsInsideTree() || Engine.GetMainLoop() is not SceneTree tree) return null;
        var doors = tree.GetNodesInGroup(_doorsGroupName ??= new("doors"));
        using var untyped = (Godot.Collections.Array)doors;
        var matched = new List<Node3D>();
        for (int i = 0; i < doors.Count; i++)
        {
            if (doors[i] is not Node3D door || door.IsQueuedForDeletion()) continue;
            if (ReferenceEquals(door, cellRoot) || cellRoot.IsAncestorOf(door))
                matched.Add(door);
        }
        return matched;
    }

    private static void ApplyDoorVerdicts(HashSet<string> keys, Node3D? cellRoot, List<Node3D>? precollected = null)
    {
        if (precollected != null)
        {
            for (int i = 0; i < precollected.Count; i++)
            {
                var door = precollected[i];
                var key = DoorOpenAccess.KeyOf(door);
                if (string.IsNullOrWhiteSpace(key)) continue;
                keys.Remove(key);
                ApplyDoorState(key, door);
            }
        }
        else if (Engine.GetMainLoop() is SceneTree tree)
        {
            var doors = tree.GetNodesInGroup(_doorsGroupName ??= new("doors"));
            using var untyped = (Godot.Collections.Array)doors;
            for (int i = 0; i < doors.Count; i++)
            {
                if (doors[i] is not Node3D door || door.IsQueuedForDeletion()) continue;
                if (cellRoot is not null && !cellRoot.IsAncestorOf(door)) continue;
                var key = DoorOpenAccess.KeyOf(door);
                if (string.IsNullOrWhiteSpace(key)) continue;
                keys.Remove(key);
                ApplyDoorState(key, door);
            }
        }
        foreach (var key in keys) RefreshDoor(key);
    }
}

internal sealed partial class NavSidecarLoader : Node
{
    private const string LoaderNodeName = "NavSidecarLoader";
    private const double PollIntervalSeconds = 1.0 / 30.0;

    private readonly record struct PendingSidecar(WeakReference<Node3D> CellRoot, string CellKey, string SidecarPath);

    private readonly List<PendingSidecar> _pending = [];
    private readonly HashSet<string> _requestedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Core.ThreadedPreloadDrainQueue _abandonedSidecars = new();
    private double _pollAccum = PollIntervalSeconds;

    internal static NavSidecarLoader? EnsureFor(Node host)
    {
        if (!GodotObject.IsInstanceValid(host) || !host.IsInsideTree() || host.GetTree()?.Root is not { } root) return null;
        if (root.GetNodeOrNull<NavSidecarLoader>(LoaderNodeName) is { } existing) return existing;
        var loader = new NavSidecarLoader { Name = LoaderNodeName };
        root.AddChild(loader);
        return loader;
    }

    public override void _EnterTree() => UpdateProcessingState();
    public override void _Ready() => UpdateProcessingState();

    internal void Enqueue(Node3D cellRoot, string cellKey, string sidecarPath)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return;
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].CellRoot.TryGetTarget(out var existingRoot) && ReferenceEquals(existingRoot, cellRoot))
                return;
        }
        bool reclaimed = _abandonedSidecars.Reclaim(sidecarPath);
        if (_requestedPaths.Add(sidecarPath) && !reclaimed)
        {
            var err = ResourceLoader.LoadThreadedRequest(sidecarPath, nameof(PackedScene));
            if (err != Error.Ok)
            {
                _requestedPaths.Remove(sidecarPath);
                GD.PrintErr($"[Nav] {sidecarPath}: threaded load request failed ({err})");
                EngineLiveState.Readiness.Fail(Services.Papyrus.LiveState.Subsystem.Nav, new IOException($"{sidecarPath}: threaded load request failed ({err})"));
                UpdateProcessingState();
                return;
            }
        }
        _pending.Add(new PendingSidecar(new WeakReference<Node3D>(cellRoot), cellKey, sidecarPath));
        _pollAccum = PollIntervalSeconds;
        UpdateProcessingState();
    }

    public override void _Process(double delta)
    {
        _pollAccum += delta;
        if (_pollAccum < PollIntervalSeconds) return;
        _pollAccum = 0.0;
        DrainAbandonedSidecars();
        if (_pending.Count == 0)
        {
            UpdateProcessingState();
            return;
        }
        for (int i = 0; i < _pending.Count; i++)
        {
            var item = _pending[i];
            if (!item.CellRoot.TryGetTarget(out var cellRoot) || !GodotObject.IsInstanceValid(cellRoot) || !cellRoot.IsInsideTree())
            {
                _pending.RemoveAt(i);
                i--;
                if (ReleasePathIfUnused(item.SidecarPath))
                    _abandonedSidecars.Abandon(item.SidecarPath);
                continue;
            }
            var status = ResourceLoader.LoadThreadedGetStatus(item.SidecarPath);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;

            _pending.RemoveAt(i);
            ReleasePathIfUnused(item.SidecarPath);

            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                using var packed = ResourceLoader.LoadThreadedGet(item.SidecarPath) as PackedScene;
                NavService.AttachLoadedSidecar(cellRoot, item.CellKey, item.SidecarPath, packed);
                if (_pending.Count > 0) _pollAccum = PollIntervalSeconds;
                UpdateProcessingState();
                return;
            }
            GD.PrintErr($"[Nav] {item.SidecarPath}: threaded load failed ({status})");
            EngineLiveState.Readiness.Fail(Services.Papyrus.LiveState.Subsystem.Nav, new InvalidDataException($"{item.SidecarPath}: threaded load failed ({status})"));
            if (_pending.Count > 0) _pollAccum = PollIntervalSeconds;
            UpdateProcessingState();
            return;
        }
        UpdateProcessingState();
    }

    public override void _ExitTree() => SetProcess(false);

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        for (int i = 0; i < _pending.Count; i++)
            _abandonedSidecars.Abandon(_pending[i].SidecarPath);
        _pending.Clear();
        _requestedPaths.Clear();
        DrainAbandonedSidecars();
    }

    private void UpdateProcessingState() => SetProcess(_pending.Count > 0 || _abandonedSidecars.Count > 0);

    private void DrainAbandonedSidecars()
    {
        if (_abandonedSidecars.Count == 0) return;
        _abandonedSidecars.Drain(PollSidecarStatus, DisposeCompletedSidecar);
    }

    private static Core.ThreadedLoadPollStatus PollSidecarStatus(string path)
    {
        var status = ResourceLoader.LoadThreadedGetStatus(path);
        if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            return Core.ThreadedLoadPollStatus.InProgress;
        return status == ResourceLoader.ThreadLoadStatus.Loaded
            ? Core.ThreadedLoadPollStatus.Loaded
            : Core.ThreadedLoadPollStatus.FailedOrInvalid;
    }

    private static void DisposeCompletedSidecar(string path)
    {
        using var resource = ResourceLoader.LoadThreadedGet(path);
    }

    private bool ReleasePathIfUnused(string sidecarPath)
    {
        for (int i = 0; i < _pending.Count; i++)
            if (string.Equals(_pending[i].SidecarPath, sidecarPath, StringComparison.OrdinalIgnoreCase))
                return false;
        return _requestedPaths.Remove(sidecarPath);
    }
}
