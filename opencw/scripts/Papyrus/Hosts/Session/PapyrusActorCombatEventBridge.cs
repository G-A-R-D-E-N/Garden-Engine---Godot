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

    internal bool IsBound => _deaths is not null;

    internal void Bind(GameSession session)
    {
        var families = new ActorEventFamilies(session.Events, new ScriptRegistrationRegistry(), session.Gate);
        _deaths = new ActorDeathEvents(families);
        _hits = new ActorHitEvents(families);
    }

    internal void Subscribe()
    {
        ActorCombat.Killed += OnActorKilled;
        ActorCombat.Hit += OnActorHit;
    }

    internal void Unsubscribe()
    {
        ActorCombat.Killed -= OnActorKilled;
        ActorCombat.Hit -= OnActorHit;
    }

    internal void Unbind()
    {
        Unsubscribe();
        _deaths = null;
        _hits = null;
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? aggressor, string? weapon)
    {
        var session = getSession();
        if (session is null || _hits is null || combat.Identity.Owner is not { } victim || !session.Events.IsRegistered(victim)) return;
        var source = string.IsNullOrWhiteSpace(weapon) ? (PapyrusOwnerId?)null : PapyrusOwnerId.ForForm(weapon);
        _hits.Hit(victim, new ActorHit(aggressor?.Owner, source, null));
    }

    private void OnActorKilled(ActorCombat combat, string? killer)
    {
        if (killer is not null && givesXp(killer)) PlayerXp.Kill(combat);
        var session = getSession();
        if (session is null || _deaths is null || combat.Identity.Owner is not { } dead || !session.Events.IsRegistered(dead)) return;
        PapyrusOwnerId? killerOwner = killer is null ? null : ActorRegistry.Find(killer)?.Owner;
        if (killer is not null && killerOwner is null) onUnresolvedKiller();
        _deaths.Died(dead, killerOwner);
    }
}
