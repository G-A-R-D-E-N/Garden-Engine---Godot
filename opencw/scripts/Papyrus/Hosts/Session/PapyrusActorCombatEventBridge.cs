using System;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusActorCombatEventBridge
{
    private readonly PapyrusActorCombatEventBridgeConfig _config;
    private ActorDeathEvents? _deaths;
    private ActorHitEvents? _hits;
    private ActorCombatStateEvents? _combatStates;

    internal PapyrusActorCombatEventBridge(PapyrusActorCombatEventBridgeConfig config)
    {
        _config = config;
    }

    internal bool IsBound => _deaths is not null;

    internal void Bind(GameSession session)
    {
        var families = CreateFamilies(session);
        BindFamilies(families);
    }

    private static ActorEventFamilies CreateFamilies(GameSession session) =>
        new(session.Events, new ScriptRegistrationRegistry(), session.Gate, session.SendToReferenceAndAliases);

    private void BindFamilies(ActorEventFamilies families)
    {
        _deaths = new ActorDeathEvents(families);
        _hits = new ActorHitEvents(families, ResolveLimbs());
        _combatStates = new ActorCombatStateEvents(families);
    }

    private ActorLimbs ResolveLimbs()
    {
        var limbs = _config.LimbsOf?.Invoke() ?? new ActorLimbs();
        if (_config.RulesOf?.Invoke() is { } rules) limbs.AttachRules(rules);
        else ActorLimbsRules.Ensure(limbs);
        if (_config.CrippleFraction is not null) limbs.CrippleFraction = _config.CrippleFraction();
        return limbs;
    }

    internal ActorHitEvents? Hits => _hits;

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
        if (_config.GetSession() is null) return;
        _combatStates?.Relay(actor.Owner, target, state, key => ActorRegistry.Find(key)?.Owner);
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? aggressor, string? weapon, ActorBodyPart? part, float? mitigated, bool partDamageAlreadyMultiplied)
    {
        var session = _config.GetSession();
        var hits = _hits;
        if (session is null || hits is null || combat.Identity.Owner is not { } victim) return;
        ActorLimbsRules.Ensure(hits.Limbs);
        var data = new PapyrusActorHitData(victim, aggressor, weapon, part, mitigated, partDamageAlreadyMultiplied);
        new PapyrusActorHitRelay(new PapyrusActorHitRelayConfig(session, hits, data)).Relay(combat);
    }

    private void OnActorDowned(ActorCombat combat)
    {
        const string bleedout = "OnEnterBleedout";
        var session = _config.GetSession();
        if (!CanRelayDowned(session, combat, bleedout)) return;
        session!.SendToReferenceAndAliases(bleedout, combat.Identity.Owner!.Value, []);
    }

    private static bool CanRelayDowned(GameSession? session, ActorCombat combat, string bleedout) =>
        session is not null && combat.Identity.Owner is { } downed && Receives(session, downed, bleedout);

    private void OnActorKilled(ActorCombat combat, string? killer)
    {
        _config.OnStoryKill?.Invoke(combat.Identity.Owner?.Key ?? combat.Identity.RefKey, killer);
        AwardKillXp(combat, killer);
        if (_config.GetSession() is { } session && KillerOwner(killer) is { } hunter && combat.Identity.Owner is { } victim)
            Godot.Callable.From(() =>
            {
                if (ReferenceEquals(_config.GetSession(), session)) PlayerRemoteEvents.Killed(session, hunter, victim);
            }).CallDeferred();
        if (!CanRelayDeath(combat)) return;
        RelayDeath(combat, killer);
    }

    private void AwardKillXp(ActorCombat combat, string? killer)
    {
        if (killer is not null && _config.GivesXp(killer)) PlayerXp.Kill(combat.State.StateLevel, combat.State.LevelUnresolved);
    }

    private bool CanRelayDeath(ActorCombat combat)
    {
        var session = _config.GetSession();
        return session is not null && _deaths is not null && combat.Identity.Owner is { } dead
            && (Receives(session, dead, ActorDeathEvents.Death) || Receives(session, dead, ActorDeathEvents.Dying));
    }

    private void RelayDeath(ActorCombat combat, string? killer)
    {
        var killerOwner = KillerOwner(killer);
        if (killer is not null && killerOwner is null) _config.OnUnresolvedKiller();
        _deaths!.Died(combat.Identity.Owner!.Value, killerOwner);
    }

    private static PapyrusOwnerId? KillerOwner(string? killer) =>
        killer is null ? null : ActorRegistry.Find(killer)?.Owner;

    internal static bool Receives(GameSession session, PapyrusOwnerId actor, string eventName) =>
        session.Events.IsRegistered(actor) || session.AliasReferencesHandling(eventName).Contains(actor.Discriminator);
}

