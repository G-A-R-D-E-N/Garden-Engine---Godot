using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using CombatReaction = Radicle.Interop.Native.CombatReaction;
using NpcTemplateReason = Radicle.Interop.Native.NpcTemplateReason;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;
using PickpocketSkillRule = OpenCommonwealth.Services.Ui.Trade.PickpocketSkills;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

/* Requires: main thread; the base memberships come from the actor's NPC_ record through its Factions template owner, the saved overlay in ActorFactions.Current is applied on top, and an unreadable base answers null so the native is refused. */
internal sealed class RadicleActorFactions : IActorFactions
{
    public int? Rank(string actor, string faction)
    {
        if (ActorFactions.Current.Changed(actor, faction) is { } changed) return changed;
        return BaseOf(actor) is { } memberships ? ActorFactions.Current.Rank(actor, faction, memberships) : null;
    }

    public void SetRank(string actor, string faction, int rank) => ActorFactions.Current.SetRank(actor, faction, rank);

    public void Leave(string actor, string faction) => ActorFactions.Current.Leave(actor, faction);

    /* Requires: key is an NPC_ base key or an actor reference key; a placed reference whose base is a leveled actor, or a runtime-created reference, is answered through the NPC_ the live actor resolved to; anything else is null. */
    public static IReadOnlyDictionary<RadicleKey, int>? BaseOf(string key)
    {
        return PlayHost.TryReadRecords(_ =>
        {
            var direct = GameLoader.TryParseKey(key, out RadicleKey parsed) ? Resolve(parsed) : null;
            return direct ?? ViaRuntimeBase(key);
        }, out var found, ex => GD.PushWarning($"RadicleActorFactions.BaseOf record read failed: {ex.Message}")) ? found : null;
    }

    private static IReadOnlyDictionary<RadicleKey, int>? Resolve(RadicleKey key)
    {
        var records = GameLoader.Records;
        if (records.Winner(key) is not { } record) return null;
        if (records.Info(record).Signature == "NPC_") return OfNpc(key);
        return records.Environment.PlacedReference(record).Base is { } basis ? OfNpc(basis) : null;
    }

    private static IReadOnlyDictionary<RadicleKey, int>? OfNpc(RadicleKey npc)
    {
        var records = GameLoader.Records;
        if (records.Winner(npc) is not { } record || records.Info(record).Signature != "NPC_") return null;
        return RadicleNpcRecords.For(records).FactsOf(npc).Factions;
    }

    private static IReadOnlyDictionary<RadicleKey, int>? ViaRuntimeBase(string key)
    {
        if (ActorRegistry.Find(key)?.Node is not { } node) return null;
        var resolved = NpcPuppetMeta.BaseKeyOf(node);
        return GameLoader.TryParseKey(resolved, out RadicleKey npc) ? OfNpc(npc) : null;
    }
}

internal static class RadicleCrimeFactions
{
    public static string? FactionOfKey(string key) => Read(key) is { Known: true, Faction: { } faction } ? RecordKey.Format(faction) : null;

    /* Requires: a script override is keyed by actor reference key, so the reference key is asked first and the base key only when no override exists for the reference. */
    public static string? FactionOfActor(string refKey, string baseKey) =>
        CrimeLedger.Current.CrimeFactions.TryGet(refKey, out _) ? FactionOfKey(refKey) : FactionOfKey(baseKey);

    /* Requires: key is an NPC_ base key or an actor reference key; a script override (SetCrimeFaction) is answered before any record is read. A placed reference whose base is a leveled actor, or a runtime-created reference, is answered through the NPC_ the live actor resolved to; anything else, an unreadable record or an unfollowable template is Known false. */
    public static NpcCrimeFaction Read(string key)
    {
        if (CrimeLedger.Current.CrimeFactions.TryGet(key, out var stored)) return NpcTemplates.OverrideOf(stored, Parse);
        return PlayHost.TryReadRecords(_ =>
        {
            var direct = GameLoader.TryParseKey(key, out RadicleKey parsed) ? Resolve(parsed) : default;
            return NpcTemplates.FirstKnown(direct, () => ViaRuntimeBase(key));
        }, out var found, ex => GD.PushWarning($"RadicleCrimeFactions.Read record read failed: {ex.Message}")) ? found : default;
    }

    private static RadicleKey? Parse(string text) => GameLoader.TryParseKey(text, out RadicleKey key) ? (RadicleKey?)key : null;

    private static NpcCrimeFaction Resolve(RadicleKey key)
    {
        var records = GameLoader.Records;
        if (records.Winner(key) is not { } record) return default;
        if (records.Info(record).Signature == "NPC_") return OfNpc(key);
        if (records.Environment.PlacedReference(record).Base is not { } basis) return default;
        return OfNpc(basis);
    }

    private static NpcCrimeFaction OfNpc(RadicleKey npc)
    {
        var records = GameLoader.Records;
        if (records.Winner(npc) is not { } record || records.Info(record).Signature != "NPC_") return default;
        var npcs = RadicleNpcRecords.For(records);
        return NpcTemplates.CrimeFactionOf(npc, npcs, npcs.OwnCrimeFaction);
    }

    /* Requires: main thread and the EnvLifetime read lock held; the live actor's resolved key (NpcSnapshots.BaseKeyOf) must itself be an NPC_ record, otherwise the answer stays unknown. */
    private static NpcCrimeFaction ViaRuntimeBase(string key)
    {
        if (ActorRegistry.Find(key)?.Node is not { } node) return default;
        var resolved = NpcPuppetMeta.BaseKeyOf(node);
        return GameLoader.TryParseKey(resolved, out RadicleKey npc) ? OfNpc(npc) : default;
    }
}

internal sealed class LiveFactionOwner : ILiveFactionOwner
{
    private readonly RadicleActorFactions _actors = new();

    private static bool IsPlayer(string actor) =>
        GameLoader.HasLoadOrder && string.Equals(PlayerIdentity.PlayerRefKey, actor, StringComparison.OrdinalIgnoreCase);

    public int? Rank(string actor, string faction) => IsPlayer(actor) ? PlayerOwnership.Rank(faction) : _actors.Rank(actor, faction);

    public bool WriteRank(string actor, string faction, int rank) => IsPlayer(actor)
        ? rank < 0 ? PlayerFactions.Current.Leave(faction) : PlayerFactions.Current.SetRank(faction, rank)
        : rank < 0 ? ActorFactions.Current.Leave(actor, faction) : ActorFactions.Current.SetRank(actor, faction, rank);

    public bool TryCrimeFaction(string actor, out string? faction)
    {
        var read = RadicleCrimeFactions.Read(actor);
        faction = read is { Known: true, Faction: { } key } ? RecordKey.Format(key) : null;
        return read.Known;
    }

    public bool SetCrimeFaction(string actor, string? faction)
    {
        CrimeLedger.Current.CrimeFactions.Set(actor, faction);
        return true;
    }

    public int CrimeGold(string faction, bool violent) => CrimeLedger.Current.CrimeGold(faction, violent);

    public bool ModifyCrimeGold(string faction, int delta, bool violent) => CrimeLedger.Current.ModifyCrimeGold(faction, delta, violent);
}
