using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Vats;
using ArmorMitigation = OpenCommonwealth.Services.Combat.ArmorMitigation;
using Vector3 = Godot.Vector3;
using WorldScale = OpenCommonwealth.Services.WorldScale;

namespace OpenCommonwealth;

public partial class ActorCombat : Node
{
    public const string NodeName = "ActorCombat";

    [Signal] public delegate void DiedEventHandler(string killerRefKey);

    internal static event Action<Node, ActorIdentity>? Dying;
    public static event Action<ActorCombat, string?>? Killed;
    public static event Action<ActorCombat>? Downed;
    public static event Action<ActorCombat, HitReaction>? Reacted;
    public static event Action<ActorCombat, ActorIdentity?, string?>? Hit;
    internal static Func<string, double?>? ResistanceReader { get; set; }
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
        if (victimIdentity is null || attackerIdentity is null) return null;
        if (string.Equals(victimIdentity.RefKey, attackerIdentity.RefKey, StringComparison.OrdinalIgnoreCase)) return null;
        if (!double.IsFinite(rawDamage) || rawDamage <= 0) return null;
        var victimState = ActorCombat.Of(victimIdentity.Node)?.State;
        if (victimState?.IsDead == true || victimState?.Protection == ActorProtection.Invulnerable) return null;
        if (!PairedDamageSizing.TrySize(victimIdentity, attackerIdentity, victimState, rawDamage, out var fraction, out var canDie, out var wouldKillDamage)) return null;
        if (attackerSneaking && sneakingMultiplier == 1)
        {
            var sourced = PairedRuntime.SettingsForCurrent();
            if (sourced.SneakMultiplierValue > 1) sneakingMultiplier = sourced.SneakMultiplierValue;
        }
        var damageWouldKill = victimState is not null
            ? victimState.Health is { } h && h - (float)Math.Min(wouldKillDamage, float.MaxValue) <= 0f && canDie
            : victimIdentity.Kind == ActorKind.Player && PlayerHealth.Current is { } pv && pv.Health - wouldKillDamage <= 0 && canDie;
        var kind = attackerSneaking && double.IsFinite(sneakingMultiplier) && sneakingMultiplier > 1
            ? PairedTriggerKind.StealthStrike
            : PairedTriggerKind.LethalMelee;
        if (kind == PairedTriggerKind.StealthStrike && !attackerSneaking) return null;
        if (kind == PairedTriggerKind.LethalMelee && (!weaponIsMelee || !damageWouldKill)) return null;
        var pending = kind == PairedTriggerKind.StealthStrike
            ? rawDamage * (double.IsFinite(sneakingMultiplier) && sneakingMultiplier > 0 ? sneakingMultiplier : 1)
            : rawDamage;
        var request = new PairedRequest(
            kind,
            attackerIdentity.RefKey,
            victimIdentity.RefKey,
            WeaponIsMelee: weaponIsMelee,
            AttackerSneaking: attackerSneaking,
            DamageWouldKill: damageWouldKill,
            VictimCanDie: canDie,
            VictimHealthFraction: fraction,
            ExplicitIdleKey: null,
            PendingDamage: pending);
        return TryBeginPairedKillmove(attackerIdentity, victimIdentity, request, null);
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
            var resistance = victimState.ResistanceProven ? victimState.Resistance : (ResistanceReader?.Invoke(victimIdentity.NpcKey) ?? 0);
            wouldKillDamage = ArmorMitigation.Mitigate(rawDamage, resistance);
            canDie = victimState.Protection == ActorProtection.None
                || (victimState.Protection == ActorProtection.Protected && attackerIdentity.Kind == ActorKind.Player);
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

    public static ActorCombat? Of(Node puppet) =>
        GodotObject.IsInstanceValid(puppet) ? puppet.GetNodeOrNull<ActorCombat>(NodeName) : null;

    public bool Damage(float amount, ActorIdentity? source, string? weapon, ActorDamageSpec spec) =>
        ActorCombatDismemberment.Damage(this, amount, source, weapon, spec);

