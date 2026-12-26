using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth;

internal sealed class PairedKillMoveHost : IDisposable
{
    private const string BusyMeta = "kill_move";
    private const int IdleFramesBeforeSelfTick = 12;

    public static bool Reserved(Node3D node) => node.HasMeta(BusyMeta);
    public static event Action<Node3D, Node3D, bool>? KillMoveCameraRequested;
    public static event Action? KillMoveCameraEnded;
    public static float DefaultKillMoveChance { get; set; } = 0.35f;
    public static bool LastEnemyOnly { get; set; }

    private readonly PairedKillMoveSession _session = new();
    private readonly Dictionary<string, Node3D> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _killAwaiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<NpcAnimationEvents> _eventModels = new();
    private ActorIdentity? _attackerIdentity;
    private string? _weaponKey;
    private ActorDamageSpec _spec;
    private bool _fromBehind;
    private readonly List<Node> _held = [];
    private Vector3? _playerAnchor;
    private SceneTree? _tree;
    private int _idleFrames;
    private bool _disposed;

    public PairedKillMoveSession Session => _session;
    public bool Active => _session.Active;

    public PairedKillMoveHost()
    {
        _session.DamageDue += OnDamageDue;
        _session.Ended += OnEnded;
    }

    public bool Locks(string attackerKey, string victimKey) => _session.Locks(attackerKey, victimKey);

    public bool TryStartForStrike(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, double damage, string? weaponKey, ActorDamageSpec spec)
    {
        if (!WouldKill(attacker, victim, damage, weaponKey, spec)) return false;
        if (!PassesKillMoveGate(attacker, victim)) return false;
        return TryStartPairedCore(attacker, victim, attackerNode, damage, weaponKey, spec, lethal: true);
    }

    public bool TryStartNonLethalPaired(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, double damage, string? weaponKey, ActorDamageSpec spec) =>
        TryStartPairedCore(attacker, victim, attackerNode, Math.Max(0.0, damage), weaponKey, spec, lethal: false);

    public static bool ShouldTriggerKillMove(bool isLastEnemy, float chanceSetting, double roll01, bool lastEnemyOnly)
    {
        if (lastEnemyOnly && !isLastEnemy) return false;
        float chance = float.IsFinite(chanceSetting) ? Math.Clamp(chanceSetting, 0f, 1f) : 0f;
        if (isLastEnemy && chance > 0f) return true;
        return roll01 < chance;
    }

    private static bool PassesKillMoveGate(ActorIdentity attacker, ActorIdentity victim)
    {
        bool playerInvolved = attacker.Kind == ActorKind.Player || victim.Kind == ActorKind.Player;
        if (!playerInvolved) return true;
        bool lastEnemy = true;
        foreach (var candidate in ActorRegistry.Npcs())
        {
            if (candidate.RefKey == victim.RefKey) continue;
            if (ActorCombat.Of(candidate.Node) is { State.IsDead: false } && candidate.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Engaged == true)
            {
                lastEnemy = false;
                break;
            }
        }
        float chance = DefaultKillMoveChance;
        if (PlayRecordAccess.TryReadRecords(
            records => Services.Ui.Records.GmstSettings.Float(new Services.Ui.Records.RadicleRecordReader(records), "fKillMoveRandom", DefaultKillMoveChance),
            out var configured))
            chance = configured;
        return ShouldTriggerKillMove(lastEnemy, chance, Random.Shared.NextDouble(), LastEnemyOnly);
    }

    private static bool HasClearance(Node3D attackerNode, Node3D victimNode)
    {
        var world = attackerNode.GetWorld3D();
        if (world is null || world.DirectSpaceState is not { } space) return true;
        var from = attackerNode.GlobalPosition + Vector3.Up * 0.9f;
        var to = victimNode.GlobalPosition + Vector3.Up * 0.9f;
        using var query = PhysicsRayQueryParameters3D.Create(from, to);
        query.CollideWithAreas = false;
        var exclude = new Godot.Collections.Array<Rid>();
        if (attackerNode is CollisionObject3D ac) exclude.Add(ac.GetRid());
        if (victimNode is CollisionObject3D vc) exclude.Add(vc.GetRid());
        query.Exclude = exclude;
        var hit = space.IntersectRay(query);
        if (hit.Count == 0) return true;
        if (hit.TryGetValue("collider", out var colVar) && colVar.AsGodotObject() is Node col)
            return ReferenceEquals(col, victimNode) || victimNode.IsAncestorOf(col) || ReferenceEquals(col, attackerNode) || attackerNode.IsAncestorOf(col);
        return false;
    }

