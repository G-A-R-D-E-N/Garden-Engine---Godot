using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal sealed class LiveCapsPurse(string capsItem) : ICapsPurse
{
    public int Caps => PlayerItems.Current.CountOf(capsItem);

    public bool Take(int amount) => PlayerItems.Current.Spend(capsItem, amount);

    /* Requires: main thread; the caps item is whatever MISC the records name by the barter caps editor id, with no constant fallback. */
    public static LiveCapsPurse Resolve() =>
        PlayRecordAccess.TryReadRecords(records => records.FindEditorId(BarterPricing.CapsEditorId, "MISC") is { } caps
                ? RecordKey.Format(records.Info(caps).FormKey) : null,
            out var key, ex => GD.PushWarning($"LiveCapsPurse.Resolve record read failed: {ex.Message}")) && key is not null
            ? new LiveCapsPurse(key)
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "LiveCapsPurse.Resolve",
                "the records name no caps item", RefusalReason.MissingService);
}

internal static class LiveCrimeCustody
{
    public static bool CanPay(string faction) => CrimePayments.CanPay(CrimeLedger.Current, faction, LiveCapsPurse.Resolve());

    public static int Pay(string faction, bool removeStolenItems = true, bool goToJail = true)
    {
        var stolen = removeStolenItems ? CrimeLedger.Current.SnapshotStolen(faction) : (Total: 0, Items: System.Array.Empty<(string Item, int Count)>());
        var settled = CrimePayments.Pay(CrimeLedger.Current, faction, LiveCapsPurse.Resolve());
        if (settled.Outcome == BountyOutcome.Insufficient)
        {
            GD.PushWarning($"LiveCrimeCustody.Pay: {faction} not paid, {settled.Remaining} crime gold still owed");
            return settled.Paid;
        }
        if (removeStolenItems)
        {
            RemoveStolenItems(faction, stolen.Items);
            CrimeLedger.Current.ConfiscateStolen(faction, stolen.Total);
        }
        if (settled.Outcome == BountyOutcome.NoBounty
            && !CrimeLedger.Current.Standing.CoversByScript(other => string.Equals(other, faction, System.StringComparison.OrdinalIgnoreCase)))
            CrimeLedger.Current.FlagEnemy(faction, false);
        if (ActorRegistry.Player is { } player && GodotObject.IsInstanceValid(player.Node))
        {
            if (goToJail && ResolveJailDestination(faction) is { } destination)
                TryTeleportToJail(destination, player, onArrived: null, out _);
            LiveCrimeYield.CeaseFire(player, ActorRegistry.Npcs());
        }
        return settled.Paid;
    }

    public static bool SendToJail(string faction, bool removeInventory = true, bool realJail = false)
    {
        if (string.IsNullOrWhiteSpace(faction)) return false;
        if (!realJail)
        {
            CommitJailSentence(faction, removeInventory, realJail: false);
            if (ActorRegistry.Player is { } quickPlayer && GodotObject.IsInstanceValid(quickPlayer.Node))
            {
                if (ResolveJailDestination(faction) is { } quickDestination)
                    TryTeleportToJail(quickDestination, quickPlayer, onArrived: null, out _);
                LiveCrimeYield.CeaseFire(quickPlayer, ActorRegistry.Npcs());
            }
            return true;
        }
        if (ActorRegistry.Player is not { } player || !GodotObject.IsInstanceValid(player.Node))
            return false;
        if (ResolveJailDestination(faction) is not { } destination)
        {
            GD.PushWarning($"LiveCrimeCustody: real jail for {faction} refused: no usable jail marker found");
            return false;
        }
        if (!TryTeleportToJail(destination, player, onArrived: arrived =>
            {
                if (!arrived)
                {
                    GD.PushWarning($"LiveCrimeCustody: real jail arrival failed for {faction}; sentence not committed");
                    return;
                }
                CommitJailSentence(faction, removeInventory, realJail: true);
                if (ActorRegistry.Player is { } arrivedPlayer && GodotObject.IsInstanceValid(arrivedPlayer.Node))
                    LiveCrimeYield.CeaseFire(arrivedPlayer, ActorRegistry.Npcs());
            }, out var deferred))
            return false;
        if (!deferred)
        {
            CommitJailSentence(faction, removeInventory, realJail: true);
            LiveCrimeYield.CeaseFire(player, ActorRegistry.Npcs());
        }
        return true;
    }

