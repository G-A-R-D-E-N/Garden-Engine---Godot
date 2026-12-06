using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public static class NavService
{
    public const string WalkerName = "NavWalker";
    public const float ReachTolerance = NavMapState.ReachTolerance;

    public static IDoorVerdictSource DoorVerdicts { get; set; } = RadicleDoorVerdictSource.Instance;

    private static readonly List<WeakReference<Node>> DoorRoots = [];
    private static bool _pluginsWarned;

    internal static int DoorRevision(Rid map) => NavMapState.DoorRevision(map);

    internal static bool DoorUpdatePending(Rid map) => NavMapState.DoorUpdatePending(map);

    static NavService()
    {
        ContainerLedger.Current.LockChanged += RefreshDoors;
        NavigationServer3D.MapChanged += NavMapState.PublishDoorMap;
    }

    public static Node3D? AttachCell(Node3D cellRoot, string cellScenePath)
    {
        if (cellRoot.GetNodeOrNull<Node3D>(NavmeshBuilder.RootName) is { } existing) return existing;
        var cellKey = CellKeyOf(cellRoot, cellScenePath);
        var path = NavmeshCache.SidecarPath(cellScenePath);
        if (!ResourceLoader.Exists(path))
            return AttachFallbackNav(cellRoot, cellKey);
        try
        {
            if (GD.Load<PackedScene>(path)?.Instantiate<Node3D>() is not { } nav)
            {
                EngineLiveState.Readiness.Fail(Subsystem.Nav, new InvalidDataException($"{path}: the sidecar did not load as a scene"));
                return null;
            }
            if (NavmeshBuilder.VersionOf(nav) != NavmeshBuilder.Version)
            {
                GD.PrintErr($"[Nav] {path}: sidecar version {NavmeshBuilder.VersionOf(nav)}, expected {NavmeshBuilder.Version}");
                EngineLiveState.Readiness.Fail(Subsystem.Nav, new InvalidDataException($"{path}: sidecar version {NavmeshBuilder.VersionOf(nav)}, expected {NavmeshBuilder.Version}"));
                nav.Free();
                return null;
            }
            WarnPluginsChanged(path, nav);
            cellRoot.AddChild(nav);
            if (ApplyDoorVerdicts(nav) && nav.IsInsideTree()) NavMapState.MarkDoorChanged(nav.GetWorld3D().NavigationMap);
            DoorRoots.Add(new WeakReference<Node>(nav));
            BindDynamicCell(cellRoot, cellKey);
            return nav;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Nav] {path}: {ex.Message}");
            EngineLiveState.Readiness.Fail(Subsystem.Nav, ex);
            return null;
        }
    }

    public static Node3D? AttachFallbackNav(Node3D cellRoot, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(cellRoot) || !cellRoot.IsInsideTree()) return null;
        var baker = NavTileBaker.EnsureFor(cellRoot);
        if (baker is null) return null;
        var fallback = baker.EnqueueCellFallback(cellRoot, cellKey);
        if (fallback is not null)
        {
            NavObstacleBinder.BindExistingBuiltObjects(cellRoot, cellKey);
            cellRoot.TreeExiting += () => baker.EvictCell(cellKey);
        }
        return fallback;
    }

    public static void NotifyObjectPlaced(Node3D node, string token, string cellKey, bool isStructural = false)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        var worldBounds = NavObstacleBinder.MeasureWorldBounds(node);
        if (worldBounds is not { } bounds) return;
        var kind = isStructural ? NavEditKind.StructureAdded : NavEditKind.ObstacleAdded;
        if (NavEditClassifier.Classify(kind, bounds) == NavUpdateMode.ObstacleCut)
        {
            NavObstacleBinder.Attach(node, token, cellKey);
            return;
        }
        NavTileBaker.EnsureFor(node);
        NavEditEvents.Publish(new NavEditEvent(token, cellKey, kind, bounds, (float)node.GlobalRotation.Y));
    }

    public static void NotifyObjectRemoved(Node3D? node, string token, string cellKey, NavAabb worldBounds, bool isStructural = false)
    {
        NavObstacleBinder.Detach(node, token);
        var kind = isStructural ? NavEditKind.StructureRemoved : NavEditKind.ObstacleRemoved;
        if (NavEditClassifier.Classify(kind, worldBounds) == NavUpdateMode.TileRebake)
        {
            if (node is not null && GodotObject.IsInstanceValid(node)) NavTileBaker.EnsureFor(node);
            NavEditEvents.Publish(new NavEditEvent(token, cellKey, kind, worldBounds));
        }
    }

    public static void NotifyStaticScrapped(Node3D context, string token, string cellKey, NavAabb worldBounds)
    {
        if (GodotObject.IsInstanceValid(context)) NavTileBaker.EnsureFor(context);
        NavEditEvents.Publish(new NavEditEvent(token, cellKey, NavEditKind.StaticScrapped, worldBounds));
    }

    private static void BindDynamicCell(Node3D cellRoot, string cellKey)
    {
        NavObstacleBinder.BindExistingBuiltObjects(cellRoot, cellKey);
        if (NavTileBaker.EnsureFor(cellRoot) is { } baker)
        {
            baker.RegisterCell(cellRoot, cellKey);
            cellRoot.TreeExiting += () => baker.EvictCell(cellKey);
        }
    }

    private static string CellKeyOf(Node3D cellRoot, string cellScenePath) =>
        cellRoot.HasMeta(Services.CellCompiler.CellFormKeyMetadata)
            ? cellRoot.GetMeta(Services.CellCompiler.CellFormKeyMetadata).AsString()
            : cellScenePath;

    public static Vector3[] FindPath(World3D world, Vector3 from, Vector3 to, NavProfile? profile = null) =>
        NavMapState.FindPath(world, from, to, profile);

    public static bool TryFindPath(World3D world, Vector3 from, Vector3 to, out Vector3[] path, float tolerance = ReachTolerance, NavProfile? profile = null) =>
        NavMapState.TryFindPath(world, from, to, out path, tolerance, profile);

    public static NavWalker? WalkTo(Node3D puppet, Vector3 target, float speed = NavWalker.DefaultSpeed, NavProfile? profile = null, PathOwner owner = PathOwner.None)
    {
        var walker = puppet.GetNodeOrNull<NavWalker>(WalkerName);
        if (walker == null)
        {
            walker = new NavWalker { Name = WalkerName };
            puppet.AddChild(walker);
        }
        return walker.GoTo(target, speed, profile, owner) ? walker : null;
    }

    public static int SetDoorOpen(Node root, string doorFormKey, bool open) => UpdateDoorOpen(root, doorFormKey, open).Count;

    private static void RefreshDoors(string? key)
    {
        for (var i = DoorRoots.Count - 1; i >= 0; i--)
        {
            if (!DoorRoots[i].TryGetTarget(out var root) || !GodotObject.IsInstanceValid(root)) { DoorRoots.RemoveAt(i); continue; }
            var changed = key is null ? ApplyDoorVerdicts(root) : UpdateDoorOpen(root, key, DoorVerdicts.Verdict(key, null) != DoorVerdict.Blocked).Changed;
            if (changed && root is Node3D node && node.IsInsideTree()) NavMapState.MarkDoorChanged(node.GetWorld3D().NavigationMap);
        }
    }

    private static void WarnPluginsChanged(string path, Node nav)
    {
        if (_pluginsWarned) return;
        var current = Services.GameLoader.ActivePluginsHash();
        if (!Services.PluginStamp.Mismatch(NavmeshBuilder.PluginsOf(nav), current)) return;
        _pluginsWarned = true;
        GD.PushWarning(string.IsNullOrEmpty(current)
            ? $"[Nav] {path}: {Services.CellCompileStamp.UncomputableReason}, so its navmesh cannot be checked for staleness. Recompile the cells with --force once the load order reads cleanly."
            : $"[Nav] {path} was baked against another plugin set than the loaded one; navmesh sidecars may be stale. Recompile the cells with --force.");
    }

    private static bool ApplyDoorVerdicts(Node nav)
    {
        var doors = nav.FindChildren("*", "NavigationRegion3D", true, false).OfType<NavigationRegion3D>()
            .Where(r => r.HasMeta(NavmeshBuilder.DoorMeta)).Select(r => r.GetMeta(NavmeshBuilder.DoorMeta).AsString()).Distinct().ToList();
        var changed = false;
        foreach (var key in doors) changed |= UpdateDoorOpen(nav, key, DoorVerdicts.Verdict(key, null) != DoorVerdict.Blocked).Changed;
        return changed;
    }

    private static (int Count, bool Changed) UpdateDoorOpen(Node root, string doorFormKey, bool open)
    {
        var count = 0;
        var changed = false;
        foreach (var region in root.FindChildren("*", "NavigationRegion3D", true, false).OfType<NavigationRegion3D>())
        {
            if (!region.HasMeta(NavmeshBuilder.DoorMeta) || !string.Equals(region.GetMeta(NavmeshBuilder.DoorMeta).AsString(), doorFormKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (region.Enabled != open) { region.Enabled = open; changed = true; }
            count++;
        }
        return (count, changed);
    }
}
