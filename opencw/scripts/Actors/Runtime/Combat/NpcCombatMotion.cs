using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;
using WeaponAnimTimings = OpenCommonwealth.Services.Combat.WeaponAnimTimings;

namespace OpenCommonwealth;

internal readonly record struct NpcCombatMoveRequest(
    Node3D Puppet,
    CombatPhase Phase,
    ActorIdentity? Target,
    bool Seeing,
    Vector3? LastKnownPosition,
    NavProfile? Profile,
    float Clock)
{
    internal bool Engaged => NpcCombatBrain.IsEngaged(Phase);
}

internal sealed class NpcCombatMotion
{
    private const float RepathSeconds = 0.5f;
    private const float GoalMoveMeters = 1f;
    private const float CorneredSeconds = 5f;
    private const float FleeMeters = 15f;

    private float _repathAt;
    private bool _goalSet;
    private bool _goalIsFlee;
    private float _noFleeUntil;
    private Vector3 _goal;
    private int _rangedShotsSinceReload;
    private int _rangedCapacity;
    private float _reloadSeconds;
    private bool _pendingReload;
    private bool _reloading;
    private float _reloadElapsed;
    private WeaponAnimTimings? _timings;
    private Node3D? _reloadPuppet;
    private string? _weaponKey;

    internal void SetWeaponTimings(WeaponAnimTimings? timings)
    {
        _timings = timings;
        _weaponKey = timings?.WeaponKey;
        _rangedCapacity = timings is { IsRanged: true, Weapon.Capacity: > 0 } t ? t.Weapon.Capacity : 0;
        _reloadSeconds = timings is { } tw ? (float)tw.ReloadSeconds : 0f;
        _rangedShotsSinceReload = 0;
        _pendingReload = false;
        _reloading = false;
        _reloadElapsed = 0f;
    }

    internal bool IsReloading => _reloading;

    internal void TickReload(Node3D puppet, float dt)
    {
        if (_reloading) _reloadPuppet = puppet;
        TickReload(dt);
    }

    internal void TickReload(float dt)
    {
        if (!_reloading || dt <= 0f) return;
        _reloadElapsed += dt;
        if (_timings is { } t && t.MagInSeconds is { } mag && _reloadElapsed >= (float)mag && _reloadElapsed - dt < (float)mag)
            PlayReloadSound();
        if (_timings is { } boltTimings && boltTimings.BoltSeconds is { } bolt && _reloadElapsed >= (float)bolt && _reloadElapsed - dt < (float)bolt)
            PlayReloadSound();
        if (_reloadSeconds <= 0f || _reloadElapsed >= _reloadSeconds)
        {
            _reloading = false;
            _reloadPuppet = null;
            _rangedShotsSinceReload = 0;
        }
    }

    private void PlayReloadSound()
    {
        if (_reloadPuppet is { } puppet && GodotObject.IsInstanceValid(puppet))
            CombatSounds.PlayReload(puppet, _weaponKey ?? _timings?.WeaponKey);
    }

    internal bool CanFlee(float clock) => clock >= _noFleeUntil;