internal sealed class PapyrusActorCombatEventBridgeConfig
{
    internal PapyrusActorCombatEventBridgeConfig(Func<GameSession?> getSession, Func<string, bool> givesXp, Action onUnresolvedKiller,
        Func<ActorLimbs?>? limbsOf = null, Func<IActorBodyPartSource?>? rulesOf = null, Func<float>? crippleFraction = null,
        Action<string, string?>? onStoryKill = null)
    {
        GetSession = getSession;
        GivesXp = givesXp;
        OnUnresolvedKiller = onUnresolvedKiller;
        LimbsOf = limbsOf;
        RulesOf = rulesOf;
        CrippleFraction = crippleFraction;
        OnStoryKill = onStoryKill;
    }

    internal Func<GameSession?> GetSession { get; }
    internal Func<string, bool> GivesXp { get; }
    internal Action OnUnresolvedKiller { get; }
    internal Func<ActorLimbs?>? LimbsOf { get; }
    internal Func<IActorBodyPartSource?>? RulesOf { get; }
    internal Func<float>? CrippleFraction { get; }
    internal Action<string, string?>? OnStoryKill { get; }
}

internal readonly record struct PapyrusActorHitData(PapyrusOwnerId Victim, ActorIdentity? Aggressor, string? Weapon, ActorBodyPart? Part, float? Mitigated, bool PartDamageAlreadyMultiplied);

internal sealed class PapyrusActorHitRelayConfig
{
    internal PapyrusActorHitRelayConfig(GameSession session, ActorHitEvents hits, PapyrusActorHitData data)
    {
        Session = session;
        Hits = hits;
        Data = data;
    }

    internal GameSession Session { get; }
    internal ActorHitEvents Hits { get; }
    internal PapyrusActorHitData Data { get; }
}

internal sealed class PapyrusActorHitRelay
{
    private readonly PapyrusActorHitRelayConfig _config;

    internal PapyrusActorHitRelay(PapyrusActorHitRelayConfig config)
    {
        _config = config;
    }

    internal void Relay(ActorCombat combat) => Relay(combat.State.MaxHealth);

    internal void Relay(float? maxHealth)
    {
        var fraction = Fraction(maxHealth);
        if (ReceivesOnHit()) RelayHit(fraction);
        else RelayLimb(fraction);
    }

    private bool ReceivesOnHit() =>
        PapyrusActorCombatEventBridge.Receives(_config.Session, _config.Data.Victim, ActorHitEvents.OnHit);

    private void RelayHit(double fraction) =>
        _config.Hits.Hit(_config.Data.Victim, new ActorHit(_config.Data.Aggressor?.Owner, WeaponOwner(), null, default, _config.Data.Part, fraction, _config.Data.PartDamageAlreadyMultiplied));

    private void RelayLimb(double fraction)
    {
        if (_config.Data.Part is not null) _config.Hits.Limbs.Apply(_config.Data.Victim, _config.Data.Part.Value, fraction, _config.Data.PartDamageAlreadyMultiplied);
    }

    private double Fraction(float? maxHealth) =>
        _config.Data.Part is not null && _config.Data.Mitigated is { } amount && maxHealth is { } max && max > 0f
            ? (double)amount / max : 0d;

    private PapyrusOwnerId? WeaponOwner() =>
        string.IsNullOrWhiteSpace(_config.Data.Weapon) ? null : PapyrusOwnerId.ForForm(_config.Data.Weapon);
}
