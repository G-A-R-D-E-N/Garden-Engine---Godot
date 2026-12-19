using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using FormKey = Radicle.Interop.FormKey;
using NpcFaction = Radicle.Interop.NpcFaction;

namespace OpenCommonwealth;

public static class PlayerOwnership
{
    internal static FormKey? PlayerBaseKey(RecordSource records) => LoadSession.PlayerBaseKey(records);

    public static bool Allows(ActivationTarget target) =>
        GameLoader.HasLoadOrder && GameLoader.TryParseKey(target.Owner ?? "", out var owner) && Allows(owner, target.OwnerRank);

    // Requires: every Radicle read here runs under the record read lock with HasLoadOrder tested inside it, so the caller must not already hold the lock.
    public static bool Allows(FormKey owner, int ownerRank)
    {
        using var hold = LoadSession.Hold();
        return AllowsHeld(owner, ownerRank);
    }

    // Requires: the caller already holds the record read lock.
    internal static bool AllowsHeld(FormKey owner, int ownerRank)
    {
        try
        {
            if (!GameLoader.HasLoadOrder) return false;
            var records = LoadSession.Records;
            if (PlayerBaseKey(records) is not { } player) return false;
            if (owner.Equals(player)) return true;
            var merged = MembershipsOf(player);
            var memberships = new NpcFaction[merged.Count];
            int idx = 0;
            foreach (var pair in merged)
                memberships[idx++] = new NpcFaction(pair.Key, pair.Value);
            return records.OwnershipAllowed(owner, player, memberships, ownerRank);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return false; }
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
        if (!GameLoader.TryParseKey(target.Owner ?? "", out var owner) || !GameLoader.TryParseKey(NpcPuppetMeta.BaseKeyOf(actor), out var self)) return false;
        if (owner.Equals(self)) return true;
        var memberships = new List<NpcFaction>();
        if (RadicleActorFactions.BaseOf(actorRefKey) is { } own)
            foreach (var pair in ActorFactions.Current.Merge(actorRefKey, own))
                memberships.Add(new NpcFaction(pair.Key, pair.Value));
        return PlayRecordAccess.TryReadRecords(records => records.OwnershipAllowed(owner, self, memberships.ToArray(), target.OwnerRank),
            out var allowed, ex => GD.PushWarning($"ActorOwnership read failed: {ex.Message}")) && allowed;
    }
}

internal static class TrespassHost
{
    // Requires: main thread; the node carries the compiled owner metas, and a failing report is logged and never reaches the activation that called it.
    public static void Report(Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        try { TrespassReports.Report(CrimeLedger.Current, ActivationTargets.From(node), PlayerOwnership.Allows); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { GD.PrintErr($"[Crime] trespass report failed: {ex.Message}"); }
    }

    // Requires: a bed is a furniture base whose FURN record carries the sleep flag (FurnitureInfo.Sleep); other furniture and power armor frames are not reported, UNVERIFIED either way.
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
