using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;
using OpenCommonwealth.UI.Dialogs;
using FormKey = Radicle.Interop.FormKey;
using NpcFaction = Radicle.Interop.NpcFaction;

namespace OpenCommonwealth;

public static class PlayerOwnership
{
    private static readonly ConditionalWeakTable<object, Dictionary<string, int>> PlayerRelationshipRanks = new();
    private static readonly ConditionalWeakTable<object, FavorPointSettingsBox> CachedFavorSettings = new();

    private sealed class FavorPointSettingsBox(FavorPointSettings value)
    {
        public FavorPointSettings Value { get; } = value;
    }

    // Active actor executing a player command.
    public static Func<string?>? CommandedActorRefKey { get; set; } = () => SettlerCommands.Session.Commanding ? SettlerCommands.Session.Active : null;

    internal static FormKey? PlayerBaseKey(RecordSource records) => LoadSession.PlayerBaseKey(records);

    public static bool Allows(ActivationTarget target) => Allows(target, ResolveItemValue(target));

    public static bool AllowsPickup(ActivationTarget target) =>
        Allows(target) || (target.Handle is Node3D node && GodotObject.IsInstanceValid(node) && CommandedActorOwns(node));

    internal static bool CommandedActorOwns(Node3D node)
    {
        var commandedRef = CommandedActorRefKey?.Invoke();
        return !string.IsNullOrWhiteSpace(commandedRef)
            && ActorRegistry.Find(commandedRef!) is { Node: { } cmdNode }
            && GodotObject.IsInstanceValid(cmdNode)
            && ActorOwnership.Owns(node, cmdNode, commandedRef!);
    }

    public static bool Allows(ActivationTarget target, int itemValue)
    {
        if (OwnershipRules.IsFreeItemForPlayer(target.BaseType, itemValue, isPlayer: true, FreeItemValueThreshold()))
            return true;
        if (!GameLoader.HasLoadOrder) return false;
        using var hold = LoadSession.Hold();
        var globalKey = string.IsNullOrWhiteSpace(target.RefKey) ? null : ReadOwnershipGlobalHeld(target.RefKey);
        if (globalKey is not null && GlobalValueNonZeroHeld(globalKey))
            return true;
        return GameLoader.TryParseKey(target.Owner ?? "", out var owner)
            && AllowsHeld(owner, target.OwnerRank, itemValue, globalKey);
    }

    // Requires: every Radicle read here runs under the record read lock with HasLoadOrder tested inside it, so the caller must not already hold the lock.
    public static bool Allows(FormKey owner, int ownerRank, int itemValue = 0, string? ownershipGlobalKey = null)
    {
        using var hold = LoadSession.Hold();
        return AllowsHeld(owner, ownerRank, itemValue, ownershipGlobalKey);
    }

    // Requires: the caller already holds the record read lock.
    internal static bool AllowsHeld(FormKey owner, int ownerRank) => AllowsHeld(owner, ownerRank, 0, null);

    // Requires: the caller already holds the record read lock.
    internal static bool AllowsHeld(FormKey owner, int ownerRank, int itemValue, string? ownershipGlobalKey)
    {
        try
        {
            if (!GameLoader.HasLoadOrder) return false;
            var records = LoadSession.Records;
            if (ownershipGlobalKey is not null && GlobalValueNonZeroHeld(ownershipGlobalKey))
                return true;
            if (PlayerBaseKey(records) is not { } player) return false;
            if (owner.Equals(player)) return true;
            var merged = MembershipsOf(player);
            var memberships = new NpcFaction[merged.Count];
            int idx = 0;
            foreach (var pair in merged)
                memberships[idx++] = new NpcFaction(pair.Key, pair.Value);
            if (records.OwnershipAllowed(owner, player, memberships, ownerRank))
                return true;
            return IsFriendAnOwnerHeld(records, owner, player, merged, itemValue);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return false; }
    }

    internal static bool IsFriendAnOwnerHeld(
        RecordSource records,
        FormKey owner,
        FormKey player,
        IReadOnlyDictionary<FormKey, int> playerFactions,
        int itemValue)
    {
        var reader = new RadicleRecordReader(records);
        var settings = FavorSettingsHeld(records, reader);
        var ownerKey = RecordKey.Format(owner);
        var ownerSig = reader.Signature(ownerKey);
        var ranks = RelationshipRanksHeld(records, reader, RecordKey.Format(player));
        if (string.Equals(ownerSig, "FACT", StringComparison.OrdinalIgnoreCase))
        {
            var factionFavor = FactionFriendshipValueHeld(records, owner, ranks, settings);
            var inFaction = playerFactions.TryGetValue(owner, out var rank) && rank >= 0;
            return OwnershipRules.IsFriendAnOwner(false, ownerIsFaction: true, inFaction, itemValue, factionFavor);
        }
        var npcFavor = ranks.TryGetValue(ownerKey, out var relRank) ? settings.ForRank(relRank) : 0;
        return OwnershipRules.IsFriendAnOwner(owner.Equals(player), ownerIsFaction: false, playerInOwnerFaction: false, itemValue, npcFavor);
    }

