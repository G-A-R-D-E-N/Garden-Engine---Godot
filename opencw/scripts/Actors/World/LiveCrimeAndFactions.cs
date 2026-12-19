using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Simulation.Services;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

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
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var direct = GameLoader.TryParseKey(key, out RadicleKey parsed) ? Resolve(records, parsed) : default;
            return NpcTemplates.FirstKnown(direct, () => ViaRuntimeBase(records, key));
        }, out var found, ex => GD.PushWarning($"RadicleCrimeFactions.Read record read failed: {ex.Message}")) ? found : default;
    }

    private static RadicleKey? Parse(string text) => GameLoader.TryParseKey(text, out RadicleKey key) ? (RadicleKey?)key : null;

    private static NpcCrimeFaction Resolve(RecordSource records, RadicleKey key)
    {
        if (records.Winner(key) is not { } record) return default;
        if (records.Info(record).Signature == "NPC_") return OfNpc(records, key);
        if (records.Environment.PlacedReference(record).Base is not { } basis) return default;
        return OfNpc(records, basis);
    }

    private static NpcCrimeFaction OfNpc(RecordSource records, RadicleKey npc)
    {
        if (records.Winner(npc) is not { } record || records.Info(record).Signature != "NPC_") return default;
        var npcs = RadicleNpcRecords.For(records);
        return NpcTemplates.CrimeFactionOf(npc, npcs, npcs.OwnCrimeFaction);
    }

    /* Requires: main thread and the record read lock held; the live actor's resolved key (NpcSnapshots.BaseKeyOf) must itself be an NPC_ record, otherwise the answer stays unknown. */
    private static NpcCrimeFaction ViaRuntimeBase(RecordSource records, string key)
    {
        if (ActorRegistry.Find(key)?.Node is not { } node) return default;
        var resolved = NpcPuppetMeta.BaseKeyOf(node);
        return GameLoader.TryParseKey(resolved, out RadicleKey npc) ? OfNpc(records, npc) : default;
    }
}

internal sealed class LiveFactionOwner : ILiveFactionOwner
{
    private readonly RadicleActorFactions _actors = new();

    internal static bool IsPlayer(string actor) =>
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

    public bool CanPayCrimeGold(string faction) => LiveCrimeCustody.CanPay(faction);

    public int PayCrimeGold(string faction) => LiveCrimeCustody.Pay(faction);

    public int StolenItemValue(string faction, bool witnessed) => LiveCrimeCustody.StolenValue(faction, witnessed);

    public bool SendAssaultAlarm(string key, bool isActor) => LiveCrimeCustody.AssaultAlarm(key, isActor);
}

internal static class CrimeHostWiring
{
    /* Requires: runs once at assembly load; every seam is lazy, so nothing reads a record or a node until a crime is reported. */
    [ModuleInitializer]
    internal static void Install()
    {
        RecordCrimeFacts.DefaultNpcFaction = RadicleCrimeFactions.FactionOfKey;
        CrimeLedger.Current.Witnesses ??= new GodotWitnessSource();
        CrimeLedger.Current.Formula ??= CrimeLedger.BountyFor;
        ActivationDispatcher.Dispatched ??= TrespassHost.OnDispatched;
        LiveCrimeAlarms.Install();
    }
}

public static class LiveCrimeAlarms
{
    public static void Install()
    {
        ActorCombat.Hit -= OnHit;
        ActorCombat.Hit += OnHit;
        ActorCombat.Killed -= OnKilled;
        ActorCombat.Killed += OnKilled;
    }

    static void OnHit(ActorCombat victim, ActorIdentity? attacker, string? weapon, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? part, float? mitigated, bool partDamageAlreadyMultiplied)
    {
        if (attacker is not { Kind: ActorKind.Player } || victim.State.IsDead || LethalBlow(victim) || IsTeammate(victim) || IsHostileToPlayer(victim)) return;
        var crime = Report(victim, CrimeKind.Attack);
        Raise(crime);
    }

    static bool IsTeammate(ActorCombat victim) =>
        ContainerLedger.Current.Companions.IsTeammate(victim.Identity.RefKey,
            NpcPuppetMeta.TeammatePredicate(victim)?.Invoke(victim.Identity.RefKey) == true);

    static bool LethalBlow(ActorCombat victim) =>
        victim.State.Health is { } health && health <= 0f;

    static void OnKilled(ActorCombat victim, string? killer)
    {
        if (killer is null || !string.Equals(killer, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase) || IsHostileToPlayer(victim)) return;
        var crime = Report(victim, CrimeKind.Murder);
        Raise(crime);
    }

    public static bool ShouldReportCombatCrime(ActorRelation victimToPlayer) =>
        victimToPlayer != ActorRelation.Enemy;

    private static bool IsHostileToPlayer(ActorCombat victim) =>
        ActorRegistry.Player is { } player && !ShouldReportCombatCrime(ActorRelations.Source.Between(victim.Identity, player));

    static CrimeEvent Report(ActorCombat victim, CrimeKind kind) =>
        CrimeLedger.Current.Report(kind, victim.Identity.RefKey, victim.Identity.NpcKey, 1, victim.Identity.RefKey, witnessed: false);

    static void Raise(CrimeEvent crime)
    {
        if (crime.Faction is not { } faction) return;
        Alarm(CrimeLedger.Current, faction, PlayerIdentity.PlayerRefKey, crime.Kind);
    }

    public static GuardAlarmPlan Alarm(CrimeLedger ledger, string faction, string playerRefKey, CrimeKind kind = CrimeKind.Attack) =>
        CrimeAlarm.Alarm(ledger, faction, playerRefKey, kind, refKey => Engage(refKey, playerRefKey));

    public static void Engage(string refKey, string playerRefKey)
    {
        var actor = ActorRegistry.Find(refKey);
        var detection = actor?.Node is { } node && GodotObject.IsInstanceValid(node) ? node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) : null;
        detection?.Engage(playerRefKey);
    }
}

public sealed class GodotWitnessSource : IWitnessSource
{
    private readonly CrimeWitnessService _service = new(RadicleCrimeFactions.FactionOfActor, CrimeWitnessService.IgnoresStealing);

    public IReadOnlyList<WitnessCandidate> Candidates() => _service.Candidates();
}