    private static void CommitJailSentence(string faction, bool removeInventory, bool realJail)
    {
        if (removeInventory)
            RemoveStolenItems(faction, CrimeLedger.Current.StolenItems(faction));
        var sentence = CrimeLedger.Current.ServeJail(faction, removeInventory, realJail);
        if (sentence.DaysServed > 0 && Lighting.EnvironmentController.Active?.Clock is { } clock)
            clock.PassHours(sentence.DaysServed * 24L);
        GD.Print($"[Crime] player jailed by {faction} (realJail={realJail}): {sentence.DaysServed} day(s), {sentence.BountyCleared} bounty cleared, {sentence.StolenValueConfiscated} stolen confiscated");
    }

    private readonly record struct JailDestination(string MarkerKey, PlacementLocation Placement, Vector3 Target);

    private static void RemoveStolenItems(string faction, System.Collections.Generic.IReadOnlyList<(string Item, int Count)> items)
    {
        var remaining = new System.Collections.Generic.Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var (item, count) in items)
        {
            if (string.IsNullOrWhiteSpace(item) || count <= 0) continue;
            remaining[item] = remaining.TryGetValue(item, out var existing) ? existing + count : count;
        }
        if (remaining.Count == 0) return;
        var toRemove = new System.Collections.Generic.List<(string Id, ItemState State, int Take)>();
        foreach (var entry in PlayerItems.Current.Entries)
        {
            if (entry.Count <= 0 || string.IsNullOrWhiteSpace(entry.State.StolenOwner)) continue;
            if (!remaining.TryGetValue(entry.Id, out var need) || need <= 0) continue;
            if (!OwnerBelongsToFaction(entry.State.StolenOwner, faction)) continue;
            var take = System.Math.Min(need, entry.Count);
            toRemove.Add((entry.Id, entry.State, take));
            remaining[entry.Id] = need - take;
        }
        foreach (var (id, state, take) in toRemove)
        {
            if (PlayerItems.Current.Remove(id, state, take))
                PlayerItems.Current.Report(id, -take);
        }
    }

    private static bool OwnerBelongsToFaction(string owner, string faction)
    {
        if (string.Equals(owner, faction, System.StringComparison.OrdinalIgnoreCase)) return true;
        string? resolved = null;
        try { resolved = CrimeLedger.Current.Facts?.FactionOf(owner); }
        catch (System.Exception ex) when (ex is not System.OutOfMemoryException) { resolved = null; }
        resolved ??= RadicleCrimeFactions.FactionOfKey(owner);
        return resolved is not null && string.Equals(resolved, faction, System.StringComparison.OrdinalIgnoreCase);
    }

    private static JailDestination? ResolveJailDestination(string faction)
    {
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                if (!GameLoader.TryParseKey(faction, out Radicle.Interop.FormKey fKey) || records.Winner(fKey) is not { } rec)
                    return (string?)null;
                var reader = new RadicleRecordReader(records);
                var raw = RecordRows.Link(reader, faction, "FACT\\ExteriorJailMarker") ?? reader.Scalar(faction, "FACT\\ExteriorJailMarker");
                return string.IsNullOrWhiteSpace(raw) ? null : raw;
            }, out var markerKey, ex => GD.PushWarning($"LiveCrimeCustody jail marker read failed: {ex.Message}"))
            || string.IsNullOrWhiteSpace(markerKey))
            return null;
        if (RadicleFormLookup.PlacementWithCell(markerKey) is not { } marker) return null;
        var target = new Vector3((float)(marker.X * WorldScale.Fo4ToGodot), (float)(marker.Z * WorldScale.Fo4ToGodot), (float)(-marker.Y * WorldScale.Fo4ToGodot));
        return new JailDestination(markerKey, marker, target);
    }

    private static bool TryTeleportToJail(JailDestination destination, ActorIdentity player, System.Action<bool>? onArrived, out bool deferred)
    {
        deferred = false;
        var marker = destination.Placement;
        var markerKey = destination.MarkerKey;
        var target = destination.Target;
        var yaw = (float)player.Node.Rotation.Y;
        if (marker.IsInterior == false && PlayTravelHost.IsOtherWorld(marker.WorldspaceKey))
        {
            if (!PlayTravelHost.TryTravel(marker.WorldspaceKey, new Transform3D(new Basis(Vector3.Up, yaw), target), arrived: onArrived, cause: PlayTravelCause.Teleport))
            {
                GD.PushWarning($"LiveCrimeCustody: jail marker {markerKey} is in worldspace {marker.WorldspaceKey}, which cannot be travelled to");
                return false;
            }
            deferred = true;
            return true;
        }
        var route = PlayTravelRouter.PlanMove(PlayTravelHost.CurrentInteriorCell, marker.CellKey, marker.IsInterior, PlayTravelHost.CanTravel(marker.CellKey));
        if (route.Kind == MoveRouteKind.TravelToCell)
        {
            if (!PlayTravelHost.TryTravel(route.TargetCellKey, new Transform3D(new Basis(Vector3.Up, yaw), target), arrived: onArrived, cause: PlayTravelCause.Teleport))
            {
                GD.PushWarning($"LiveCrimeCustody: jail marker {markerKey} in cell {route.TargetCellKey ?? "(unknown)"} travel failed to start");
                return false;
            }
            deferred = true;
            return true;
        }
        if (route.Kind == MoveRouteKind.Refuse)
        {
            GD.PushWarning($"LiveCrimeCustody: jail marker {markerKey} in cell {marker.CellKey ?? "(unknown)"} refused: no active travel host or compiled interior");
            return false;
        }
        PlayHost.TeleportPlayer(player.Node, target, yaw);
        return true;
    }

    public static int StolenValue(string faction, bool witnessed) => CrimeLedger.Current.StolenValue(faction, witnessed);

    public static bool AssaultAlarm(string key, bool isActor)
    {
        if (!isActor)
        {
            var factions = new RadicleActorFactions();
            return CrimeAlarm.NearestMember(CrimeLedger.Current, actor => factions.Rank(actor, key) >= 0) is { } member && AssaultAlarm(member, true);
        }
        if (LiveFactionOwner.IsPlayer(key) || ActorRegistry.Find(key) is not { } found || !GodotObject.IsInstanceValid(found.Node)
            || !found.Node.IsInsideTree() || !NpcPuppetMeta.IsEnabled(found.Node) || ActorDetection.IsDead(found)) return false;

        var isAlreadyHostile = NpcCombatDriver.Controls(found.Node);
        var isPlayerSneaking = ActorRegistry.Player?.Node is PlayerController pc && pc.PlayerSneaking;
        if (OpenCommonwealth.Core.Mods.FriendlyFirePolicy.Current.ShouldSuppressHostility(key, isAlreadyHostile, isPlayerSneaking))
            return false;

        LiveCrimeAlarms.Engage(key, PlayerIdentity.PlayerRefKey);
        if (RadicleCrimeFactions.FactionOfKey(key) is not { } faction) return false;
        CrimeLedger.Current.Provoke(faction);
        return LiveCrimeAlarms.Alarm(CrimeLedger.Current, faction, PlayerIdentity.PlayerRefKey).AlarmedRefs.Count > 0;
    }
}