    public bool Damage(float amount, ActorIdentity? source, string? weapon = null, int staggerMagnitude = 0, Vector3? hitDirection = null, bool exploded = false, float explosionForce = 0f, VatsBodyPart? struckPart = null) =>
        ActorCombatDismemberment.Damage(this, amount, source, weapon, new ActorDamageSpec { StaggerMagnitude = staggerMagnitude, HitDirection = hitDirection, Exploded = exploded, ExplosionForce = explosionForce, StruckPart = struckPart });

    public (Vector3 Direction, float Strength) PendingImpulse { get; private set; }
    internal void SetPendingImpulse((Vector3 Direction, float Strength) impulse) => PendingImpulse = impulse;
    internal void ClearPendingImpulse() => PendingImpulse = (Vector3.Zero, 0f);
    internal void NotifyHit(ActorIdentity? source, string? weapon) => Hit?.Invoke(this, source, weapon);

    public bool Kill(ActorIdentity? source, float lethalAmount, ActorDamageSpec spec) =>
        ActorCombatDismemberment.Kill(this, source, lethalAmount, spec);

    public bool Kill(ActorIdentity? source, Vector3? hitDirection = null, bool exploded = false, float explosionForce = 0f, float lethalAmount = 0f) =>
        ActorCombatDismemberment.Kill(this, source, lethalAmount, new ActorDamageSpec { HitDirection = hitDirection, Exploded = exploded, ExplosionForce = explosionForce });

    internal void PrepareDeath(ActorIdentity? source, float lethalAmount, Vector3? hitDirection = null, bool exploded = false, float explosionForce = 0f) =>
        PendingImpulse = ActorCombatDismemberment.DeathImpulse(this, lethalAmount, source, hitDirection, exploded, explosionForce);

    internal void SyncDeath(ActorIdentity? source, float lethalAmount) =>
        ActorCombatDismemberment.SyncDeath(this, source, lethalAmount);

    public override void _Process(double delta)
    {
        if (State is null) return;
        if (GetParent() is Node3D pairedPuppet && GodotObject.IsInstanceValid(pairedPuppet)
            && _pairedByPuppet.TryGetValue(pairedPuppet, out var pairedSession) && pairedSession?.Locked == true)
            TickPairedSession(pairedSession, delta);
        bool wasKnockedDown = State.KnockedDown;
        ActorCombatPuppet.TickTimed(State, delta);
        if (wasKnockedDown && !State.KnockedDown && !State.IsDead && GetParent() is Node3D puppet && GodotObject.IsInstanceValid(puppet))
            ActorCombatPuppet.EndRagdoll(puppet);
    }

    public override void _EnterTree()
    {
        if (State is null) return;
        State.Died += OnDied;
        State.WentDown += OnWentDown;
        State.HitReacted += OnHitReacted;
        State.StaggerClock.PhaseChanged += OnStaggerPhaseChanged;
    }

