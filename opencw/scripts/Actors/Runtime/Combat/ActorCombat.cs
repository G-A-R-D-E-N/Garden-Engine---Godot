using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Vats;
using Vector3 = Godot.Vector3;
using WorldScale = OpenCommonwealth.Services.WorldScale;

namespace OpenCommonwealth;

public readonly record struct LimbHit(OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart Part, bool AlreadyMultiplied = false);

public partial class ActorCombat : Node
{
    public const string NodeName = "ActorCombat";

    [Signal] public delegate void DiedEventHandler(string killerRefKey);

    internal static event Action<Node, ActorIdentity>? Dying;
    public static event Action<ActorCombat, string?>? Killed;
    public static event Action<ActorCombat>? Downed;
    public static event Action<ActorCombat, HitReaction>? Reacted;
    public static event Action<ActorCombat, ActorIdentity?, string?, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart?, float?, bool>? Hit;
    internal static Func<string, double?>? ResistanceReader { get; set; }
    internal static Func<string, bool?>? AliasEssentialReader { get; set; }
    internal static DeathForceSettings? DeathForceOverride { get; set; }
    internal static double? DismemberChanceOverride { get; set; }
    internal static IBodyPartSource? BodyPartOverride { get; set; }
    internal static Func<double>? DeathRollOverride { get; set; }
    internal static Action<Node3D, Vector3, float>? DeathImpulseSink { get; set; }
    internal static Action<Node3D, byte>? GoreSink { get; set; }

    public ActorState State { get; private set; } = null!;
    public ActorIdentity Identity { get; private set; } = null!;

    public static ActorCombat Attach(Node3D puppet, ActorIdentity identity, ActorState state)
    {
        if (Of(puppet) is { } existing) return existing;
        var combat = new ActorCombat { Name = NodeName, State = state, Identity = identity };
        puppet.AddChild(combat);
        return combat;
    }

    internal static PairedSession? TryBeginPairedKillmove(
        ActorCombat attacker,
        ActorCombat victim,
        PairedRequest request,
        IPairedConditionFacts? facts,
        Func<double>? roll = null)
    {
        if (attacker is null || victim is null || request is null) return null;
        return TryBeginPairedKillmove(attacker.Identity, victim.Identity, request, facts, roll);
    }

    internal static PairedSession? TryBeginPairedKillmove(
        ActorIdentity attacker,
        ActorIdentity victim,
        PairedRequest request,
        IPairedConditionFacts? facts,
        Func<double>? roll = null)
    {
        if (!PairedPairUsable(attacker, victim, request)) return null;
        var sources = OpenCommonwealth.UI.UiRecordSources.Current();
        if (sources is null) return null;
        var settings = PairedRuntime.SettingsFor(sources);
        var candidates = PairedRuntime.CandidatesFor(sources);
        if (candidates.Count == 0) return null;
        if (request.Kind != PairedTriggerKind.ExplicitIdle && settings.Chance <= 0) return null;
        var choice = PairedTrigger.Evaluate(request, candidates, settings, facts ?? PairedRuntime.FactsFor(attacker, victim), roll ?? (static () => Random.Shared.NextDouble()), PlayerRefOf());
        if (choice is null) return null;
        var session = new PairedSession(choice, attacker.RefKey, victim.RefKey, settings.DurationSeconds ?? 0);
        if (!PairedRuntime.TryPlayBoth(attacker, victim, choice, session))
        {
            session.Cancel("no playable paired clip");
            return null;
        }
        PairedRuntime.Begin(attacker, victim, session);
        return session;
    }

    private static bool PairedPairUsable(ActorIdentity attacker, ActorIdentity victim, PairedRequest request)
    {
        if (attacker is null || victim is null || request is null) return false;
        if (string.IsNullOrWhiteSpace(attacker.RefKey) || string.IsNullOrWhiteSpace(victim.RefKey)) return false;
        if (string.Equals(attacker.RefKey, victim.RefKey, StringComparison.OrdinalIgnoreCase)) return false;
        if (!GodotObject.IsInstanceValid(attacker.Node) || !GodotObject.IsInstanceValid(victim.Node)) return false;
        if (!attacker.Node.IsInsideTree() || !victim.Node.IsInsideTree()) return false;
        if (_pairedByPuppet.TryGetValue(attacker.Node, out var held) && held?.Locked == true) return false;
        if (_pairedByPuppet.TryGetValue(victim.Node, out var heldVictim) && heldVictim?.Locked == true) return false;
        return PairedIdentityMatches(attacker, victim);
    }