    private bool TryStartPairedCore(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, double damage, string? weaponKey, ActorDamageSpec spec, bool lethal)
    {
        if (_disposed || _session.Active || !InTree(attackerNode) || !InTree(victim.Node) || Busy(attackerNode) || Busy(victim.Node)) return false;
        if (attackerNode.GlobalPosition.DistanceTo(victim.Node.GlobalPosition) > KillMovePlacement.MaxDistanceMeters) return false;
        if (!HasClearance(attackerNode, victim.Node)) return false;
        if (KillMoveRecordFacts.Shared.PickPaired(attacker, victim, attackerNode, weaponKey, lethal) is not { } pick) return false;
        var attackerModel = PairedRuntime.ModelOfNode(attackerNode);
        var victimModel = PairedRuntime.ModelOfNode(victim.Node);
        if (attackerModel is null || victimModel is null) return false;
        var plan = KillMovePlan.Create(
            attacker.RefKey, victim.RefKey, FactsOf(pick, pick.AttackerEntry), FactsOf(pick, pick.VictimEntry), damage, Math.Max(pick.AttackerClip.Length, pick.VictimClip.Length), lethal);
        if (!_session.TryBegin(plan)) return false;
        _attackerIdentity = attacker;
        _weaponKey = weaponKey;
        _spec = spec;
        _fromBehind = pick.FromBehind;
        _nodes[plan.AttackerKey] = attackerNode;
        _nodes[plan.VictimKey] = victim.Node;
        attackerNode.SetMeta(BusyMeta, true);
        victim.Node.SetMeta(BusyMeta, true);
        _killAwaiting.Clear();
        Align(attackerNode, victim.Node, _fromBehind);
        HaltWalker(attackerNode);
        HaltWalker(victim.Node);
        CombatFireLoop.StopOn(victim.Node);
        Hold(victim.Node.GetNodeOrNull(NpcCombatDriver.NodeName));
        Hold(victim.Node.GetNodeOrNull(PackageRunner.NodeName));
        _idleFrames = 0;
        _tree = attackerNode.GetTree();
        _tree.PhysicsFrame += OnPhysicsFrame;
        _playerAnchor = attacker.Kind == ActorKind.Player ? attackerNode.GlobalPosition : null;
        HoldPlayer(attackerNode);
        HookEvents(victimModel);
        ActorIdlePlayback.Play(attackerModel, pick.AttackerEntry, pick.AttackerClip, static () => false);
        ActorIdlePlayback.Play(victimModel, pick.VictimEntry, pick.VictimClip, static () => false);
        if (attacker.Kind == ActorKind.Player || victim.Kind == ActorKind.Player)
            KillMoveCameraRequested?.Invoke(attackerNode, victim.Node, lethal);
        GD.Print($"[KillMove] paired start lethal={lethal} {plan.AttackerKey} -> {plan.VictimKey} idle={pick.Idle.Key} event={pick.Idle.Event} clips={pick.AttackerEntry} + {pick.VictimEntry}");
        return true;
    }

    private static bool InTree(Node3D node) => GodotObject.IsInstanceValid(node) && node.IsInsideTree();

    private static bool Busy(Node3D node) => Reserved(node) || ActorCombat.IsPairedLocked(node);

    private void Hold(Node? node)
    {
        if (node is null) return;
        node.ProcessMode = Node.ProcessModeEnum.Disabled;
        _held.Add(node);
    }

    private void HoldPlayer(Node3D attacker)
    {
        if (_playerAnchor is null) return;
        Callable.From(() => { if (_playerAnchor is { } anchor && InTree(attacker)) attacker.GlobalPosition = anchor; }).CallDeferred();
    }

