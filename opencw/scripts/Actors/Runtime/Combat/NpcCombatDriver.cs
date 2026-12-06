using System;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class NpcCombatDriver : Node
{
    public const string NodeName = "NpcCombatDriver";
    private const float RepathSeconds = 0.5f;
    private const float GoalMoveMeters = 1f;
    // Constraint: UNVERIFIED placeholder, see CodeNotes:Garden Engine/notes/i5-combat-chain.md.
    private const float CorneredSeconds = 5f;
    public const string EnabledSetting = "garden/npc/combat_enabled";
    // Constraint: UNVERIFIED placeholder, see CodeNotes:Garden Engine/notes/i5-combat-chain.md.
    private const float FleeMeters = 15f;

    [Signal] public delegate void PhaseChangedEventHandler(string phase, string targetRefKey);

    public NpcCombatBrain Brain { get; private set; } = null!;
    public ActorIdentity Actor { get; private set; } = null!;
    public NavProfile? Profile { get; private set; }

    private Node3D _puppet = null!;
    private ActorCombat _combat = null!;
    private ActorDetection _detection = null!;
    private ActorPerception _perception = null!;
    private float _clock;
    private float _repathAt;
    private bool _goalSet;
    private float _noFleeUntil;
    private Vector3 _goal;
    private WeaponKind _weaponKind = WeaponKind.Other;
    private int _rangedShotsSinceReload;
    private bool _pendingReload;
    private const int RangedShotsPerReload = 6;

    // Requires: main thread; PackageRunner reads this each tick and yields the puppet's one NavWalker while engaged.
    public static bool Controls(Node? puppet) =>
        puppet != null && GodotObject.IsInstanceValid(puppet) && puppet.GetNodeOrNull<NpcCombatDriver>(NodeName) is { } driver && driver.Brain.Engaged;

    public static NpcCombatDriver? Attach(Node3D puppet, ActorIdentity actor, NavProfile? profile = null)
    {
        if (!ProjectSettings.GetSetting(EnabledSetting, true).AsBool()) return null;
        if (puppet.GetNodeOrNull<NpcCombatDriver>(NodeName) is { } existing) return existing;
        if (ActorCombat.Of(puppet) is not { } combat || puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is not { } detection
            || puppet.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName) is not { } perception) return null;
        var (tunables, weaponKind) = ReadCombatSetup(actor);
        var driver = new NpcCombatDriver { Name = NodeName, Actor = actor, Profile = profile, Brain = new NpcCombatBrain(tunables), _weaponKind = weaponKind, _combat = combat, _detection = detection, _perception = perception };
        puppet.AddChild(driver);
        return driver;
    }

    internal static CombatTunables ReadTunables(ActorIdentity actor) => ReadCombatSetup(actor).Tunables;

    internal static (CombatTunables Tunables, WeaponKind WeaponKind) ReadCombatSetup(ActorIdentity actor) =>
        NpcCombatRuntimePort.Current.ReadCombatSetup(actor.RefKey, actor.NpcKey, PlayerLevelSource.Current);

    public override void _EnterTree()
    {
        _puppet = GetParent<Node3D>();
        Brain.PhaseChanged += OnPhaseChanged;
        ActorCombat.Hit += OnActorHit;
    }

    public override void _ExitTree()
    {
        Brain.PhaseChanged -= OnPhaseChanged;
        ActorCombat.Hit -= OnActorHit;
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        _clock += dt;
        if (!ActorDetection.IsActive(_combat, _puppet) || !NpcCrowdBudget.IsActive(_puppet))
        {
            if (Brain.Phase != CombatPhase.Idle) Brain.Reset();
            return;
        }
        if ((Brain.Phase != CombatPhase.Idle || _detection.Target is not null) && SceneBound())
        {
            if (Brain.Phase != CombatPhase.Idle) Brain.Reset();
            return;
        }
        var target = _detection.Target is { } key ? ActorRegistry.Find(key) : null;
        if (target is not null && (!GodotObject.IsInstanceValid(target.Node) || !target.Node.IsInsideTree() || IsDown(target))) target = null;
        bool hostile = target is not null && (_detection.Relations ?? ActorRelations.Source).Between(Actor, target) == ActorRelation.Enemy;
        var state = _combat.State;
        float? fraction = state.Health is { } health && state.MaxHealth is { } max && max > 0f ? health / max : null;
        float distance = target is null ? float.PositiveInfinity : (float)_puppet.GlobalPosition.DistanceTo(target.Node.GlobalPosition);
        var sense = new CombatSense(target?.RefKey, hostile, _perception.Seeing, _perception.IsAlert, distance, fraction, _clock >= _noFleeUntil);
        IEffectTarget? victim = null;
        Func<float, bool>? strike = null;
        if (distance <= Brain.Tunables.AttackRange && target is not null)
        {
            victim = VictimOf(target);
            if (target.Kind != ActorKind.Player && ActorCombat.Of(target.Node) is { } victimCombat)
                strike = amount => victimCombat.Damage(amount, Actor);
        }
        var step = Brain.Step(dt, sense, victim, strike);
        if (step.Hit)
        {
            var attackAction = NpcCombatAnimationMap.ActionForAttack(_weaponKind == WeaponKind.Ranged);
            if (!NpcAnimation.PlayCombatAction(_puppet, attackAction))
                NpcAnimation.PlayCombatAction(_puppet, NpcCombatAction.Attack);
            if (_weaponKind == WeaponKind.Ranged && ++_rangedShotsSinceReload >= RangedShotsPerReload)
            {
                _rangedShotsSinceReload = 0;
                _pendingReload = true;
            }
        }
        else if (_pendingReload && _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { UpperBodyActive: true })
        {
            _pendingReload = false;
            NpcAnimation.PlayCombatAction(_puppet, NpcCombatAction.Reload);
        }
        Move(target);
    }

    private static bool IsDown(ActorIdentity target) =>
        target.Kind == ActorKind.Player ? (PlayerHealth.Current is { } vitals && vitals.Health <= 0) : ActorDetection.IsDead(target);

    private bool SceneBound() => NpcCombatRuntimePort.Current.IsSceneBound(this, Actor.RefKey);

    private IEffectTarget? VictimOf(ActorIdentity? target) => target switch
    {
        null => null,
        { Kind: ActorKind.Player } => PlayerHealth.Target,
        _ => ActorCombat.Of(target.Node) is { } combat ? ActorCombatTarget.Of(combat) : null,
    };

    private void Move(ActorIdentity? target)
    {
        if (!Brain.Engaged) return;
        if (_goalSet && !(_puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true }) && _puppet.GlobalPosition.DistanceTo(_goal) > NavService.ReachTolerance) _goalSet = false;
        Vector3? goal = null;
        switch (Brain.Phase)
        {
            case CombatPhase.Pursue:
                goal = _perception.Seeing && target is not null ? target.Node.GlobalPosition : _perception.LastKnownPosition;
                break;
            case CombatPhase.Search:
                goal = _perception.LastKnownPosition;
                break;
            case CombatPhase.Flee when target is not null:
                var away = _puppet.GlobalPosition - target.Node.GlobalPosition;
                away.Y = 0f;
                if (away.LengthSquared() > 0.0001f) goal = _puppet.GlobalPosition + away.Normalized() * FleeMeters;
                break;
            case CombatPhase.Attack when target is not null:
                Halt();
                Face(target.Node.GlobalPosition);
                break;
        }
        if (goal is { } to && _clock >= _repathAt && (!_goalSet || _goal.DistanceTo(to) > GoalMoveMeters))
        {
            if (!Go(to) && Brain.Phase == CombatPhase.Flee) _noFleeUntil = _clock + CorneredSeconds;
        }
        Feed();
    }

    private bool Go(Vector3 goal)
    {
        _repathAt = _clock + RepathSeconds;
        var snapped = NavigationServer3D.MapGetClosestPoint(_puppet.GetWorld3D().NavigationMap, goal);
        if (snapped.DistanceTo(goal) > PackageAnchorResolver.DefaultMaxSnapMeters) return false;
        var speed = _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.RunSpeed ?? NavWalker.DefaultSpeed;
        if (NavService.WalkTo(_puppet, snapped, speed, Profile, PathOwner.Combat) == null) return false;
        _goal = goal;
        _goalSet = true;
        return true;
    }

    private void Face(Vector3 at)
    {
        var flat = at - _puppet.GlobalPosition;
        flat.Y = 0f;
        if (flat.LengthSquared() > 0.0001f) _puppet.LookAt(_puppet.GlobalPosition + flat, Vector3.Up);
    }

    private void Halt()
    {
        _goalSet = false;
        if (_puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true } walker) walker.Stop();
    }

    private void Feed()
    {
        if (_puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return;
        locomotion.SetVelocity(_puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true } walker ? new Vector3(walker.Speed, 0f, 0f) : Vector3.Zero);
    }

    private void OnActorHit(ActorCombat combat, ActorIdentity? source, string? weapon)
    {
        if (combat != _combat || _combat.State.IsDead || !GodotObject.IsInstanceValid(_puppet)) return;
        NpcAnimation.PlayCombatAction(_puppet, NpcCombatAction.HitReact);
    }

    private void OnPhaseChanged(CombatPhase previous, CombatPhase next)
    {
        EmitSignal(SignalName.PhaseChanged, next.ToString(), Brain.Target ?? "");
        if (NpcCombatAnimationMap.ActionForPhaseTransition(NpcCombatBrain.IsEngaged(previous), NpcCombatBrain.IsEngaged(next)) is { } drawAction)
            NpcAnimation.PlayCombatAction(_puppet, drawAction);
        if (next != CombatPhase.Idle || !NpcCombatBrain.IsEngaged(previous)) return;
        _rangedShotsSinceReload = 0;
        _pendingReload = false;
        NpcAnimation.StopCombatAction(_puppet);
        _detection.ClearAggro();
        Halt();
        Feed();
    }
}