    private static bool PairedIdentityMatches(ActorIdentity attacker, ActorIdentity victim)
    {
        if (ActorCombat.Of(attacker.Node) is { } liveAttacker && liveAttacker.Identity.RefKey != attacker.RefKey) return false;
        if (ActorCombat.Of(victim.Node) is { } liveVictim && liveVictim.Identity.RefKey != victim.RefKey) return false;
        return true;
    }

    private static uint PlayerRefOf()
    {
        if (ActorRegistry.Player is not { } playerIdentity) return 0;
        return GameLoader.TryParseKey(playerIdentity.RefKey, out var playerKey) ? playerKey.LocalId : 0;
    }

    internal static PairedSession? TryBeginExplicitPairedIdle(
        ActorCombat attacker,
        ActorCombat victim,
        string idleKey,
        IPairedConditionFacts? facts = null,
        double pendingDamage = 0)
    {
        if (attacker is null || victim is null || string.IsNullOrWhiteSpace(idleKey)) return null;
        return TryBeginExplicitPairedIdle(attacker.Identity, victim.Identity, idleKey, facts, pendingDamage);
    }

    internal static PairedSession? TryBeginExplicitPairedIdle(
        ActorIdentity attacker,
        ActorIdentity victim,
        string idleKey,
        IPairedConditionFacts? facts = null,
        double pendingDamage = 0)
    {
        if (attacker is null || victim is null || string.IsNullOrWhiteSpace(idleKey)) return null;
        var request = new PairedRequest(
            PairedTriggerKind.ExplicitIdle,
            attacker.RefKey,
            victim.RefKey,
            WeaponIsMelee: true,
            AttackerSneaking: false,
            DamageWouldKill: false,
            VictimCanDie: true,
            VictimHealthFraction: null,
            ExplicitIdleKey: idleKey,
            PendingDamage: pendingDamage);
        return TryBeginPairedKillmove(attacker, victim, request, facts);
    }

    internal static bool TryBeginPairedOnDamage(
        ActorCombat victim,
        ActorIdentity? attackerIdentity,
        string? weaponKey,
        bool weaponIsMelee,
        double rawDamage,
        double sneakingMultiplier = 1)
    {
        if (victim is null || !GodotObject.IsInstanceValid(victim)) return false;
        var attacker = attackerIdentity ?? ActorRegistry.Player;
        if (attacker is null || string.Equals(attacker.RefKey, victim.Identity.RefKey, StringComparison.OrdinalIgnoreCase)) return false;
        if (!GodotObject.IsInstanceValid(attacker.Node)) return false;
        var nowSneaking = attacker.Node is PlayerController { PlayerSneaking: true };
        return TryBeginPairedOnDamage(victim.Identity, attacker, weaponKey, weaponIsMelee, rawDamage, nowSneaking, sneakingMultiplier) is not null;
    }

    internal static PairedSession? TryBeginPairedOnDamage(
        ActorIdentity victimIdentity,
        ActorIdentity attackerIdentity,
        string? weaponKey,
        bool weaponIsMelee,
        double rawDamage,
        bool attackerSneaking,
        double sneakingMultiplier = 1)
    {
        if (!CanEvaluatePairedDamage(victimIdentity, attackerIdentity, rawDamage)) return null;
        var victimState = ActorCombat.Of(victimIdentity.Node)?.State;
        if (victimState?.IsDead == true || victimState?.Protection == ActorProtection.Invulnerable) return null;
        if (!PairedDamageSizing.TrySize(victimIdentity, attackerIdentity, victimState, rawDamage, out var fraction, out var canDie, out var wouldKillDamage)) return null;
        sneakingMultiplier = ResolvePairedSneakMultiplier(attackerSneaking, sneakingMultiplier);
        var damageWouldKill = WouldDamageKill(victimIdentity, victimState, wouldKillDamage, canDie);
        var kind = ResolvePairedKind(attackerSneaking, sneakingMultiplier, weaponIsMelee, damageWouldKill);
        if (kind is not { } trigger) return null;
        var request = new PairedRequest(
            trigger,
            attackerIdentity.RefKey,
            victimIdentity.RefKey,
            WeaponIsMelee: weaponIsMelee,
            AttackerSneaking: attackerSneaking,
            DamageWouldKill: damageWouldKill,
            VictimCanDie: canDie,
            VictimHealthFraction: fraction,
            ExplicitIdleKey: null,
            PendingDamage: rawDamage);
        return TryBeginPairedKillmove(attackerIdentity, victimIdentity, request, null);
    }

