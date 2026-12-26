using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class PapyrusReferenceLookup
{
    internal static Node3D? FindPlayer(Node node)
    {
        if (ActorRegistry.Player?.Node is PlayerController registered
            && GodotObject.IsInstanceValid(registered)
            && registered.IsInsideTree()
            && (ReferenceEquals(registered, node) || node.IsAncestorOf(registered)))
            return registered;
        return FindPlayerWalk(node);
    }

    private static Node3D? FindPlayerWalk(Node node)
    {
        if (node is PlayerController player) return player;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            if (FindPlayerWalk(node.GetChild(i)) is { } found) return found;
        return null;
    }

    internal static MapMarkerState? ReadMapMarker(string key) => TryReadMapMarker(key).State;

    internal static (bool Definitive, MapMarkerState? State) TryReadMapMarker(string key)
    {
        bool ok = PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var facts = reader.MapMarker(key);
            if (reader.FailureCount > 0) return (Definitive: false, State: (MapMarkerState?)null);
            return (Definitive: true, State: facts is { } known ? new MapMarkerState(known.Visible, known.CanTravelTo) : (MapMarkerState?)null);
        }, out var result, ex => GD.PushWarning($"PapyrusReferenceLookup.ReadMapMarker record read failed: {ex.Message}"));
        return ok ? result : (false, null);
    }

    internal static FastTravelContext? LiveFastTravelContext(GameSession session, SceneTree tree, Func<string, bool> isPlayerReference, string destination, FastTravelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(settings);
        var state = session.FastTravel;
        if (state is null) return null;
        var marker = state.Marker(destination);
        if (marker is not { } known) return null;
        var player = FindPlayer(tree.Root);
        if (player is null) return null;
        var inCombat = false;
        var actors = session.Services?.ActorState;
        if (actors is not null && actors.TryGetActorInCombat(PlayerIdentity.PlayerRefKey, out var combat)) inCombat = combat;
        var overencumbered = Overencumbered(session);
        var cellForbids = CurrentCellForbidsFastTravel();
        var from = TravelOrigin(tree, session, isPlayerReference);
        double playerX = from?.X ?? double.NaN;
        double playerY = from?.Y ?? double.NaN;
        var placement = RadicleFormLookup.PlacementWithCell(destination);
        double distance = from is { } start && placement is { } placed ? settings.DistanceUnits(start.X, start.Y, placed.X, placed.Y) : double.NaN;
        return new FastTravelContext(known.Discovered, known.CanTravel, state.Enabled, inCombat, overencumbered, settings.SurvivalGate, cellForbids, distance, playerX, playerY);
    }

    internal static bool CurrentCellForbidsFastTravel()
    {
        if (OpenCommonwealth.Services.Papyrus.LiveState.NativeWorldState.Current.FastTravelDisabledIn(PlayerCellLocation.CellKey()))
            return true;
        if (PlayTravelHost.CurrentInteriorCell is not { } cell) return CurrentWorldspaceForbidsFastTravel();
        // Inside an interior an unreadable cell flag counts as forbidding.
        var unread = false;
        return !PlayRecordAccess.TryReadActiveRecords(records => MapTerrainFacts.CellForbidsFastTravel(new RadicleRecordReader(records)
                    { OnFailure = ex => { unread = true; GD.PushWarning($"PapyrusReferenceLookup.CurrentCellForbidsFastTravel cell decode failed: {ex.Message}"); } }, cell),
                out var forbids, ex => GD.PushWarning($"PapyrusReferenceLookup.CurrentCellForbidsFastTravel record read failed: {ex.Message}"))
            || forbids || unread;
    }

    internal static bool CurrentWorldspaceForbidsFastTravel()
    {
        if (PlayTravelHost.CurrentWorld is not { Length: > 0 } world) return false;
        return PlayRecordAccess.TryReadActiveRecords(
            records => new RadicleRecordReader(records).WorldspaceAllowsFastTravel(world) == false,
            out var forbids,
            ex => GD.PushWarning($"PapyrusReferenceLookup.CurrentWorldspaceForbidsFastTravel record read failed: {ex.Message}"))
            && forbids;
    }

    internal static double? BurdenWeight(GameSession? session) =>
        session?.Services?.ActorState is { } actors
            && PlayRecordAccess.TryReadActiveRecords(records => ActorValues.KeyFor(records, FastTravelEvaluator.ExemptValue), out var key,
                ex => GD.PushWarning($"PapyrusReferenceLookup.BurdenWeight record read failed: {ex.Message}"))
            && actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, key!, out var exempt) && exempt.CurrentValue > 0
            ? null
            : new CarryWeightReading(() => PlayerItems.Current.Entries, () => UiRecordSources.Current()?.Items, PlayerWeaponRecords.ModRecords()).Weight;

    internal static bool Overencumbered(GameSession? session) =>
        FastTravelEvaluator.IsOverEncumbered(new FastTravelParityContext(CarryWeight: BurdenWeight(session),
            CarryCapacity: UI.Bootstrap.PipBoyMapRadioFeed.CarryCapacity()));

    internal static Node3D? LiveTravelTarget(SceneTree tree, Func<string, bool> isPlayerReference, string key)
    {
        if (isPlayerReference(key)) return FindPlayer(tree.Root);
        if (ActorRegistry.Find(key) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree()) return actor.Node;
        return ReferenceEnable.Find(key) is { } reference && GodotObject.IsInstanceValid(reference) && reference.IsInsideTree() ? reference : null;
    }

    internal static (double X, double Y, double Z)? ReferencePosition(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string refKey)
    {
        Node3D? node = LiveTravelTarget(tree, isPlayerReference, refKey);
        node ??= tree.GetNodesInGroup(NpcPuppetSpawner.MarkerGroup).OfType<Node3D>()
            .FirstOrDefault(marker => marker.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString() == refKey);
        if (node is null)
            return session?.PersistentPositionOf(refKey);
        var at = node.GlobalPosition;
        return (at.X * WorldScale.UnitsPerMeter, -at.Z * WorldScale.UnitsPerMeter, at.Y * WorldScale.UnitsPerMeter);
    }

    internal static (double X, double Y, double Z)? TravelOrigin(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference)
    {
        if (!isPlayerReference(PlayerIdentity.PlayerRefKey) || FindPlayer(tree.Root) is not { } player)
            return ReferencePosition(tree, session, isPlayerReference, PlayerIdentity.PlayerRefKey);
        var at = PlayTravelHost.TravelStart(player.GlobalPosition);
        return (at.X * WorldScale.UnitsPerMeter, -at.Z * WorldScale.UnitsPerMeter, at.Y * WorldScale.UnitsPerMeter);
    }

    internal static (double X, double Y, double Z)? RecordPosition(string refKey) =>
        RadicleFormLookup.Resolve(refKey)?.Signature != "ACHR" && RadicleFormLookup.Placement(refKey) is { } placed
            ? (placed.Position.X, placed.Position.Y, placed.Position.Z)
            : null;

    internal static bool IsReference3DLoaded(SceneTree tree, Func<string, bool> isPlayerReference, string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        if (isPlayerReference(refKey)) return FindPlayer(tree.Root) is not null;
        if (ActorRegistry.Find(refKey) is { } actor && GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree()) return true;
        return ReferenceEnable.IsLoaded(refKey);
    }

    internal static bool TryResolveMoveTarget(SceneTree tree, GameSession? session, Func<string, bool> isPlayerReference, string target, out (Vector3 Position, float? Yaw, string? CellKey) resolved)
    {
        resolved = default;
        if (isPlayerReference(target) && FindPlayer(tree.Root) is PlayerController targetPlayer)
        {
            resolved = (targetPlayer.GlobalPosition, (float)targetPlayer.GlobalRotation.Y, PlayerCellLocation.CellKey());
            return true;
        }
        if (LiveTravelTarget(tree, static _ => false, target) is { } liveNode)
        {
            resolved = (liveNode.GlobalPosition, (float)liveNode.GlobalRotation.Y, PlayerCellLocation.CellKeyOf(liveNode));
            return true;
        }
        if (OffscreenSimulation.TryPlace(target, out var offscreen, out var offscreenYaw, out var offscreenCell))
        {
            resolved = (offscreen, offscreenYaw, offscreenCell);
            return true;
        }
        if (session?.PersistentPositionOf(target) is { } savedPos)
        {
            float x = (float)savedPos.X, y = (float)savedPos.Y, z = (float)savedPos.Z;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return false;
            var pos = new Vector3(x, z, -y) * WorldScale.Fo4ToGodot;
            resolved = (pos, null, session.PersistentCellOf(target));
            return true;
        }
        if (MovedReferenceNodes.Overlay(target, RadicleFormLookup.PlacementWithCell(target)) is { } targetPlacement)
        {
            var pos = new Vector3(targetPlacement.X, targetPlacement.Z, -targetPlacement.Y) * WorldScale.Fo4ToGodot;
            resolved = (pos, -targetPlacement.Heading, targetPlacement.CellKey);
            return true;
        }
        return false;
    }

    internal static EngineObjectReference MemberHandle(string refKey)
    {
        var registered = ActorRegistry.Find(refKey);
        var type = registered is not null ? "Actor" : RadicleFormLookup.Resolve(refKey)?.Signature is { } signature ? FormScriptTypes.For(signature) : null;
        return registered?.Owner is { } owner ? new EngineObjectReference(owner) { ScriptType = type } : new EngineObjectReference(refKey) { ScriptType = type };
    }

    internal static bool TryOwner(Node node, out PapyrusOwnerId owner) =>
        ActorRegistry.TryOwner(node, out owner);
}