    private static int FactionFriendshipValueHeld(
        RecordSource records,
        FormKey faction,
        Dictionary<string, int> playerRanks,
        FavorPointSettings settings)
    {
        if (playerRanks.Count == 0) return 0;
        // Faction flag bit 15 (0x8000): faction can be an owner.
        if (records.Winner(faction) is { } factionRec)
        {
            var flagsText = new RadicleRecordReader(records).Scalar(RecordKey.Format(faction), "FACT\\Flags");
            if (uint.TryParse(flagsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var factFlags)
                && (factFlags & 0x8000u) == 0)
                return 0;
        }
        var best = 0;
        var npcRecords = RadicleNpcRecords.For(records);
        foreach (var (npcKey, rank) in playerRanks)
        {
            var favor = settings.ForRank(rank);
            if (favor <= best || !GameLoader.TryParseKey(npcKey, out var npcForm)) continue;
            var npcFactions = npcRecords.FactsOf(npcForm).Factions;
            if (npcFactions is not null && npcFactions.TryGetValue(faction, out var npcRank) && npcRank >= 0)
                best = favor;
        }
        return best;
    }

    private static Dictionary<string, int> RelationshipRanksHeld(RecordSource records, IRecordReader reader, string playerBaseKey)
    {
        if (PlayerRelationshipRanks.TryGetValue(records.Environment, out var cached)) return cached;
        var computed = CrimeForgiveness.RanksWith(reader, playerBaseKey);
        PlayerRelationshipRanks.AddOrUpdate(records.Environment, computed);
        return computed;
    }

    private static FavorPointSettings FavorSettingsHeld(RecordSource records, IRecordReader reader)
    {
        if (CachedFavorSettings.TryGetValue(records.Environment, out var cached)) return cached.Value;
        var settings = FavorPointSettings.Read(reader);
        CachedFavorSettings.AddOrUpdate(records.Environment, new FavorPointSettingsBox(settings));
        return settings;
    }

    internal static int FreeItemValueThreshold()
    {
        if (!GameLoader.HasLoadOrder) return FavorPointSettings.Default.FreeItemValueThreshold;
        return PlayRecordAccess.TryReadRecords(
            records => FavorSettingsHeld(records, new RadicleRecordReader(records)).FreeItemValueThreshold,
            out var threshold, _ => { })
            ? threshold
            : FavorPointSettings.Default.FreeItemValueThreshold;
    }

    internal static int ResolveItemValue(ActivationTarget target) =>
        string.IsNullOrWhiteSpace(target.BaseKey) ? -1 : (UiRecordSources.Current()?.Items.Find(target.BaseKey)?.Value ?? -1);