    public override void _ExitTree()
    {
        if (GetParent() is Node3D exitingPuppet && GodotObject.IsInstanceValid(exitingPuppet))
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

    public void RestoreDead()
    {
        State.RestoreDead();
        if (GetParent() is { } puppet && GodotObject.IsInstanceValid(puppet))
        {
            ActorCombatPuppet.FreezeDead(puppet);
            ActorCombatPuppet.SettleDead(puppet);
        }
    }

    public static void RestoreAlive(Node3D puppet) =>
        ActorCombatPuppet.RestoreAliveVisuals(puppet, Of(puppet)?.State);

    private void OnDied(ActorState state)
    {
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
        new ActorStateTarget(combat.State, amount => combat.Damage(amount, null), () => GodotObject.IsInstanceValid(combat));
}

internal static class PairedRuntime
{
    private static object? _cacheFor;
    private static PairedSettings _settings = PairedSettings.Empty;
    private static IReadOnlyList<PairedIdle> _candidates = [];

    internal static PairedSettings SettingsFor(UiDataSources sources)
    {
        EnsureCache(sources);
        return _settings;
    }

    internal static IReadOnlyList<PairedIdle> CandidatesFor(UiDataSources sources)
    {
        EnsureCache(sources);
        return _candidates;
    }

    private static void EnsureCache(UiDataSources sources)
    {
        if (ReferenceEquals(_cacheFor, sources)) return;
        _cacheFor = sources;
        var reader = sources.Records;
        _settings = PairedRecordReader.Settings(reader);
        try { _candidates = PairedRecordReader.Candidates(reader); }
        catch (Exception ex) { GD.PushWarning($"[Paired] killmove idle scan failed: {ex.Message}"); _candidates = []; }
    }

    internal static IPairedConditionFacts FactsFor(ActorCombat attacker, ActorCombat victim) =>
        new LivePairedFacts(attacker, victim);

    internal static IPairedConditionFacts FactsFor(ActorIdentity attacker, ActorIdentity victim) =>
        new LivePairedFacts(attacker, victim);

    internal static bool TryPlayBoth(ActorCombat attacker, ActorCombat victim, PairedChoice choice, PairedSession session)
    {
        if (attacker is null || victim is null || choice?.AttackerIdle is null) return false;
        return TryPlayBoth(attacker.Identity, victim.Identity, choice, session);
    }

    internal static bool TryPlayBoth(ActorIdentity attacker, ActorIdentity victim, PairedChoice choice, PairedSession session)
    {
        if (attacker is null || victim is null || choice?.AttackerIdle is null) return false;
        var attackerNode = attacker.Node;
        var victimNode = victim.Node;
        if (attackerNode is null || victimNode is null || !GodotObject.IsInstanceValid(attackerNode) || !GodotObject.IsInstanceValid(victimNode)) return false;
        if (!attackerNode.IsInsideTree() || !victimNode.IsInsideTree()) return false;
        var attackerModel = ModelOfNode(attackerNode);
        var victimModel = ModelOfNode(victimNode);
        if (attackerModel is null || victimModel is null) return false;
        var attackerClip = ClipFor(choice.AttackerIdle, SkeletonOf(attackerModel));
        if (attackerClip is null) return false;
        Animation? victimClip = null;
        if (choice.VictimIdle is { } victimIdle)
        {
            victimClip = ClipFor(victimIdle, SkeletonOf(victimModel));
            if (victimClip is null) return false;
        }
        Align(attackerNode, victimNode, SettingsForCurrent());
        StopWalkers(attackerNode, victimNode);
        PlayClip(attackerNode, attackerModel, choice.AttackerIdle, attackerClip);
        if (choice.VictimIdle is { } victimSide && victimClip is not null) PlayClip(victimNode, victimModel, victimSide, victimClip);
        else if (victimClip is null && choice.VictimIdle is not null) return false;
        return true;
    }

    internal static void Begin(ActorCombat attacker, ActorCombat victim, PairedSession session) =>
        Begin(attacker.Identity, victim.Identity, session);

    internal static void Begin(ActorIdentity attacker, ActorIdentity victim, PairedSession session)
    {
        var attackerNode = attacker.Node;
        var victimNode = victim.Node;
        if (attackerNode is not null) ActorCombat._pairedByPuppet[attackerNode] = session;
        if (victimNode is not null) ActorCombat._pairedByPuppet[victimNode] = session;
        session.CompletedNow += OnSessionCompleted;
        session.CancelledNow += OnSessionCancelled;
        if (InvolvesPlayer(session)) LockPlayer();
        FreezePuppets(attackerNode, victimNode);
    }

    internal static void End(PairedSession session, bool cancelled, string? reason)
    {
        if (session is null || !session.Locked) return;
        if (cancelled) session.Cancel(reason ?? "cancelled");
        else session.CompleteNow();
        Cleanup(session);
    }

    internal static bool ClipsPlaying(Node3D attackerNode, Node3D victimNode)
    {
        return ClipActiveOn(attackerNode) || ClipActiveOn(victimNode);
    }

    private static bool ClipActiveOn(Node3D? puppet)
    {
        var model = ModelOfNode(puppet);
        return model?.GetNodeOrNull<ActorIdlePlayback>(ActorIdlePlayback.NodeName)?.Active == true;
    }

    private static void OnSessionCompleted(PairedSession session)
    {
        Cleanup(session);
        CommitDamage(session);
        GD.Print($"[Paired] {session.AttackerKey} -> {session.VictimKey}: killmove {session.Choice.AttackerIdle.Key} completed.");
    }

    private static void OnSessionCancelled(PairedSession session)
    {
        Cleanup(session);
        GD.Print($"[Paired] {session.AttackerKey} -> {session.VictimKey}: cancelled ({session.CancelReason}); no damage committed.");
    }

    private static void Cleanup(PairedSession session)
    {
        var attackerNode = ActorCombat.NodeOf(session.AttackerKey);
        var victimNode = ActorCombat.NodeOf(session.VictimKey);
        if (attackerNode is not null && ActorCombat._pairedByPuppet.TryGetValue(attackerNode, out var held) && ReferenceEquals(held, session)) ActorCombat._pairedByPuppet.Remove(attackerNode);
        if (victimNode is not null && ActorCombat._pairedByPuppet.TryGetValue(victimNode, out var heldVictim) && ReferenceEquals(heldVictim, session)) ActorCombat._pairedByPuppet.Remove(victimNode);
        StopModelIdle(attackerNode);
        StopModelIdle(victimNode);
        if (InvolvesPlayer(session)) UnlockPlayer();
        session.CompletedNow -= OnSessionCompleted;
        session.CancelledNow -= OnSessionCancelled;
    }

    private static void StopModelIdle(Node3D? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        var model = ModelOfNode(puppet);
        if (model is not null && GodotObject.IsInstanceValid(model)) ActorIdlePlayback.Stop(model);
        if (model != puppet && GodotObject.IsInstanceValid(puppet)) ActorIdlePlayback.Stop(puppet);
    }

    private static void CommitDamage(PairedSession session)
    {
        var pending = session.Choice.PendingDamage;
        if (!double.IsFinite(pending) || pending <= 0) return;
        var victimNode = ActorCombat.NodeOf(session.VictimKey);
        var attackerNode = ActorCombat.NodeOf(session.AttackerKey);
        if (victimNode is null || attackerNode is null) return;
        if (ActorCombat.Of(victimNode) is { } victimCombat)
        {
            var attackerIdentity = ActorRegistry.Find(session.AttackerKey);
            victimCombat.Damage((float)Math.Min(pending, float.MaxValue), attackerIdentity);
            return;
        }
        if (PlayerHealth.Target is { } vitals)
            vitals.Change(TrackedActorValue.Health, -pending);
    }

    private static bool InvolvesPlayer(PairedSession session) =>
        ActorRegistry.Player is { } player && (player.RefKey == session.AttackerKey || player.RefKey == session.VictimKey);

    private static Node3D? ModelOf(ActorCombat combat)
    {
        var puppet = combat.GetParent() as Node3D;
        return ModelOfNode(puppet);
    }

    private static Node3D? ModelOfNode(Node3D? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return null;
        return puppet.GetNodeOrNull<Node3D>("Body/Model") ?? puppet;
    }

    private static string SkeletonOf(Node3D model)
    {
        var puppet = model;
        while (puppet is not null && puppet.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString().Length == 0)
            puppet = puppet.GetParent() as Node3D;
        if (puppet is not null && puppet.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString() is { Length: > 0 } entry) return entry;
        var ancestor = model.GetParent() as Node3D;
        while (ancestor is not null)
        {
            if (ancestor.GetMeta(NpcPuppetMeta.SkeletonMeta, "").AsString() is { Length: > 0 } found) return found;
            ancestor = ancestor.GetParent() as Node3D;
        }
        return ActorRigAssembly.HumanSkeletonEntry;
    }

    private static Animation? ClipFor(PairedIdle idle, string skeletonEntry)
    {
        var entry = ActorIdleClip.Entry(idle.AnimationFile);
        if (entry is null) return null;
        if (NpcIdle.LoadClip(entry) is { } clip) return clip;
        if (ToolPaths.Fallout4Root() is { } install)
        {
            string dataDir = System.IO.Path.Combine(install, "Data");
            GameLoader.EnsureAssetRoots(dataDir);
            NpcIdle.Ensure([(entry, false)], skeletonEntry, dataDir, System.IO.Path.GetTempPath());
        }
        return NpcIdle.LoadClip(entry);
    }

    private static void PlayClip(Node3D puppet, Node3D model, PairedIdle idle, Animation clip)
    {
        var entry = ActorIdleClip.Entry(idle.AnimationFile) ?? string.Empty;
        ActorIdlePlayback.Play(model, entry, clip, static () => false);
        if (idle.AnimationEvent is { Length: > 0 } clipEvent)
        {
            if (puppet is PlayerController player && player.AnimationBridge is { IsUsingBehavior: true } bridge) bridge.SendEvent(clipEvent);
            var events = NpcAnimationEvents.Ensure(model);
            if (events.GetParent() is Node3D host)
            {
                if (ActorRegistry.Find(host.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString()) is { } identity)
                    ScriptRuntimeAccess.Of(host)?.AnimationEvents.Dispatch(identity.RefKey, clipEvent);
                else if (host is PlayerController) events.Raise(clipEvent);
            }
            events.EmitSignal(NpcAnimationEvents.SignalName.AnimationEvent, clipEvent);
        }
    }

    internal static PairedSettings SettingsForCurrent()
    {
        var sources = OpenCommonwealth.UI.UiRecordSources.Current();
        return sources is null ? PairedSettings.Empty : SettingsFor(sources);
    }

    private static void Align(Node3D attackerNode, Node3D victimNode, PairedSettings settings)
    {
        var separation = settings.SeparationMeters ?? Math.Max(0.3, attackerNode.GlobalPosition.DistanceTo(victimNode.GlobalPosition));
        var a = attackerNode.GlobalPosition;
        var v = victimNode.GlobalPosition;
        var result = PairedAlignment.Align(
            new System.Numerics.Vector3((float)a.X, (float)a.Y, (float)a.Z),
            new System.Numerics.Vector3((float)v.X, (float)v.Y, (float)v.Z),
            -attackerNode.GlobalRotation.Y,
            -victimNode.GlobalRotation.Y,
            separation);
        attackerNode.GlobalPosition = new Vector3(result.AttackerPosition.X, result.AttackerPosition.Y, result.AttackerPosition.Z);
        Face(attackerNode, -(float)result.AttackerYaw);
        Face(victimNode, -(float)result.VictimYaw);
    }

    private static void Face(Node3D node, float yawRadians)
    {
        var rotation = node.GlobalRotation;
        node.GlobalRotation = new Vector3(rotation.X, yawRadians, rotation.Z);
    }

    private static void StopWalkers(Node3D attackerNode, Node3D victimNode)
    {
        if (attackerNode.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } attackerWalker) attackerWalker.Stop();
        if (victimNode.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } victimWalker) victimWalker.Stop();
    }