    private static bool CanEvaluatePairedDamage(ActorIdentity? victimIdentity, ActorIdentity? attackerIdentity, double rawDamage) =>
        victimIdentity is not null
        && attackerIdentity is not null
        && !string.Equals(victimIdentity.RefKey, attackerIdentity.RefKey, StringComparison.OrdinalIgnoreCase)
        && double.IsFinite(rawDamage)
        && rawDamage > 0;

    private static double ResolvePairedSneakMultiplier(bool attackerSneaking, double sneakingMultiplier)
    {
        if (!attackerSneaking || sneakingMultiplier != 1) return sneakingMultiplier;
        var sourced = PairedRuntime.SettingsForCurrent();
        return sourced.SneakMultiplierValue > 1 ? sourced.SneakMultiplierValue : sneakingMultiplier;
    }

    private static bool WouldDamageKill(ActorIdentity victimIdentity, ActorState? victimState, double wouldKillDamage, bool canDie) =>
        canDie && (victimState is not null
            ? victimState.Health is { } h && h - (float)Math.Min(wouldKillDamage, float.MaxValue) <= 0f
            : victimIdentity.Kind == ActorKind.Player && !PlayerHealth.GodMode && PlayerHealth.Current is { } pv && PlayerHealth.Target is PlayerVitalsTarget target
                && pv.Health - PlayerHealth.IncomingDamage(target.HealthDamage(wouldKillDamage), DamageSource.Melee).Damage <= 0);

    private static PairedTriggerKind? ResolvePairedKind(bool attackerSneaking, double sneakingMultiplier, bool weaponIsMelee, bool damageWouldKill)
    {
        if (attackerSneaking && double.IsFinite(sneakingMultiplier) && sneakingMultiplier > 1)
            return PairedTriggerKind.StealthStrike;
        return weaponIsMelee && damageWouldKill ? PairedTriggerKind.LethalMelee : null;
    }

    private static class PairedDamageSizing
    {
        internal static bool TrySize(ActorIdentity victimIdentity, ActorIdentity attackerIdentity, ActorState? victimState, double rawDamage, out double fraction, out bool canDie, out double wouldKillDamage)
        {
            fraction = 0;
            canDie = false;
            wouldKillDamage = rawDamage;
            if (victimState is not null) return TrySizeNpc(victimIdentity, attackerIdentity, victimState, rawDamage, out fraction, out canDie, out wouldKillDamage);
            return TrySizePlayer(victimIdentity, out fraction, out canDie);
        }

        private static bool TrySizeNpc(ActorIdentity victimIdentity, ActorIdentity attackerIdentity, ActorState victimState, double rawDamage, out double fraction, out bool canDie, out double wouldKillDamage)
        {
            fraction = 0;
            canDie = false;
            wouldKillDamage = rawDamage;
            if (victimState.Health is not { } health || victimState.MaxHealth is not { } max || max <= 0f || !float.IsFinite(health) || !float.IsFinite(max)) return false;
            fraction = Math.Clamp(health / max, 0, 1);
            if (!victimState.WornKnown) return false;
            var profile = ActorResistance.ProfileFor(victimState, victimIdentity.NpcKey, ResistanceReader ?? (_ => null));
            wouldKillDamage = DamageResistanceCurve.Mitigate(attackerIdentity.Kind == ActorKind.Player ? SurvivalDamage.Dealt(rawDamage) : rawDamage, DamageType.Ballistic, profile, ActorResistance.MitigationSettings);
            var protection = victimState.EffectiveProtection;
            canDie = protection == ActorProtection.None
                || (protection == ActorProtection.Protected && attackerIdentity.Kind == ActorKind.Player);
            return true;
        }