    private static PairedIdleFacts FactsOf(KillMovePick pick, string entry) =>
        new(pick.Idle.Key, entry, pick.Idle.Event, true, null, null, true);

    private static bool WouldKill(ActorIdentity attacker, ActorIdentity victim, double damage, string? weaponKey, ActorDamageSpec spec)
    {
        if (ActorCombat.Of(victim.Node)?.State is not { IsDead: false, Health: { } health } state) return false;
        if (!CanDie(state, attacker)) return false;
        if (attacker.Kind == ActorKind.Player) damage = SurvivalDamage.Dealt(damage);
        if (spec.HitPartType is { } part) damage = ActorHealth.RagdollService().EffectiveDamage(victim.NpcKey, part, (float)damage);
        var profile = ActorResistance.ProfileFor(state, victim.NpcKey, ActorCombat.ResistanceReader ?? (_ => null));
        var channels = DamageResistanceCurve.Split(damage, spec.Channels ?? Services.WeaponRecords.ChannelsOf(weaponKey));
        return health - DamageResistanceCurve.MitigateChannels(channels, profile, ActorResistance.MitigationSettings) <= 0;
    }

    internal static bool CanDie(ActorState state, ActorIdentity? attacker) =>
        state.EffectiveProtection == ActorProtection.None
        || (state.EffectiveProtection == ActorProtection.Protected && attacker?.Kind == ActorKind.Player);

    public void Tick(double deltaSeconds)
    {
        _idleFrames = 0;
        Advance(deltaSeconds);
    }

    private void OnPhysicsFrame()
    {
        if (_tree is { Paused: false } tree && ++_idleFrames > IdleFramesBeforeSelfTick)
            Advance(tree.Root.GetPhysicsProcessDeltaTime());
    }

    private void Advance(double deltaSeconds)
    {
        if (_disposed || !_session.Active) return;
        if (!_session.DamageDelivered && (Dead(_session.VictimKey) || Missing(_session.VictimKey) || AttackerDown(_session.AttackerKey)))
        {
            _session.Interrupt("participant down before hit frame");
            return;
        }
        if (_session.Locks(_session.AttackerKey, _session.VictimKey) && _session.AttackerKey is { } attacker && _session.VictimKey is { } victim
            && _nodes.GetValueOrDefault(attacker) is { } aNode && _nodes.GetValueOrDefault(victim) is { } vNode
            && GodotObject.IsInstanceValid(aNode) && GodotObject.IsInstanceValid(vNode))
        {
            HaltWalker(aNode);
            HaltWalker(vNode);
            Align(aNode, vNode, _fromBehind, soft: true);
            HoldPlayer(aNode);
        }
        _session.Advance(deltaSeconds, hitFrame: _killAwaiting.Count > 0);
        _killAwaiting.Clear();
    }

    public void NotifyAnimationEvent(string refKey, string eventName)
    {
        if (!_session.Active || string.IsNullOrWhiteSpace(eventName)) return;
        if (!string.Equals(eventName.Trim(), "KillActor", StringComparison.OrdinalIgnoreCase)) return;
        _killAwaiting.Add(refKey ?? string.Empty);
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
        if (session.VictimKey is not { } victimKey || Missing(victimKey) || Dead(victimKey)) return;
        var attacker = session.AttackerKey;
        if (IsPlayerKey(victimKey))
        {
            if (PlayerHealth.Target is PlayerVitalsTarget target) target.Change(TrackedActorValue.Health, -session.Damage, DamageSource.Melee);
            GD.Print($"[KillMove] lethal damage {session.Damage} on player victim {victimKey} from {attacker}; source=paired-session");
            return;
        }
        var victimNode = _nodes[victimKey];
        if (ActorCombat.Of(victimNode) is not { } combat) return;
        var attackerIdentity = _attackerIdentity
            ?? (attacker is null ? null : IsPlayerKey(attacker) ? ActorRegistry.Player : ActorRegistry.Find(attacker));
        var weapon = _weaponKey
            ?? (attacker is not null && _nodes.TryGetValue(attacker, out var aNode) && GodotObject.IsInstanceValid(aNode) ? WeaponOf(aNode) : null);
        combat.Damage((float)Math.Min(session.Damage, float.MaxValue), attackerIdentity, weapon, _spec);
        if (PairedRuntime.ModelOfNode(victimNode) is { } model) ActorIdlePlayback.Stop(model);
        GD.Print($"[KillMove] strike damage {session.Damage} on victim {victimKey} from {attacker}; source=paired-session");
    }

