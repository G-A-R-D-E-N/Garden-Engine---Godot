using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed class PairedKillMoveHost : IDisposable
{
    private readonly PairedKillMoveSession _session = new();
    private readonly Dictionary<string, Node3D> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hitAwaiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(NpcAnimationEvents Events, string RefKey)> _eventModels = new();
    private PairedIdleFactsSource? _source;
    private object? _sourceFor;
    private int _sourceSession = int.MinValue;
    private ActorIdentity? _attackerIdentity;
    private string? _weaponKey;
    private bool _disposed;

    public PairedKillMoveSession Session => _session;
    public bool Active => _session.Active;

    public PairedKillMoveHost()
    {
        _session.DamageDue += OnDamageDue;
        _session.Ended += OnEnded;
    }

    public bool Locks(string attackerKey, string victimKey) => _session.Locks(attackerKey, victimKey);

    public bool TryStartForStrike(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, double damage) =>
        TryStartForStrike(attacker, victim, attackerNode, damage, null);

    public bool TryStartForStrike(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, double damage, string? weaponKey)
    {
        if (_disposed || !GodotObject.IsInstanceValid(attackerNode) || !GodotObject.IsInstanceValid(victim.Node)) return false;
        if (!attackerNode.IsInsideTree() || !victim.Node.IsInsideTree()) return false;
        if (!KillMovePlacementGate.IsPairedReady(PlacementOf(attackerNode, victim.Node))) return false;
        var source = Source();
        if (source is null) return false;
        var settings = source.ReadSettings();
        if (!settings.Live) return false;
        var victimHealth = HealthFractionOf(victim);
        if (victimHealth is not { } fraction || !double.IsFinite(fraction) || fraction > settings.HealthFractionCap) return false;
        var roll = Random.Shared.Next(1000);
        if (settings.ChancePerThousandValue <= 0 || roll >= settings.ChancePerThousandValue) return false;
        var attackerFacts = FactsOf(attacker, source);
        var victimFacts = FactsOf(victim, source);
        var attackerIdle = FirstPairedIdle(source, attackerFacts, victimFacts);
        var victimIdle = PairedVictimIdle(source, attackerFacts, victimFacts, attackerIdle);
        if (attackerIdle is null || victimIdle is null) return false;
        var decision = KillMoveGate.Decide(settings, true, victimHealth, roll, attackerIdle, victimIdle);
        if (decision != KillMoveDecision.Ready) return false;
        var plan = KillMovePlan.Create(attackerFacts.RefKey, victimFacts.RefKey, attackerIdle, victimIdle, damage);
        return TryBegin(plan, attackerNode, victim.Node, attacker, weaponKey);
    }

    public bool TryBegin(KillMovePlan plan, Node3D attackerNode, Node3D victimNode) =>
        TryBegin(plan, attackerNode, victimNode, null, null);

    public bool TryBegin(KillMovePlan plan, Node3D attackerNode, Node3D victimNode, ActorIdentity? attackerIdentity, string? weaponKey)
    {
        if (!GodotObject.IsInstanceValid(attackerNode) || !GodotObject.IsInstanceValid(victimNode)) return false;
        if (!attackerNode.IsInsideTree() || !victimNode.IsInsideTree()) return false;
        if (!_session.TryBegin(plan)) return false;
        _attackerIdentity = attackerIdentity;
        _weaponKey = weaponKey;
        _nodes[plan.AttackerKey] = attackerNode;
        _nodes[plan.VictimKey] = victimNode;
        _hitAwaiting.Clear();
        HookEvents(plan.AttackerKey, attackerNode);
        HookEvents(plan.VictimKey, victimNode);
        Align(attackerNode, victimNode);
        HaltWalker(attackerNode);
        HaltWalker(victimNode);
        PlayIdle(attackerNode, plan.AttackerKey, plan.AttackerIdle);
        PlayIdle(victimNode, plan.VictimKey, plan.VictimIdle);
        GD.Print($"[KillMove] paired start {plan.AttackerKey} -> {plan.VictimKey} attackerIdle={plan.AttackerIdle.IdleKey} victimIdle={plan.VictimIdle.IdleKey} damage={plan.Damage} duration={plan.DurationSeconds}");
        return true;
    }

    public void Tick(double deltaSeconds)
    {
        if (_disposed || !_session.Active) return;
        if (!_session.DamageDelivered && (Dead(_session.VictimKey) || Missing(_session.VictimKey) || Dead(_session.AttackerKey) || Missing(_session.AttackerKey)))
        {
            _session.Interrupt("participant down before hit frame");
            return;
        }
        if (_session.Locks(_session.AttackerKey, _session.VictimKey) && _session.AttackerKey is { } attacker && _session.VictimKey is { } victim
            && _nodes.GetValueOrDefault(attacker) is { } aNode && _nodes.GetValueOrDefault(victim) is { } vNode
            && GodotObject.IsInstanceValid(aNode) && GodotObject.IsInstanceValid(vNode))
            Align(aNode, vNode, soft: true);
        _session.Advance(deltaSeconds, hitFrame: _hitAwaiting.Count > 0);
        _hitAwaiting.Clear();
    }

    public void NotifyAnimationEvent(string refKey, string eventName)
    {
        if (!_session.Active || string.IsNullOrWhiteSpace(eventName)) return;
        if (!string.Equals(eventName.Trim(), "hitFrame", StringComparison.OrdinalIgnoreCase)) return;
        _hitAwaiting.Add(refKey ?? string.Empty);
    }

    public bool Interrupt(string reason)
    {
        if (!_session.Active) return false;
        return _session.Interrupt(reason);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session.Active) _session.Interrupt("host disposed");
        _session.DamageDue -= OnDamageDue;
        _session.Ended -= OnEnded;
        CleanupPlayback();
    }

    private void OnDamageDue(PairedKillMoveSession session)
    {
        if (session.VictimKey is not { } victimKey) return;
        var attacker = session.AttackerKey;
        if (IsPlayerKey(victimKey))
        {
            if (PlayerHealth.Target is { } target) target.Change(VitalsEffects.HealthValue, -session.Damage);
            GD.Print($"[KillMove] hit frame lethal damage {session.Damage} on player victim {victimKey} from {attacker}; source=paired-session");
            return;
        }
        var victimIdentity = ActorRegistry.Find(victimKey);
        if (victimIdentity is null || !GodotObject.IsInstanceValid(victimIdentity.Node)) return;
        if (ActorCombat.Of(victimIdentity.Node) is not { } combat) return;
        var attackerIdentity = _attackerIdentity
            ?? (attacker is null ? null : IsPlayerKey(attacker) ? ActorRegistry.Player : ActorRegistry.Find(attacker));
        var weapon = _weaponKey
            ?? (attacker is not null && _nodes.TryGetValue(attacker, out var aNode) ? WeaponOf(aNode) : null);
        combat.Damage((float)Math.Min(session.Damage, float.MaxValue), attackerIdentity, weapon);
        GD.Print($"[KillMove] hit frame lethal damage {session.Damage} on victim {victimKey} from {attacker}; source=paired-session");
    }

    private static bool IsPlayerKey(string refKey) =>
        string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase) || string.Equals(refKey, ActorRegistry.PlayerKey, StringComparison.OrdinalIgnoreCase);

    private static KillMovePlacement PlacementOf(Node3D attacker, Node3D victim)
    {
        var toVictim = victim.GlobalPosition - attacker.GlobalPosition;
        toVictim.Y = 0f;
        var distance = (double)toVictim.Length();
        if (distance <= 0.0001 || !double.IsFinite(distance)) return new KillMovePlacement(distance, 0, 0);
        var forward = toVictim.Normalized();
        var attackerForward = -attacker.GlobalTransform.Basis.Z;
        attackerForward.Y = 0f;
        var victimForward = -victim.GlobalTransform.Basis.Z;
        victimForward.Y = 0f;
        return new KillMovePlacement(distance, CosOf(attackerForward, forward), CosOf(victimForward, -forward));
    }

    private static double CosOf(Vector3 a, Vector3 b)
    {
        if (a.LengthSquared() < 0.0001f || b.LengthSquared() < 0.0001f) return 0;
        return a.Normalized().Dot(b.Normalized());
    }

    private PairedIdleFactsSource? Source()
    {
        var sources = UiRecordSources.Current();
        if (sources is null) return null;
        if (_source is not null && ReferenceEquals(_sourceFor, sources) && _sourceSession == Services.GameLoader.SessionId) return _source;
        _source = new PairedIdleFactsSource(sources.Records, message => GD.PushWarning(message));
        _sourceFor = sources;
        _sourceSession = Services.GameLoader.SessionId;
        return _source;
    }

    private static PairActorFacts FactsOf(ActorIdentity identity, PairedIdleFactsSource source)
    {
        var health = HealthFractionOf(identity);
        var level = identity.Kind == ActorKind.Player ? (double?)PlayerLevelSource.Current : LevelOf(identity);
        var keywords = identity.Kind == ActorKind.Player ? PlayerKeywords() : NpcKeywords(identity);
        return new PairActorFacts(identity.RefKey, identity.BaseKey, level, health, keywords, GlobalValueOf);
    }

    private static double? HealthFractionOf(ActorIdentity identity)
    {
        if (identity.Kind == ActorKind.Player)
        {
            if (PlayerHealth.Current is not { } vitals || vitals.MaxHealth <= 0) return null;
            return vitals.Health / vitals.MaxHealth;
        }
        if (ActorCombat.Of(identity.Node) is { } combat && combat.State.Health is { } health && combat.State.MaxHealth is { } max && max > 0f)
            return health / max;
        return null;
    }

    private static double? LevelOf(ActorIdentity identity)
    {
        if (ActorCombat.Of(identity.Node) is { } combat) return combat.State.ResolvedLevel;
        return null;
    }

    private static IReadOnlyList<string> PlayerKeywords() => RadicleFormLookup.Keywords(PlayerIdentity.PlayerRefKey)?.ToList() ?? [];

    private static IReadOnlyList<string> NpcKeywords(ActorIdentity identity) => RadicleFormLookup.Keywords(identity.RefKey)?.ToList() ?? [];

    private static double? GlobalValueOf(string globalKey) =>
        GlobalVariables.Current.Get(globalKey) ?? RadicleFormLookup.GlobalValue(globalKey);

    private static PairedIdleFacts? FirstPairedIdle(PairedIdleFactsSource source, PairActorFacts attacker, PairActorFacts victim)
    {
        foreach (var idleKey in source.PairedIdleWinners())
        {
            var facts = source.Read(idleKey, attacker, victim);
            if (facts is { IsPaired: true, ConditionsPass: true, HasPlayableSignal: true }) return facts;
        }
        return null;
    }

    private static PairedIdleFacts? PairedVictimIdle(PairedIdleFactsSource source, PairActorFacts attacker, PairActorFacts victim, PairedIdleFacts? attackerFacts)
    {
        if (attackerFacts is null) return null;
        if (attackerFacts.RelatedIdleKey is { } related) return RelatedVictimIdle(source, attacker, victim, related);
        foreach (var idleKey in source.PairedIdleWinners())
        {
            if (string.Equals(idleKey, attackerFacts.IdleKey, StringComparison.OrdinalIgnoreCase)) continue;
            var facts = source.Read(idleKey, victim, attacker);
            if (facts is { IsPaired: true, ConditionsPass: true, HasPlayableSignal: true }) return facts;
        }
        return null;
    }

    private static PairedIdleFacts? RelatedVictimIdle(PairedIdleFactsSource source, PairActorFacts attacker, PairActorFacts victim, string related)
    {
        var facts = source.Read(related, victim, attacker);
        return facts is { IsPaired: true, ConditionsPass: true, HasPlayableSignal: true } ? facts : null;
    }

    private void HookEvents(string refKey, Node3D node)
    {
        var model = ModelOf(node, refKey);
        if (!GodotObject.IsInstanceValid(model)) return;
        var events = NpcAnimationEvents.Ensure(model);
        events.AnimationEvent += OnModelAnimationEvent;
        _eventModels.Add((events, refKey));
    }

    private void OnModelAnimationEvent(string eventName)
    {
        if (_session.AttackerKey is { } attacker) NotifyAnimationEvent(attacker, eventName);
        if (_session.VictimKey is { } victim) NotifyAnimationEvent(victim, eventName);
    }

    private static Node3D ModelOf(Node3D node, string refKey)
    {
        if (IsPlayerKey(refKey) && node is PlayerController)
            return node.GetNodeOrNull<Node3D>("Body/Model") ?? node;
        return node;
    }

    private void UnhookEvents()
    {
        foreach (var (events, _) in _eventModels)
        {
            if (GodotObject.IsInstanceValid(events)) events.AnimationEvent -= OnModelAnimationEvent;
        }
        _eventModels.Clear();
    }

    private void OnEnded(PairedKillMoveSession session, KillMoveEndKind kind)
    {
        GD.Print($"[KillMove] paired {kind} attacker={session.AttackerKey} victim={session.VictimKey} delivered={session.DamageDelivered} reason={session.EndReason}");
        CleanupPlayback();
    }

    private void CleanupPlayback()
    {
        foreach (var pair in _nodes)
        {
            if (GodotObject.IsInstanceValid(pair.Value) && pair.Value.IsInsideTree())
                ActorIdlePlayback.Stop(pair.Value);
        }
        UnhookEvents();
        _nodes.Clear();
        _hitAwaiting.Clear();
        _attackerIdentity = null;
        _weaponKey = null;
    }

    private static void PlayIdle(Node3D node, string refKey, PairedIdleFacts idle)
    {
        if (idle is null) return;
        var hostNode = node;
        var ok = PapyrusActorIdleHost.PlayActorIdle(hostNode, PapyrusSessionHost.IsPlayerReference, refKey, idle.IdleKey);
        if (!ok) GD.PushWarning($"[KillMove] paired idle {idle.IdleKey} on {refKey}: playback refused; session continues to hit-frame timeout.");
    }

    private static void Align(Node3D attacker, Node3D victim, bool soft = false)
    {
        if (!GodotObject.IsInstanceValid(attacker) || !GodotObject.IsInstanceValid(victim)) return;
        if (!attacker.IsInsideTree() || !victim.IsInsideTree()) return;
        var flat = victim.GlobalPosition - attacker.GlobalPosition;
        flat.Y = 0f;
        if (flat.LengthSquared() < 0.0001f) return;
        var forward = flat.Normalized();
        if (!soft) attacker.GlobalPosition = victim.GlobalPosition - forward * 1.1f;
        attacker.LookAt(attacker.GlobalPosition + forward, Vector3.Up);
        victim.LookAt(victim.GlobalPosition - forward, Vector3.Up);
    }

    private static void HaltWalker(Node3D node)
    {
        if (node.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true } walker) walker.Stop();
    }

    private static string? WeaponOf(Node3D attacker)
    {
        if (attacker.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) is { } driver)
            return driver.WeaponKeyForKillMove;
        return null;
    }

    private bool Dead(string? refKey)
    {
        if (string.IsNullOrEmpty(refKey)) return false;
        if (refKey == PlayerIdentity.PlayerRefKey || string.Equals(refKey, ActorRegistry.PlayerKey, StringComparison.OrdinalIgnoreCase))
            return PlayerHealth.Current is { } vitals && vitals.Health <= 0;
        var identity = ActorRegistry.Find(refKey);
        if (identity is null) return false;
        if (!GodotObject.IsInstanceValid(identity.Node)) return true;
        if (ActorCombat.Of(identity.Node) is { } combat) return combat.State.IsDead;
        return !NpcPuppetMeta.IsAlive(identity.Node);
    }

    private bool Missing(string? refKey)
    {
        if (string.IsNullOrEmpty(refKey)) return true;
        if (_nodes.TryGetValue(refKey, out var node)) return !GodotObject.IsInstanceValid(node) || !node.IsInsideTree();
        return ActorRegistry.Find(refKey) is null;
    }
}