        private static bool TrySizePlayer(ActorIdentity victimIdentity, out double fraction, out bool canDie)
        {
            fraction = 0;
            canDie = false;
            if (victimIdentity.Kind != ActorKind.Player || PlayerHealth.Current is not { } vitals) return false;
            if (vitals.Health <= 0) return false;
            if (vitals.MaxHealth <= 0) return false;
            fraction = Math.Clamp(vitals.Health / vitals.MaxHealth, 0, 1);
            canDie = true;
            return true;
        }
    }

    internal static void TickPairedSession(PairedSession session, double delta)
    {
        if (session is null || !double.IsFinite(delta) || delta <= 0) return;
        if (!session.Locked) return;
        var attackerNode = NodeOf(session.AttackerKey);
        var victimNode = NodeOf(session.VictimKey);
        if (attackerNode is null || victimNode is null || !GodotObject.IsInstanceValid(attackerNode) || !GodotObject.IsInstanceValid(victimNode))
        {
            PairedRuntime.End(session, cancelled: true, "an actor left the tree");
            return;
        }
        if (ActorCombat.Of(victimNode) is { State.IsDead: true } || ActorCombat.Of(attackerNode) is { State.IsDead: true })
        {
            PairedRuntime.End(session, cancelled: true, "an actor died during the paired animation");
            return;
        }
        var stillPlaying = PairedRuntime.ClipsPlaying(attackerNode, victimNode);
        if (session.DurationSecondsValue > 0)
        {
            session.Tick(delta);
            return;
        }
        if (stillPlaying)
        {
            session.Tick(delta);
            return;
        }
        PairedRuntime.End(session, cancelled: false, null);
    }

