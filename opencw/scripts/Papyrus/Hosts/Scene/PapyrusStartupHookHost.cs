using System;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class PapyrusStartupHookHost
{
    private static readonly StampedResourceCache<InteriorSceneMap> InteriorCache = new();
    private static readonly StampedResourceCache<WorldspaceManifest> ManifestCache = new();

    internal static void ChangeImageSpace(string? key, bool apply, double seconds)
    {
        PlayImageSpaceHost.EnsureResolver();
        StartupImageSpaceDispatch.Change(PlayImageSpaceHost.Modifiers, key, apply, seconds);
    }

    internal static void PopImageSpace(string from, string? to, double strength)
    {
        PlayImageSpaceHost.EnsureResolver();
        StartupImageSpaceDispatch.Pop(PlayImageSpaceHost.Modifiers, from, to, strength);
    }

    internal static void PreloadTargetArea(Node hostNode, Func<string, bool> isPlayerReference, Func<GameSession?> getSession, string reference)
    {
        StartupPreloadPlanner.Execute(
            reference,
            key => getSession()?.Services?.WorldMutation.PreloadTargetArea(key),
            key => ResolvePreloadTarget(hostNode, isPlayerReference, key),
            plan => RequestScenePreload(hostNode, plan));
    }

    internal static bool HasDirectLos(Node hostNode, Func<string, bool> isPlayerReference, string viewer, string target, string sourceNode, string targetNode)
    {
        if (!hostNode.IsInsideTree() || hostNode.GetTree() is not { } tree) return false;
        var viewerNode = PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, viewer);
        var targetNode3D = PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, target);
        var viewerSubject = ToSubject(viewer, viewerNode, isPlayerReference);
        var targetSubject = ToSubject(target, targetNode3D, isPlayerReference);
        return DirectLosEvaluator.Evaluate(
            viewerSubject,
            targetSubject,
            sourceNode,
            targetNode,
            (key, name) => ResolveNodePoint(key == viewer ? viewerNode : targetNode3D, name),
            (from, to) => CastLosRay(viewerNode!, targetNode3D!, from, to));
    }

    private static PreloadTargetPlan? ResolvePreloadTarget(Node hostNode, Func<string, bool> isPlayerReference, string reference)
    {
        if (RadicleFormLookup.PlacementWithCell(reference) is { } placed)
        {
            var godotPos = new Vector3(placed.X, placed.Z, -placed.Y) * WorldScale.Fo4ToGodot;
            return StartupPreloadPlanner.Plan(reference, placed.CellKey, placed.IsInterior == true, (godotPos.X, godotPos.Y, godotPos.Z));
        }
        if (hostNode.IsInsideTree() && hostNode.GetTree() is { } tree
            && PapyrusReferenceLookup.LiveTravelTarget(tree, isPlayerReference, reference) is { } live)
        {
            var pos = live.GlobalPosition;
            return StartupPreloadPlanner.Plan(reference, PlayTravelHost.CurrentInteriorCell, PlayTravelHost.CurrentInteriorCell is not null, (pos.X, pos.Y, pos.Z));
        }
        return null;
    }

    private static void RequestScenePreload(Node hostNode, PreloadTargetPlan plan)
    {
        if (plan.IsInterior)
        {
            if (TryResolveInteriorScene(plan.CellKey, out var scenePath, out var cellsDir) && ResourceLoader.Exists(scenePath))
                ResourceLoader.LoadThreadedRequest(scenePath, "PackedScene");
            else
                GD.PushWarning($"[PapyrusStartupHooks] PreloadTargetArea: interior cell '{plan.CellKey ?? "<null>"}' not found in '{cellsDir}'; skipping preload.");
            return;
        }
        if (!plan.HasCoordinates || !hostNode.IsInsideTree() || hostNode.GetTree() is not { } tree) return;
        if (FindStreamer(tree.Root) is not { } streamer) return;
        var manifest = LoadManifest(streamer.ManifestPath);
        if (manifest is null) return;
        var center = WorldGrid.ToGrid(new Vector3((float)plan.X, (float)plan.Y, (float)plan.Z));
        foreach (var (gx, gy) in StartupPreloadPlanner.ExteriorRing(center.X, center.Y, radius: 1))
        {
            if (streamer.IsCellResident(gx, gy)) continue;
            if (manifest.CellsByGrid.TryGetValue(new Vector2I(gx, gy), out var entry)
                && !string.IsNullOrEmpty(entry.SceneResPath)
                && ResourceLoader.Exists(entry.SceneResPath))
            {
                ResourceLoader.LoadThreadedRequest(entry.SceneResPath, "PackedScene", useSubThreads: false);
            }
        }
    }

    private static bool TryResolveInteriorScene(string? cellKey, out string scenePath, out string cellsDir)
    {
        scenePath = "";
        cellsDir = ProjectSettings.GlobalizePath(AssetCachePaths.Resolve("cells"));
        if (string.IsNullOrWhiteSpace(cellKey)) return false;
        var map = InteriorCache.GetOrLoad(
            cellsDir,
            StampDirectory(cellsDir),
            path => (InteriorSceneMap.Scan(path, AssetCachePaths.Localize), null));
        return map is not null && map.TryGet(cellKey, out scenePath);
    }

    private static WorldspaceManifest? LoadManifest(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)) return null;
        return ManifestCache.GetOrLoad(
            manifestPath,
            StampFile(manifestPath),
            path =>
            {
                var loaded = WorldspaceManifest.Load(path, out var error);
                return (loaded, string.IsNullOrWhiteSpace(error) ? "unknown manifest load failure" : error);
            },
            error => GD.PushWarning($"[PapyrusStartupHooks] PreloadTargetArea: failed to load manifest '{manifestPath}': {error}"));
    }

    private static PathStamp StampDirectory(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return new PathStamp(false, 0, 0);
            long latestTicks = Directory.GetLastWriteTimeUtc(dir).Ticks;
            long count = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*.tscn"))
            {
                count++;
                long fileTicks = File.GetLastWriteTimeUtc(file).Ticks;
                if (fileTicks > latestTicks) latestTicks = fileTicks;
            }
            return new PathStamp(true, latestTicks, count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"[PapyrusStartupHooks] PreloadTargetArea: unable to stat cells directory '{dir}': {ex.Message}");
            return new PathStamp(false, 0, 0);
        }
    }

    private static PathStamp StampFile(string manifestPath)
    {
        try
        {
            var osPath = ProjectSettings.GlobalizePath(manifestPath);
            if (!File.Exists(osPath)) return new PathStamp(false, 0, 0);
            var info = new FileInfo(osPath);
            return new PathStamp(true, info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"[PapyrusStartupHooks] PreloadTargetArea: unable to stat manifest '{manifestPath}': {ex.Message}");
            return new PathStamp(false, 0, 0);
        }
    }

    private static WorldspaceStreamer? FindStreamer(Node root)
    {
        if (root is WorldspaceStreamer streamer) return streamer;
        foreach (var child in root.GetChildren())
            if (FindStreamer(child) is { } found) return found;
        return null;
    }

    private static LosSubject? ToSubject(string key, Node3D? node, Func<string, bool> isPlayerReference)
    {
        if (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return null;
        var pos = node.GlobalPosition;
        bool isActor = node is PlayerController || isPlayerReference(key) || ActorRegistry.Find(key) is not null;
        return new LosSubject(key, new LosPoint(pos.X, pos.Y, pos.Z), isActor, true);
    }

    private static LosPoint? ResolveNodePoint(Node3D? root, string nodeName)
    {
        if (root is null || !GodotObject.IsInstanceValid(root) || string.IsNullOrWhiteSpace(nodeName)) return null;
        if (FindNamedNode3D(root, nodeName) is { } named)
        {
            var p = named.GlobalPosition;
            return new LosPoint(p.X, p.Y, p.Z);
        }
        if (FindBonePoint(root, nodeName) is { } bonePoint)
            return bonePoint;
        return null;
    }

    private static Node3D? FindNamedNode3D(Node node, string name)
    {
        if (node is Node3D n3d && string.Equals(n3d.Name.ToString(), name, StringComparison.OrdinalIgnoreCase))
            return n3d;
        foreach (var child in node.GetChildren())
            if (FindNamedNode3D(child, name) is { } found) return found;
        return null;
    }

    private static LosPoint? FindBonePoint(Node node, string boneName)
    {
        if (node is Skeleton3D skeleton)
        {
            int idx = skeleton.FindBone(boneName);
            if (idx >= 0)
            {
                var p = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(idx).Origin);
                return new LosPoint(p.X, p.Y, p.Z);
            }
        }
        foreach (var child in node.GetChildren())
            if (FindBonePoint(child, boneName) is { } found) return found;
        return null;
    }

    private static LosHitKind CastLosRay(Node3D viewer, Node3D target, LosPoint from, LosPoint to)
    {
        if (viewer.GetWorld3D()?.DirectSpaceState is not { } space) return LosHitKind.Obstruction;
        var query = PhysicsRayQueryParameters3D.Create(
            new Vector3((float)from.X, (float)from.Y, (float)from.Z),
            new Vector3((float)to.X, (float)to.Y, (float)to.Z));
        query.Exclude = ActorDetection.Colliders(viewer);
        var hit = space.IntersectRay(query);
        if (hit.Count == 0) return LosHitKind.Clear;
        return hit["collider"].AsGodotObject() is Node collider && (collider == target || target.IsAncestorOf(collider))
            ? LosHitKind.Target
            : LosHitKind.Obstruction;
    }
}