    private static bool IsPlayerKey(string refKey) =>
        string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase) || string.Equals(refKey, ActorRegistry.PlayerKey, StringComparison.OrdinalIgnoreCase);

    private void HookEvents(Node3D model)
    {
        var events = NpcAnimationEvents.Ensure(model);
        events.ClipEvent += OnModelAnimationEvent;
        _eventModels.Add(events);
    }

    private void OnModelAnimationEvent(string eventName)
    {
        if (_session.VictimKey is { } victim) NotifyAnimationEvent(victim, eventName);
    }

    private void UnhookEvents()
    {
        foreach (var events in _eventModels)
        {
            if (GodotObject.IsInstanceValid(events)) events.ClipEvent -= OnModelAnimationEvent;
        }
        _eventModels.Clear();
    }

    private void OnEnded(PairedKillMoveSession session, KillMoveEndKind kind)
    {
        GD.Print($"[KillMove] paired {kind} attacker={session.AttackerKey} victim={session.VictimKey} delivered={session.DamageDelivered} reason={session.EndReason}");
        if (!_disposed && !session.DamageDelivered && !AttackerDown(session.AttackerKey)) OnDamageDue(session);
        CleanupPlayback();
    }

    private void CleanupPlayback()
    {
        foreach (var pair in _nodes)
        {
            if (!GodotObject.IsInstanceValid(pair.Value)) continue;
            pair.Value.RemoveMeta(BusyMeta);
            if (pair.Value.IsInsideTree() && PairedRuntime.ModelOfNode(pair.Value) is { } model) ActorIdlePlayback.Stop(model);
        }
        UnhookEvents();
        if (_tree is not null && GodotObject.IsInstanceValid(_tree)) _tree.PhysicsFrame -= OnPhysicsFrame;
        _tree = null;
        foreach (var held in _held)
            if (GodotObject.IsInstanceValid(held)) held.ProcessMode = Node.ProcessModeEnum.Inherit;
        _held.Clear();
        _playerAnchor = null;
        _nodes.Clear();
        _killAwaiting.Clear();
        _attackerIdentity = null;
        _weaponKey = null;
        KillMoveCameraEnded?.Invoke();
    }

    private static void Align(Node3D attacker, Node3D victim, bool fromBehind, bool soft = false)
    {
        if (!InTree(attacker) || !InTree(victim)) return;
        var flat = victim.GlobalPosition - attacker.GlobalPosition;
        flat.Y = 0f;
        if (flat.LengthSquared() < 0.0001f) return;
        var forward = flat.Normalized();
        if (!soft) attacker.GlobalPosition = victim.GlobalPosition - forward * 1.1f;
        attacker.LookAt(attacker.GlobalPosition + forward, Vector3.Up);
        victim.LookAt(victim.GlobalPosition + (fromBehind ? forward : -forward), Vector3.Up);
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

    private bool AttackerDown(string? refKey) => Dead(refKey) || Missing(refKey);

    private bool Dead(string? refKey)
    {
        if (string.IsNullOrEmpty(refKey)) return false;
        if (IsPlayerKey(refKey)) return PlayerHealth.Current is { } vitals && vitals.Health <= 0;
        if (!_nodes.TryGetValue(refKey, out var node)) return false;
        if (!GodotObject.IsInstanceValid(node)) return true;
        if (ActorCombat.Of(node) is { } combat) return combat.State.IsDead;
        return !NpcPuppetMeta.IsAlive(node);
    }

    private bool Missing(string? refKey) =>
        string.IsNullOrEmpty(refKey) || !_nodes.TryGetValue(refKey, out var node) || !InTree(node)
        || ActorRegistry.HiddenByDisable(node);
}