    private static void FreezePuppets(Node3D? attackerNode, Node3D? victimNode)
    {
        Freeze(attackerNode);
        Freeze(victimNode);
    }

    private static void Freeze(Node3D? puppet)
    {
        if (puppet is null || !GodotObject.IsInstanceValid(puppet)) return;
        if (puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } walker) walker.Stop();
        NpcAnimation.StopCombatAction(puppet);
        if (puppet is PlayerController player)
        {
            player.CombatCoordinatorStopFireLoop();
            if (player.Weapons is { } weapons) weapons.Sheathe();
        }
    }

    private static void LockPlayer()
    {
        var locks = OpenCommonwealth.Services.Interaction.PlayerControlLock.Current;
        locks.Disable("PairedKillmove", OpenCommonwealth.Services.Interaction.PlayerControlMask.AllControls);
        if (ActorRegistry.Player?.Node is { } playerNode)
            foreach (var rig in playerNode.FindChildren("*", "CameraRig", true, false).OfType<CameraRig>())
                rig.EnterDialogue(playerNode);
    }

    private static void UnlockPlayer()
    {
        var locks = OpenCommonwealth.Services.Interaction.PlayerControlLock.Current;
        locks.Enable("PairedKillmove", OpenCommonwealth.Services.Interaction.PlayerControlMask.AllControls);
        if (ActorRegistry.Player?.Node is Node3D playerNode)
            foreach (var rig in playerNode.FindChildren("*", "CameraRig", true, false).OfType<CameraRig>()) rig.ExitTransient();
    }

    private sealed class LivePairedFacts(ActorIdentity attacker, ActorIdentity victim) : IPairedConditionFacts
    {
        internal LivePairedFacts(ActorCombat attackerCombat, ActorCombat victimCombat) : this(attackerCombat.Identity, victimCombat.Identity) { }
        public double? Level(PairedRole role) => ActorOf(role) is { } actor ? LevelOf(actor) : null;

        public bool? HasKeyword(PairedRole role, string keywordKey)
        {
            if (ActorOf(role) is not { } actor) return null;
            if (!GameLoader.TryParseKey(keywordKey, out var keyword)) return null;
            if (actor.Kind == ActorKind.Npc && GameLoader.TryParseKey(actor.NpcKey, out var npcKey))
            {
                try
                {
                    return PlayRecordAccess.TryReadRecords<bool?>(records =>
                    {
                        if (records.Winner(npcKey) is not { } npcRecord) return null;
                        var keywords = new HashSet<Radicle.Interop.FormKey>(records.Keywords(npcRecord));
                        if (records.Environment.PlacedReference(npcRecord).Base is { } basis && records.Winner(basis) is { } baseRecord)
                            keywords.UnionWith(records.Keywords(baseRecord));
                        return keywords.Contains(keyword);
                    }, out var found, _ => { }) ? found : null;
                }
                catch { return null; }
            }
            if (actor.Kind == ActorKind.Player)
            {
                try { return RadicleFormLookup.Keywords(actor.RefKey)?.Contains(keywordKey) ?? null; }
                catch { return null; }
            }
            return null;
        }

        public bool? IsForm(PairedRole role, string formKey)
        {
            if (ActorOf(role) is not { } actor || string.IsNullOrWhiteSpace(formKey)) return null;
            return string.Equals(actor.NpcKey, formKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(actor.RefKey, formKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(actor.BaseKey, formKey, StringComparison.OrdinalIgnoreCase);
        }

        public bool? IsRace(PairedRole role, string raceKey)
        {
            if (ActorOf(role) is not { } actor || string.IsNullOrWhiteSpace(raceKey)) return null;
            if (actor.Kind == ActorKind.Player) return null;
            if (!GameLoader.TryParseKey(actor.NpcKey, out var npcKey)) return null;
            try
            {
                return PlayRecordAccess.TryReadRecords<bool?>(records =>
                {
                    var race = RadicleNpcRecords.For(records).FactsOf(npcKey).Race;
                    return race is { } raceForm ? string.Equals(RecordKey.Format(raceForm), raceKey, StringComparison.OrdinalIgnoreCase) : null;
                }, out var found, _ => { }) ? found : null;
            }
            catch { return null; }
        }

        public double? Global(string globalKey)
        {
            if (string.IsNullOrWhiteSpace(globalKey)) return null;
            try { return RadicleFormLookup.GlobalValue(globalKey); }
            catch { return null; }
        }

        public int? Sex(PairedRole role)
        {
            if (ActorOf(role) is not { } actor) return null;
            try { return SexOf(actor); }
            catch { return null; }
        }

        private static int? SexOf(ActorIdentity actor)
        {
            if (actor.Kind == ActorKind.Player)
            {
                var readPlayer = PlayRecordAccess.TryReadRecords(records => RadiclePackageSource.LivePlayerSex(records.Environment), out var playerSex, _ => { });
                return readPlayer ? playerSex : null;
            }
            if (actor.Kind != ActorKind.Npc || !GameLoader.TryParseKey(actor.NpcKey, out var npcKey)) return null;
            var readNpc = PlayRecordAccess.TryReadRecords(records => NpcSexOf(records, npcKey), out var sex, _ => { });
            return readNpc ? sex : null;
        }

        private static int? NpcSexOf(RecordSource records, Radicle.Interop.FormKey npcKey)
        {
            if (records.Winner(npcKey) is not { } record || records.Info(record).Signature != "NPC_") return null;
            return records.Environment.NpcVisual(record, 1, 0).Female ? 1 : 0;
        }

        private ActorIdentity? ActorOf(PairedRole role)
        {
            if (role == PairedRole.Target) return victim;
            if (role == PairedRole.Reference) return ActorRegistry.Player;
            return attacker;
        }

        private static double? LevelOf(ActorIdentity actor)
        {
            if (actor.Kind == ActorKind.Player) return PlayerLevelSource.Current;
            return ActorCombat.Of(actor.Node)?.State.ResolvedLevel;
        }
    }
}


