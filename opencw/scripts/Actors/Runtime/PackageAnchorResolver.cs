using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Lists;
using ConditionFunctions = Radicle.Interop.ConditionFunctions;
using ConditionRunOn = Radicle.Interop.ConditionRunOn;
using PackageLocation = Radicle.Interop.PackageLocation;
using PackageProcedureTree = Radicle.Interop.PackageProcedureTree;
using RadicleCondition = Radicle.Interop.RadicleCondition;
using RadicleTypedCondition = Radicle.Interop.RadicleTypedCondition;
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
    string? Note = null,
    string? AnchorKey = null);

public static class PackageAnchorResolver
{
    public const float DefaultMaxSnapVerticalGapMeters = 2.5f;
    internal const float DefaultMaxSnapMeters = PackageSnapDefaults.MaxMeters;
    public const float DefaultMaxIndoorSnapMeters = PackageSnapDefaults.MaxIndoorMeters;
    internal const float DefaultNearbyAnchorMeters = PackageSnapDefaults.NearbyAnchorMeters;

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
                Position: placed,
                Reason: "the anchor is outside the loaded cells",
                Note: $"stub, anchor {key} of {packageId} is outside the loaded cells; waiting for it.",
                AnchorKey: key);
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
        if (LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(key) ?? key))
            return ActorRegistry.Player?.Node is { } player && GodotObject.IsInstanceValid(player) ? player.GlobalPosition : null;
        if (ActorRegistry.Find(key)?.Node is { } actor && GodotObject.IsInstanceValid(actor)) return actor.GlobalPosition;
        return PackageRefIndex.Find(treeRoot, key) is { } found && GodotObject.IsInstanceValid(found) ? found.GlobalPosition : null;
    }

    internal static (float Flat, float Height)? OffsetUnits(string actorRefKey, PackageProcedureTree tree, RadicleCondition row,
        RadicleTypedCondition typed, PackageLocation location, string? ownerQuest)
    {
        if (ActorRegistry.Find(actorRefKey)?.Node is not { } actor || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree()) return null;
        var subject = (ConditionRunOn)row.RunOn switch
        {
            ConditionRunOn.Subject => actorRefKey,
            ConditionRunOn.Reference when ConditionFunctions.FormOf(typed.Reference) is { } form => $"{form.LocalId:X8}:{form.Plugin}",
            ConditionRunOn.QuestAlias => ownerQuest is { } quest ? ScriptRuntimeAccess.Of(actor)?.QuestAliases?.Inspect(quest, row.Unknown3) : null,
            ConditionRunOn.PackageData when PackageLocationConditions.DataSubject(tree, row) is { } data
                && PackageRecordMap.TargetAnchorOf(data) is { } who => AnchorRefKey(actorRefKey, who, actor),
            _ => null,
        };
        if (subject is null) return null;
        var home = actor.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.EditorLocation;
        Vector3? At(PackageAnchor at) => ResolvePosition(actor.GetTree().Root, home, actorRefKey, at, actor)
            ?? (AnchorRefKey(actorRefKey, at, actor) is { } key ? PackageRefIndex.PlacedPositions(key) : null);
        if (CentreOf(actor, actorRefKey, location) is not { } centre || At(new PackageAnchor(RefKey: subject)) is not { } s) return null;
        return UnitsBetween(centre, s);
    }

    internal static (bool Inside, Vector3 Centre)? Place(Node3D actor, string actorRefKey, PackageLocation location, Vector3 point) =>
        GodotObject.IsInstanceValid(actor) && actor.IsInsideTree() && location.Radius is { } radius && CentreOf(actor, actorRefKey, location) is { } centre
            ? (PackageLocationConditions.Within((float)radius, UnitsBetween(centre, point)), centre)
            : null;

    private static Vector3? CentreOf(Node3D actor, string actorRefKey, PackageLocation location)
    {
        if (PackageRecordMap.LocationOf(location).Anchor is not { } anchor)
            return PackageRecordMap.IsOwnPosition(location) ? actor.GlobalPosition : null;
        var home = actor.GetNodeOrNull<PackageRunner>(PackageRunner.NodeName)?.EditorLocation;
        return ResolvePosition(actor.GetTree().Root, home, actorRefKey, anchor, actor)
            ?? (AnchorRefKey(actorRefKey, anchor, actor) is { } key ? PackageRefIndex.PlacedPositions(key) : null);
    }

    private static (float Flat, float Height) UnitsBetween(Vector3 centre, Vector3 point)
    {
        var offset = (point - centre) * WorldScale.Fo4UnitsPerMeter;
        return ((float)new Vector2(offset.X, offset.Z).Length(), (float)Mathf.Abs(offset.Y));
    }

    internal static string? AnchorRefKey(string actorRefKey, PackageAnchor anchor, Node runtimeScope)
    {
        if (anchor.RefKey is { } key) return key;
        if (anchor.LinkedRef) return ResolveLinkedRef(actorRefKey, anchor.LinkedKeyword);
        if (anchor.AliasId is { } aliasId) return ResolveAliasRef(actorRefKey, aliasId, runtimeScope);
        return null;
    }

    internal static string? ResolveLinkedRef(string actorRefKey, string? keywordKey)
    {
        if (!PlayRecordAccess.TryParseFormKey(actorRefKey, out var actorForm)) return null;
        RadicleKey? wantedKeyword = keywordKey is not null && PlayRecordAccess.TryParseFormKey(keywordKey, out var kw) ? kw : null;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var env = records.Environment;
                if (env.Winner(actorForm) is not { } record) return null;
                var links = env.PlacedReference(record).LinkedReferences;
                if (links.Count == 0) return null;
                foreach (var link in links)
                {
                    if (link.Reference is not { } target) continue;
                    if (wantedKeyword is null ? link.Keyword is null : link.Keyword == wantedKeyword)
                        return $"{target.LocalId:X8}:{target.Plugin}";
                }
                return wantedKeyword is null && links[0].Reference is { } fallback ? $"{fallback.LocalId:X8}:{fallback.Plugin}" : null;
            }, out var resolved)) return null;
        return resolved;
    }

    internal static bool? HasLinkedRef(string? refKey)
    {
        if (refKey is null || !PlayRecordAccess.TryParseFormKey(refKey, out var form)) return null;
        return PlayRecordAccess.TryReadActiveRecords(records =>
            {
                var env = records.Environment;
                return env.Winner(form) is { } record ? env.PlacedReference(record).LinkedReferences.Any(link => link.Reference is not null) : (bool?)null;
            }, out var linked) ? linked : null;
    }

    private static string? ResolveAliasRef(string actorRefKey, int aliasId, Node runtimeScope)
    {
        if (ScriptRuntimeAccess.Of(runtimeScope)?.QuestAliases is not { } aliases) return null;
        foreach (var (quest, _) in aliases.ActiveSlotsFor(actorRefKey))
        {
            if (aliases.Resolve(quest, aliasId) is { } resolved) return resolved;
        }
        return null;
    }

    public static bool IsSnapWithinFloor(Vector3 point, Vector3 snapped, float maxDistance) =>
        snapped.DistanceTo(point) <= maxDistance && Math.Abs(snapped.Y - point.Y) <= DefaultMaxSnapVerticalGapMeters;

    private static Vector3? Snap(World3D world3d, Vector3 point, float maxDistance)
    {
        if (!NavMapState.TryGetClosestPoint(world3d.NavigationMap, point, out var snapped)) return null;
        return IsSnapWithinFloor(point, snapped, maxDistance) ? snapped : null;
    }
}
