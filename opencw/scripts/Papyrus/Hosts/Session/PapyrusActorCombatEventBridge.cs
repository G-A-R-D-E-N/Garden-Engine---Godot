using System;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusActorCombatEventBridge(
    Func<GameSession?> getSession,
    Func<string, bool> givesXp,
    Action onUnresolvedKiller)
{
    private ActorDeathEvents? _deaths;
    private ActorHitEvents? _hits;
    private ActorCombatStateEvents? _combatStates;

    internal bool IsBound => _deaths is not null;

    internal void Bind(GameSession session)
    {
        var families = new ActorEventFamilies(session.Events, new ScriptRegistrationRegistry(), session.Gate,
            session.SendToReferenceAndAliases);
        _deaths = new ActorDeathEvents(families);
        _hits = new ActorHitEvents(families);
        _combatStates = new ActorCombatStateEvents(families);
    }

    internal void Subscribe()
    {
        ActorCombat.Killed += OnActorKilled;
        ActorCombat.Hit += OnActorHit;
        ActorCombat.Downed += OnActorDowned;
        NpcCombatDriver.CombatStateChanged += OnCombatStateChanged;
    }

    internal void Unsubscribe()
    {
        ActorCombat.Killed -= OnActorKilled;
        ActorCombat.Hit -= OnActorHit;
        ActorCombat.Downed -= OnActorDowned;
        NpcCombatDriver.CombatStateChanged -= OnCombatStateChanged;
    }

    internal void Unbind()
    {
        Unsubscribe();
        _deaths = null;
        _hits = null;
        _combatStates = null;
    }

    private void OnCombatStateChanged(ActorIdentity actor, string? target, int state)
    {
        if (getSession() is null) return;
        _combatStates?.Relay(actor.Owner, target, state, key => ActorRegistry.Find(key)?.Owner);
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? aggressor, string? weapon)
    {
        var session = getSession();
        if (session is null || _hits is null || combat.Identity.Owner is not { } victim || !Receives(session, victim, ActorHitEvents.OnHit)) return;
        var source = string.IsNullOrWhiteSpace(weapon) ? (PapyrusOwnerId?)null : PapyrusOwnerId.ForForm(weapon);
        _hits.Hit(victim, new ActorHit(aggressor?.Owner, source, null));
    }

    private void OnActorDowned(ActorCombat combat)
    {
        const string bleedout = "OnEnterBleedout";
        var session = getSession();
        if (session is null || combat.Identity.Owner is not { } downed || !Receives(session, downed, bleedout)) return;
        session.SendToReferenceAndAliases(bleedout, downed, []);
    }

    private void OnActorKilled(ActorCombat combat, string? killer)
    {
        if (killer is not null && givesXp(killer)) PlayerXp.Kill(combat.State.StateLevel, combat.State.LevelUnresolved);
        var session = getSession();
        if (session is null || _deaths is null || combat.Identity.Owner is not { } dead
            || !(Receives(session, dead, ActorDeathEvents.Death) || Receives(session, dead, ActorDeathEvents.Dying))) return;
        PapyrusOwnerId? killerOwner = killer is null ? null : ActorRegistry.Find(killer)?.Owner;
        if (killer is not null && killerOwner is null) onUnresolvedKiller();
        _deaths.Died(dead, killerOwner);
    }

    private static bool Receives(GameSession session, PapyrusOwnerId actor, string eventName) =>
        session.Events.IsRegistered(actor) || session.AliasReferencesHandling(eventName).Contains(actor.Discriminator);
}