    internal void UpdateAction(Node3D puppet, bool hit, WeaponKind weaponKind, UpperBodyLayerProfile profile)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (_reloading) return;
        if (hit)
        {
            var attackAction = NpcCombatAnimationMap.ActionForAttack(weaponKind == WeaponKind.Ranged);
            if (!NpcAnimation.PlayCombatAction(puppet, attackAction, profile))
                NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Attack, profile);
            int capacity = _rangedCapacity > 0 ? _rangedCapacity : _timings?.Weapon.Capacity ?? 0;
            if (weaponKind == WeaponKind.Ranged && capacity > 0 && ++_rangedShotsSinceReload >= capacity)
            {
                _rangedShotsSinceReload = 0;
                _pendingReload = true;
            }
        }
        else if (_pendingReload && puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { UpperBodyActive: true })
        {
            _pendingReload = false;
            _reloading = true;
            _reloadElapsed = 0f;
            _reloadPuppet = puppet;
            if (!NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Reload, profile))
                NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Attack, profile);
        }
    }

    internal void Move(in NpcCombatMoveRequest request)
    {
        var puppet = request.Puppet;
        var phase = request.Phase;
        var target = request.Target;
        var clock = request.Clock;
        if (!request.Engaged || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return;
        ClearStalledGoal(puppet);
        if (phase == CombatPhase.Flee && HasLiveTarget(target))
        {
            StepFlee(puppet, target!.Node.GlobalPosition, request.Profile, clock);
            Feed(puppet);
            return;
        }
        var goal = ResolveGoal(puppet, phase, target, request.Seeing, request.LastKnownPosition);
        if (goal is { } to && ShouldRepath(to, clock))
            Go(puppet, to, request.Profile, clock, isFlee: false);
        Feed(puppet);
    }

    private static bool HasLiveTarget(ActorIdentity? target) =>
        target is not null && GodotObject.IsInstanceValid(target.Node) && target.Node.IsInsideTree();

    private void ClearStalledGoal(Node3D puppet)
    {
        if (!_goalSet) return;
        if (puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true }) return;
        if (puppet.GlobalPosition.DistanceTo(_goal) <= NavService.ReachTolerance) return;
        _goalSet = false;
        _goalIsFlee = false;
    }

    private void StepFlee(Node3D puppet, Vector3 threatPos, NavProfile? profile, float clock)
    {
        if (clock < _repathAt) return;
        var selfPos = puppet.GlobalPosition;
        if (!CombatSteeringCandidates.ShouldReplanFlee(
            _goalSet,
            _goalIsFlee,
            (float)selfPos.X,
            (float)selfPos.Z,
            (float)_goal.X,
            (float)_goal.Z,
            (float)threatPos.X,
            (float)threatPos.Z,
            GoalMoveMeters))
            return;
        if (!TryFlee(puppet, threatPos, profile, clock))
            _noFleeUntil = clock + CorneredSeconds;
    }

    private Vector3? ResolveGoal(Node3D puppet, CombatPhase phase, ActorIdentity? target, bool seeing, Vector3? lastKnownPosition)
    {
        if (phase == CombatPhase.Pursue)
            return seeing && HasLiveTarget(target) ? target!.Node.GlobalPosition : lastKnownPosition;
        if (phase == CombatPhase.Search)
            return lastKnownPosition;
        if (phase == CombatPhase.Attack && HasLiveTarget(target))
        {
            Halt(puppet);
            FaceTarget(puppet, target!.Node.GlobalPosition);
        }
        return null;
    }

    private bool ShouldRepath(Vector3 to, float clock) =>
        clock >= _repathAt && (!_goalSet || _goalIsFlee || _goal.DistanceTo(to) > GoalMoveMeters);

    internal static void PlayHit(Node3D puppet)
    {
        if (GodotObject.IsInstanceValid(puppet))
            NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.HitReact);
    }

    internal void Halt(Node3D puppet)
    {
        HaltMovement(puppet);
        Feed(puppet);
    }

    private void HaltMovement(Node3D puppet)
    {
        _goalSet = false;
        _goalIsFlee = false;
        if (GodotObject.IsInstanceValid(puppet) && puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true } walker) walker.Stop();
    }

    internal void OnPhaseChanged(Node3D puppet, CombatPhase previous, CombatPhase next, UpperBodyLayerProfile profile)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        bool wasEngaged = NpcCombatBrain.IsEngaged(previous);
        bool isEngaged = NpcCombatBrain.IsEngaged(next);
        if (!wasEngaged && isEngaged)
            NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Draw, profile);
        else if (wasEngaged && next == CombatPhase.Idle)
        {
            if (!NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Sheathe, profile))
                NpcAnimation.StopCombatAction(puppet);
        }
        if (next == CombatPhase.Flee && previous != CombatPhase.Flee)
        {
            _repathAt = 0f;
            Halt(puppet);
        }
        if (next != CombatPhase.Idle || !wasEngaged) return;
        _rangedShotsSinceReload = 0;
        _pendingReload = false;
        _reloading = false;
        _reloadPuppet = null;
        _reloadElapsed = 0f;
        Halt(puppet);
        Feed(puppet);
    }

    private bool TryFlee(Node3D puppet, Vector3 threatPosition, NavProfile? profile, float clock)
    {
        var self = puppet.GlobalPosition;
        Span<(float X, float Y, float Z)> candidates = stackalloc (float, float, float)[CombatSteeringCandidates.MaxFleeCandidates];
        int count = CombatSteeringCandidates.BuildFleeCandidates(
            (float)self.X, (float)self.Y, (float)self.Z,
            (float)threatPosition.X, (float)threatPosition.Z,
            FleeMeters,
            candidates);
        for (int i = 0; i < count; i++)
        {
            var c = candidates[i];
            if (Go(puppet, new Vector3(c.X, c.Y, c.Z), profile, clock, isFlee: true)) return true;
        }
        _repathAt = clock + RepathSeconds;
        return false;
    }

    private bool Go(Node3D puppet, Vector3 goal, NavProfile? profile, float clock, bool isFlee)
    {
        _repathAt = clock + RepathSeconds;
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree() || puppet.GetWorld3D() is not { } world || !world.NavigationMap.IsValid)
            return false;
        var snapped = NavigationServer3D.MapGetClosestPoint(world.NavigationMap, goal);
        if (snapped.DistanceTo(goal) > PackageAnchorResolver.DefaultMaxSnapMeters) return false;
        if (!CombatSteeringCandidates.IsSnapOnFloor((float)goal.Y, (float)snapped.Y)) return false;
        var speed = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.RunSpeed ?? NavWalker.DefaultSpeed;
        if (NavService.WalkTo(puppet, snapped, speed, profile, PathOwner.Combat) == null) return false;
        _goal = goal;
        _goalSet = true;
        _goalIsFlee = isFlee;
        return true;
    }

    private static void FaceTarget(Node3D puppet, Vector3 at)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return;
        var flat = at - puppet.GlobalPosition;
        flat.Y = 0f;
        if (flat.LengthSquared() > 0.0001f) puppet.LookAt(puppet.GlobalPosition + flat, Vector3.Up);
    }

    private static void Feed(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is not { } locomotion) return;
        locomotion.SetVelocity(puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true } walker ? new Vector3(walker.Speed, 0f, 0f) : Vector3.Zero);
    }
}