    internal static void CancelPairedFor(Node3D puppet, string reason)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        if (_pairedByPuppet.TryGetValue(puppet, out var session)) PairedRuntime.End(session, cancelled: true, reason);
    }

    internal static bool IsPairedLocked(Node3D puppet) =>
        puppet is not null && GodotObject.IsInstanceValid(puppet) && _pairedByPuppet.TryGetValue(puppet, out var session) && (session?.Locked == true);

    internal static readonly Dictionary<Node3D, PairedSession> _pairedByPuppet = [];

    internal static Node3D? NodeOf(string refKey) => ActorRegistry.Find(refKey)?.Node;

    private static NodePath? _nodeNamePath;

    public static ActorCombat? Of(Node puppet) =>
        GodotObject.IsInstanceValid(puppet) ? puppet.GetNodeOrNull<ActorCombat>(_nodeNamePath ??= new(NodeName)) : null;

    internal static bool ApplyMitigatedDamage(
        ActorState state,
        string npcKey,
        Func<string, double?> readResistance,
        float amount,
        ActorIdentity? source,
        ActorDamageSpec spec,
        Action<float, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart?, bool> onHit)
    {
        var profile = ActorResistance.ProfileFor(state, npcKey, readResistance);
        var mitigated = (float)DamageResistanceCurve.MitigateChannels(DamageResistanceCurve.Split(amount, spec.Channels), profile, ActorResistance.MitigationSettings);
        return state.Damage(
            mitigated,
            source?.RefKey,
            () => onHit(mitigated, spec.Limb?.Part, spec.Limb?.AlreadyMultiplied == true),
            source?.Kind == ActorKind.Player);
    }

    public bool Damage(float amount, ActorIdentity? source, string? weapon, ActorDamageSpec spec) =>
        ActorCombatDismemberment.Damage(this, amount, source, weapon, spec);

    public void Blast(float force, Vector3 direction, bool knockdown)
    {
        if (!double.IsFinite(force) || force <= 0) return;
        if (direction.LengthSquared() <= 0) return;
        var puppet = GetParent() as Node3D;
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        if (!State.IsDead && knockdown)
        {
            State.UseKnockbackSettings(ActorCombatPuppet.Knockback());
            State.ApplyMagnitude(3);
        }
        ActorCombatPuppet.Blast(puppet, direction.Normalized(), force);
    }

    public bool Damage(float amount, ActorIdentity? source, string? weapon = null, int staggerMagnitude = 0, Vector3? hitDirection = null, bool exploded = false, float explosionForce = 0f, VatsBodyPart? struckPart = null) =>
        ActorCombatDismemberment.Damage(this, amount, source, weapon, new ActorDamageSpec { StaggerMagnitude = staggerMagnitude, HitDirection = hitDirection, Exploded = exploded, ExplosionForce = explosionForce, StruckPart = struckPart });

    public (Vector3 Direction, float Strength) PendingImpulse { get; private set; }
    internal void SetPendingImpulse((Vector3 Direction, float Strength) impulse) => PendingImpulse = impulse;
    internal void ClearPendingImpulse() => PendingImpulse = (Vector3.Zero, 0f);
    internal void NotifyHit(ActorIdentity? source, string? weapon, OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPart? part = null, float? mitigated = null, bool alreadyMultiplied = false) =>
        Hit?.Invoke(this, source, weapon, part, mitigated, alreadyMultiplied);

    public bool Kill(ActorIdentity? source, float lethalAmount, ActorDamageSpec spec) =>
        ActorCombatDismemberment.Kill(this, source, lethalAmount, spec);

    public bool Kill(ActorIdentity? source, Vector3? hitDirection = null, bool exploded = false, float explosionForce = 0f, float lethalAmount = 0f) =>
        ActorCombatDismemberment.Kill(this, source, lethalAmount, new ActorDamageSpec { HitDirection = hitDirection, Exploded = exploded, ExplosionForce = explosionForce });

    internal void PrepareDeath(ActorIdentity? source, float lethalAmount, Vector3? hitDirection = null, bool exploded = false, float explosionForce = 0f) =>
        PendingImpulse = ActorCombatDismemberment.DeathImpulse(this, lethalAmount, source, hitDirection, exploded, explosionForce);

    internal void SyncDeath(ActorIdentity? source, float lethalAmount) =>
        ActorCombatDismemberment.SyncDeath(this, source, lethalAmount);

    private Node3D? _cachedPuppet;

    public override void _Process(double delta)
    {
        if (State is null) return;
        bool hasPaired = _pairedByPuppet.Count > 0;
        if (!hasPaired && !State.Timed) return;
        var puppet = _cachedPuppet ?? GetParent() as Node3D;
        if (hasPaired && puppet is not null && GodotObject.IsInstanceValid(puppet)
            && _pairedByPuppet.TryGetValue(puppet, out var pairedSession) && pairedSession?.Locked == true)
            TickPairedSession(pairedSession, delta);
        if (!State.Timed) return;
        bool wasKnockedDown = State.KnockedDown;
        bool wasEssentialDown = State.IsEssentialDown;
        ActorCombatPuppet.TickTimed(State, delta);
        if (wasKnockedDown && !State.KnockedDown && !State.IsDead && puppet is not null && GodotObject.IsInstanceValid(puppet))
            ActorCombatPuppet.EndRagdoll(puppet);
        if (wasEssentialDown && !State.IsEssentialDown && puppet is not null && GodotObject.IsInstanceValid(puppet) && NpcCombatDriver.IsTeammate(puppet, Identity.RefKey))
            State.Heal(State.MaxHealth ?? 0f);
    }

    public override void _EnterTree()
    {
        _cachedPuppet = GetParent() as Node3D;
        if (State is null) return;
        State.Died += OnDied;
        State.WentDown += OnWentDown;
        State.HitReacted += OnHitReacted;
        State.StaggerClock.PhaseChanged += OnStaggerPhaseChanged;
    }

    public override void _ExitTree()
    {
        var exitingPuppet = _cachedPuppet ?? GetParent() as Node3D;
        _cachedPuppet = null;
        if (exitingPuppet is not null && GodotObject.IsInstanceValid(exitingPuppet))
            CancelPairedFor(exitingPuppet, "an actor left the tree");
        if (State is null) return;
        State.Died -= OnDied;
        State.WentDown -= OnWentDown;
        State.HitReacted -= OnHitReacted;
        State.StaggerClock.PhaseChanged -= OnStaggerPhaseChanged;
    }

    private void OnStaggerPhaseChanged(StaggerState previous, StaggerState next)
    {
        if (previous is not (StaggerState.KnockedDown or StaggerState.Recovering)) return;
        if (next is StaggerState.KnockedDown or StaggerState.Recovering) return;
        if (State.IsDead) return;
        if (GetParent() is Node3D puppet && GodotObject.IsInstanceValid(puppet))
            ActorCombatPuppet.EndRagdoll(puppet);
    }

    private void OnWentDown(ActorState state) => Downed?.Invoke(this);

    private void OnHitReacted(ActorState state, HitReaction reaction)
    {
        Reacted?.Invoke(this, reaction);
        var puppet = GetParent() as Node3D;
        if (puppet is null || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return;
        if (reaction == HitReaction.Staggered) NpcCombatMotion.PlayHit(puppet);
        else if (reaction == HitReaction.KnockedDown) ActorCombatPuppet.BeginRagdoll(puppet);
    }

    public static void SyncDeadState(LiveStateStore store, string? refKey, bool dead)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return;
        var key = GameLoader.TryParseKey(refKey, out var parsed) ? RecordKey.Format(parsed) : refKey;
        var existing = store.Actor(key) ?? store.Actor(refKey);
        var updated = existing is not null
            ? existing with { Dead = dead }
            : new ActorFacts(null, null, null, null, null, dead);
        store.PutActor(key, updated);
        if (key != refKey && store.Actor(refKey) is { } raw)
            store.PutActor(refKey, raw with { Dead = dead });
    }

    public void RestoreDead()
    {
        State.RestoreDead();
        SyncDeadState(EngineLiveState.Store, Identity.RefKey, true);
        if (GetParent() is { } puppet && GodotObject.IsInstanceValid(puppet))
        {
            ActorCombatPuppet.FreezeDead(puppet);
            ActorCombatPuppet.SettleDead(puppet);
        }
    }

    public static void RestoreAlive(Node3D puppet)
    {
        var combat = Of(puppet);
        if (combat is not null) SyncDeadState(EngineLiveState.Store, combat.Identity.RefKey, false);
        ActorCombatPuppet.RestoreAliveVisuals(puppet, combat?.State);
    }

    private void OnDied(ActorState state)
    {
        SyncDeadState(EngineLiveState.Store, Identity.RefKey, true);
        if (GetParent() is Node3D diedPuppet && GodotObject.IsInstanceValid(diedPuppet))
            CancelPairedFor(diedPuppet, "an actor died during the paired animation");
        var puppet = GetParent();
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        var puppetName = puppet.Name;
        ActorCombatPuppet.FreezeDead(puppet);
        Dying?.Invoke(puppet, Identity);
        GD.Print($"[Combat] {puppetName} died; stub, the clip set has no death clip, so it stops where it stands.");
        EmitSignal(SignalName.Died, state.Killer ?? "");
        Killed?.Invoke(this, state.Killer);
        if (GodotObject.IsInstanceValid(puppet))
        {
            var impulse = PendingImpulse;
            if (DeathImpulseSink is { } sink && puppet is Node3D puppet3D) sink(puppet3D, impulse.Direction, impulse.Strength);
            var ragdollImpulse = ActorCombatPuppet.RagdollService().Impulse(lethal: true, explosive: false, explosionForce: 0);
            ActorCombatPuppet.BeginRagdoll(puppet, impulse.Direction, impulse.Strength);
            if (impulse.Strength <= 0f && ragdollImpulse.Magnitude > 0 && puppet is Node3D ragdollNode) ActorRagdoll.ApplyImpulse(ragdollNode, (float)ragdollImpulse.Magnitude, ragdollNode.GlobalPosition, true);
        }
    }
}

public static class ActorCombatTarget
{
    public static IEffectTarget Of(ActorCombat combat) =>
        new ActorStateTarget(combat.State, null, () => GodotObject.IsInstanceValid(combat))
        {
            TypedDamage = (amount, type) => combat.Damage(amount, null, null, new ActorDamageSpec { Channels = type is { } channel ? [new TypedDamageChannel(channel, 1)] : null }),
        };
}

