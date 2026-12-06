using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

internal enum AnchorTargetStatus
{
    Resolved,
    Waiting,
    Blocked,
}

internal readonly record struct AnchorTargetResult(
    AnchorTargetStatus Status,
    Vector3? Position = null,
    string Reason = "",
    string? Note = null);

internal static class PackageAnchorResolver
{
    internal const float DefaultMaxSnapMeters = 3f;
    internal const float DefaultMaxIndoorSnapMeters = 6f;
    internal const float DefaultNearbyAnchorMeters = 40f;

    /* Requires: the anchor belongs to the package being begun; a placed reference outside the loaded cells waits for its cell instead of spending the unreachable retries. */
    internal static AnchorTargetResult ResolveTarget(
        Node treeRoot,
        Vector3 puppetPosition,
        World3D world3d,
        Vector3? editorLocation,
        string actorRefKey,
        string packageId,
        PackageAnchor anchor,
        Node runtimeScope)
    {
        if (ResolvePosition(treeRoot, editorLocation, actorRefKey, anchor, runtimeScope) is { } resolved)
        {
            if (Snap(world3d, resolved, DefaultMaxSnapMeters) is { } snapped)
                return new AnchorTargetResult(AnchorTargetStatus.Resolved, Position: snapped);
            if (puppetPosition.DistanceTo(resolved) <= DefaultNearbyAnchorMeters && Snap(world3d, resolved, DefaultMaxIndoorSnapMeters) is { } indoor)
                return new AnchorTargetResult(AnchorTargetStatus.Resolved, Position: indoor);
            if (anchor.EditorLocation)
                return new AnchorTargetResult(AnchorTargetStatus.Resolved, Position: resolved);
            return new AnchorTargetResult(
                AnchorTargetStatus.Blocked,
                Reason: "the anchor did not resolve to a position on the navmesh",
                Note: $"stub, anchor of {packageId} did not resolve to a reachable navmesh position; retrying.");
        }
        if (AnchorRefKey(actorRefKey, anchor, runtimeScope) is { } key && PackageRefIndex.PlacedPositions(key) is { } placed)
        {
            if (Snap(world3d, placed, DefaultMaxSnapMeters) is { } snapped)
                return new AnchorTargetResult(AnchorTargetStatus.Resolved, Position: snapped);
            if (puppetPosition.DistanceTo(placed) <= DefaultNearbyAnchorMeters && Snap(world3d, placed, DefaultMaxIndoorSnapMeters) is { } indoor)
                return new AnchorTargetResult(AnchorTargetStatus.Resolved, Position: indoor);
            return new AnchorTargetResult(
                AnchorTargetStatus.Waiting,
                Reason: "the anchor is outside the loaded cells",
                Note: $"stub, anchor {key} of {packageId} is outside the loaded cells; waiting for it.");
        }
        return new AnchorTargetResult(
            AnchorTargetStatus.Blocked,
            Reason: "the anchor did not resolve to a position on the navmesh",
            Note: $"stub, anchor of {packageId} did not resolve to a reachable navmesh position; retrying.");
    }

    internal static Vector3? ResolvePosition(
        Node treeRoot,
        Vector3? editorLocation,
        string actorRefKey,
        PackageAnchor anchor,
        Node runtimeScope)
    {
        if (anchor.Position is { } position) return position;
        if (anchor.EditorLocation) return editorLocation;
        if (AnchorRefKey(actorRefKey, anchor, runtimeScope) is not { } key) return null;
        if (ActorRegistry.Find(key)?.Node is { } actor) return actor.GlobalPosition;
        return PackageRefIndex.Find(treeRoot, key)?.GlobalPosition;
    }

    private static string? AnchorRefKey(string actorRefKey, PackageAnchor anchor, Node runtimeScope)
    {
        if (anchor.RefKey is { } key) return key;
        if (anchor.LinkedRef) return ResolveLinkedRef(actorRefKey, anchor.LinkedKeyword);
        if (anchor.AliasId is { } aliasId) return ResolveAliasRef(actorRefKey, aliasId, runtimeScope);
        return null;
    }

    private static string? ResolveLinkedRef(string actorRefKey, string? keywordKey)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(actorRefKey, out var actorForm)) return null;
        try
        {
            var env = GameLoader.Records.Environment;
            if (env.Winner(actorForm) is not { } record) return null;
            var links = env.PlacedReference(record).LinkedReferences;
            if (links.Count == 0) return null;
            RadicleKey? wantedKeyword = keywordKey is not null && GameLoader.TryParseKey(keywordKey, out var kw) ? kw : null;
            foreach (var link in links)
            {
                if (link.Reference is not { } target) continue;
                if (wantedKeyword is null ? link.Keyword is null : link.Keyword == wantedKeyword)
                    return $"{target.LocalId:X8}:{target.Plugin}";
            }
            if (wantedKeyword is null && links[0].Reference is { } fallback)
                return $"{fallback.LocalId:X8}:{fallback.Plugin}";
            return null;
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    private static string? ResolveAliasRef(string actorRefKey, int aliasId, Node runtimeScope)
    {
        var runtime = PapyrusRuntime.Find(runtimeScope);
        if (runtime?.SceneHost is not { } sceneHost) return null;
        foreach (var (quest, _) in sceneHost.Aliases.ActiveSlotsFor(actorRefKey))
        {
            if (sceneHost.Aliases.Resolve(quest, aliasId) is { } resolved) return resolved;
        }
        return null;
    }

    private static Vector3? Snap(World3D world3d, Vector3 point, float maxDistance)
    {
        var snapped = NavigationServer3D.MapGetClosestPoint(world3d.NavigationMap, point);
        return snapped.DistanceTo(point) <= maxDistance ? snapped : null;
    }
}