    internal static string? ReadOwnershipGlobalHeld(string refKey)
    {
        try
        {
            var reader = new RadicleRecordReader(LoadSession.Records);
            return reader.OwnershipGlobal(refKey)
                ?? (reader.CellOf(refKey) is { } cell ? reader.OwnershipGlobal(cell) : null);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    internal static bool GlobalValueNonZeroHeld(string globalKey)
    {
        if (GameLoader.TryParseKey(globalKey, out var key) && EngineLiveState.Store.GlobalValue(key) is { } live)
            return live != 0.0;
        var reader = new RadicleRecordReader(LoadSession.Records);
        return double.TryParse(reader.Scalar(globalKey, "GLOB\\Value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && val != 0.0;
    }

    public static bool IsCrimeToActivate(Node3D node, ActivationTarget? targetOverride = null, bool sneaking = false)
    {
        if (!GodotObject.IsInstanceValid(node)) return false;
        var target = targetOverride ?? ActivationTargets.From(node);
        if (target.OwnerNoCrime || target.Groups.Contains("actors"))
            return false;

        var itemValue = ResolveItemValue(target);
        var hasOwner = !string.IsNullOrWhiteSpace(target.Owner);
        var playerIsOwner = !hasOwner || Allows(target, itemValue);

        var commandedRef = CommandedActorRefKey?.Invoke();
        bool hasCommanded = !string.IsNullOrWhiteSpace(commandedRef);
        bool commandedIsOwner = hasCommanded && CommandedActorOwns(node);

        bool isDoor = DoorInteraction.IsDoor(node);
        bool isLocked = false;
        bool hasLockKey = false;
        bool playerHasLockKey = false;
        bool hasTeleport = false;
        bool teleportCellHasOwner = false;
        bool teleportCellIsInterior = false;
        bool teleportCellIsPublic = false;
        bool playerOwnsTeleportCell = false;

        if (isDoor && !string.IsNullOrWhiteSpace(target.RefKey))
        {
            if (UiRecordSources.Current() is { } sources)
            {
                var lockFacts = new RadicleLockFacts(sources.Records, key => DoorInteraction.HoldsItem(key), linkedDoor: k => RadicleDoorLegs.Read(k)?.DoorKey);
                isLocked = Services.Ui.Lockpick.LockGate.Current(lockFacts, target.RefKey, ContainerLedger.Current) != Radicle.Interop.Native.LockKind.None;
                hasLockKey = lockFacts.TryKey(target.RefKey, out var lockKey) && lockKey is not null;
                playerHasLockKey = hasLockKey && lockFacts.HasKey(target.RefKey);
            }
            var dest = RadicleDoorLegs.Read(target.RefKey);
            hasTeleport = dest is not null || node.IsInGroup("teleport_doors");
            if (dest?.CellKey is { Length: > 0 } destCell && TryReadCellTrespass(destCell, out var cellOwner, out var cellRank, out var isInterior, out var isPublic))
            {
                teleportCellHasOwner = cellOwner is not null;
                teleportCellIsInterior = isInterior;
                teleportCellIsPublic = isPublic;
                playerOwnsTeleportCell = cellOwner is { } co && Allows(co, cellRank);
            }
        }

        bool canSleepOn = target.Groups.Contains("furniture") && FurnitureLookup.Of(node) is { Sleep: true, IsPowerArmorFrame: false };
        bool bedExempt = canSleepOn && hasOwner && !playerIsOwner && PlayerSleepWaitBridge.IsBedExempt(node);

        return ActivationCrimeRules.IsCrimeToActivate(new ActivationCrimeContext(
            BaseSignatureOrType: isDoor ? "DOOR" : target.BaseType,
            OwnedNoCrime: target.OwnerNoCrime,
            IsActorReference: target.Groups.Contains("actors"),
            HasOwner: hasOwner,
            PlayerIsOwner: playerIsOwner,
            HasCommandedActor: hasCommanded,
            CommandedActorIsOwner: commandedIsOwner,
            IsLocked: isLocked,
            HasLockKey: hasLockKey,
            PlayerHasLockKey: playerHasLockKey,
            CanActorIgnoreLock: false,
            HasTeleport: hasTeleport,
            TeleportCellHasOwner: teleportCellHasOwner,
            TeleportCellIsInterior: teleportCellIsInterior,
            TeleportCellIsPublic: teleportCellIsPublic,
            PlayerOwnsTeleportCell: playerOwnsTeleportCell,
            CanSleepOn: canSleepOn,
            BedExempt: bedExempt,
            PlayerIsSneaking: sneaking,
            TargetIsDead: false,
            ItemValue: itemValue,
            FreeItemValueThreshold: FreeItemValueThreshold()));
    }

    internal static bool TryReadCellTrespass(string cellKey, out FormKey? owner, out int rank, out bool isInterior, out bool isPublic)
    {
        owner = null;
        rank = 0;
        isInterior = false;
        isPublic = false;
        if (!GameLoader.TryParseKey(cellKey, out var key)) return false;
        if (!PlayRecordAccess.TryReadRecords<(FormKey? Owner, int Rank, bool Interior, bool Public)?>(records =>
        {
            if (records.Winner(key) is not { } record || records.Info(record).Signature != "CELL") return null;
            var info = records.Environment.Cell(record);
            var cellOwner = CellOwnership.From(info);
            var flags = (long)(info.Flags ?? 0);
            var interior = (flags & 1L) != 0;
            var pub = Radicle.Interop.RecordFieldSchemaEx.ValueOf("CELL", "CELL\\Flags", TrespassRules.PublicAreaFlag) is { } mask && (flags & mask) != 0;
            return (cellOwner?.Owner, cellOwner?.Rank ?? 0, interior, pub);
        }, out var found, _ => { }) || found is not { } data)
            return false;
        owner = data.Owner;
        rank = data.Rank;
        isInterior = data.Interior;
        isPublic = data.Public;
        return true;
    }

    // Requires: the caller already holds the record read lock.
    private static IReadOnlyDictionary<FormKey, int> MembershipsOf(FormKey player) =>
        PlayerFactions.Current.Merge(RadicleNpcRecords.For(LoadSession.Records).FactsOf(player).Factions);

    public static int Rank(string faction)
    {
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return PlayerFactions.Current.Rank(faction, null);
            var records = LoadSession.Records;
            if (PlayerBaseKey(records) is not { } player) return PlayerFactions.Current.Rank(faction, null);
            return PlayerFactions.Current.Rank(faction, RadicleNpcRecords.For(records).FactsOf(player).Factions);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return PlayerFactions.Current.Rank(faction, null); }
    }
}

internal static class ActorOwnership
{
    // Requires: main thread; the node carries the compiled owner metas, its own or else its cell's.
    public static bool Owns(Node3D thing, Node3D actor, string actorRefKey)
    {
        var target = ActivationTargets.From(thing);
        var itemValue = PlayerOwnership.ResolveItemValue(target);
        if (!GameLoader.TryParseKey(target.Owner ?? "", out var owner) || !GameLoader.TryParseKey(NpcPuppetMeta.BaseKeyOf(actor), out var self)) return false;
        if (owner.Equals(self)) return true;
        var memberships = new List<NpcFaction>();
        if (RadicleActorFactions.BaseOf(actorRefKey) is { } own)
            foreach (var pair in ActorFactions.Current.Merge(actorRefKey, own))
                memberships.Add(new NpcFaction(pair.Key, pair.Value));
        bool isTeammateOrCommanded = NpcCombatDriver.IsTeammate(actor, actorRefKey)
            || string.Equals(PlayerOwnership.CommandedActorRefKey?.Invoke(), actorRefKey, StringComparison.OrdinalIgnoreCase);
        return PlayRecordAccess.TryReadRecords(records =>
        {
            if (!string.IsNullOrWhiteSpace(target.RefKey)
                && PlayerOwnership.ReadOwnershipGlobalHeld(target.RefKey) is { } glob
                && PlayerOwnership.GlobalValueNonZeroHeld(glob))
                return true;
            if (records.OwnershipAllowed(owner, self, memberships.ToArray(), target.OwnerRank))
                return true;
            return isTeammateOrCommanded && PlayerOwnership.AllowsHeld(owner, target.OwnerRank, itemValue, null);
        }, out var allowed, ex => GD.PushWarning($"ActorOwnership read failed: {ex.Message}")) && allowed;
    }
}

internal static class TrespassHost
{
    // Requires: main thread; the node carries the compiled owner metas, and a failing report is logged and never reaches the activation that called it.
    public static void Report(Node3D node) => _ = ReportAndCheckWitnessed(node);

    public static bool ReportAndCheckWitnessed(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node)) return false;
        try
        {
            var target = ActivationTargets.From(node);
            if (!PlayerOwnership.IsCrimeToActivate(node, target)) return false;
            if (DoorInteraction.IsDoor(node) && !string.IsNullOrWhiteSpace(target.RefKey)
                && (string.IsNullOrWhiteSpace(target.Owner) || PlayerOwnership.Allows(target))
                && RadicleDoorLegs.Read(target.RefKey)?.CellKey is { Length: > 0 } destCell
                && PlayerOwnership.TryReadCellTrespass(destCell, out var destOwner, out var destRank, out var destInterior, out var destPublic)
                && destOwner is { } ownerKey
                && destInterior && !destPublic)
            {
                target = target with { Owner = RecordKey.Format(ownerKey), OwnerRank = destRank };
            }
            if (TrespassReports.Report(CrimeLedger.Current, target, PlayerOwnership.Allows, out var witnessed) is { Witnessed: true } crime)
                LiveCrimeReactions.WitnessSays(crime, SpeechSubtypes.Trespass);
            return witnessed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PrintErr($"[Crime] trespass report failed: {ex.Message}");
            return false;
        }
    }

    // Requires: a bed is a furniture base whose FURN record carries the sleep flag (FurnitureInfo.Sleep); other furniture and power armor frames are not reported.
    public static void OnDispatched(ActivationTarget target, ActivationResult result)
    {
        if (result.Status != ActivationStatus.Handled || SettlerCommandActivation.IsSettlerOutcome(result) || target.Handle is not Node3D node || !GodotObject.IsInstanceValid(node) || !target.Groups.Contains("furniture")) return;
        try
        {
            if (FurnitureLookup.Of(node) is not { Sleep: true, IsPowerArmorFrame: false }) return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
        Report(node);
    }
}

// Constraint: main thread only; acts on FURN or ACTI holder nodes carrying fo4_base_form_key.
