using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Records;
using Vector3 = Godot.Vector3;
using WeaponAnimTimings = OpenCommonwealth.Services.Combat.WeaponAnimTimings;

namespace OpenCommonwealth;

internal sealed class NpcCombatMotion
{
    private const float RepathSeconds = 0.5f;
    private const float GoalMoveMeters = 1f;
    private const float CorneredSeconds = 5f;
    private const float FleeMeters = 15f;

    internal static NavCoverReservations CoverReservations { get; } = new();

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
    private string? _coverKey;
    private string? _coverActorKey;
    private float _coverThreatX;
    private float _coverThreatZ;
    private bool _coverThreatSet;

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

    internal NavCoverSettings CoverSettings { get; set; } = NavCoverSettings.Default;

    internal bool CoverAvailable(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        var self = puppet.GlobalPosition;
        return NavmeshBuilder.HasCoverNear(puppet, (float)self.X, (float)self.Z, NavCoverRules.EffectiveMaxSearchMeters(CoverSettings.MaxSearchMeters));
    }

    internal void UpdateAction(Node3D puppet, bool hit, WeaponKind weaponKind, UpperBodyLayerProfile profile)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return;
        if (_reloading) return;
        NpcWeaponClips.Ensure(puppet, _weaponKey ?? _timings?.WeaponKey);
        if (hit)
        {
            var attackAction = weaponKind is WeaponKind.Thrown or WeaponKind.Mine
                ? NpcCombatAction.Throw
                : NpcCombatAnimationMap.ActionForAttack(weaponKind == WeaponKind.Ranged);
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

    internal readonly record struct MoveThreat(ActorIdentity? Target, bool Seeing, Vector3? LastKnownPosition);

    internal readonly record struct MoveContext(
        CombatPhase Phase,
        bool Engaged,
        MoveThreat Threat,
        NavProfile? Profile,
        float Clock,
        bool SeekCover = false,
        bool CanMove = true);

    internal void Move(Node3D puppet, in MoveContext context)
    {
        if (!context.Engaged || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) { if (!context.Engaged) ReleaseCover(); return; }
        if (!context.CanMove) { Halt(puppet); return; }
        if (TryMoveCover(puppet, in context)) return;
        if (_coverKey is not null) ReleaseCover();
        ClearStalledGoal(puppet);
        if (TryMoveFlee(puppet, in context)) return;
        MovePursueSearchAttack(puppet, in context);
        Feed(puppet);
    }

    private bool TryMoveCover(Node3D puppet, in MoveContext context)
    {
        if (!context.SeekCover || context.Phase is not (CombatPhase.Pursue or CombatPhase.Attack)) return false;
        if (!HasLiveTarget(context.Threat.Target)) return false;
        if (!TryCover(puppet, context.Threat.Target!, context.Profile, context.Clock)) return false;
        Feed(puppet);
        return true;
    }

    private bool TryMoveFlee(Node3D puppet, in MoveContext context)
    {
        if (context.Phase != CombatPhase.Flee || !HasLiveTarget(context.Threat.Target)) return false;
        var threatPos = context.Threat.Target!.Node.GlobalPosition;
        if (ShouldReplanFlee(puppet, threatPos, context.Clock) && !TryFlee(puppet, threatPos, context.Profile, context.Clock))
            _noFleeUntil = context.Clock + CorneredSeconds;
        Feed(puppet);
        return true;
    }

    private bool ShouldReplanFlee(Node3D puppet, Vector3 threatPos, float clock)
    {
        var selfPos = puppet.GlobalPosition;
        return clock >= _repathAt && CombatSteeringCandidates.ShouldReplanFlee(
            _goalSet,
            _goalIsFlee,
            (float)selfPos.X,
            (float)selfPos.Z,
            (float)_goal.X,
            (float)_goal.Z,
            (float)threatPos.X,
            (float)threatPos.Z,
            GoalMoveMeters);
    }

    private void MovePursueSearchAttack(Node3D puppet, in MoveContext context)
    {
        var goal = PursueSearchGoal(puppet, in context);
        if (goal is { } to && ShouldRepath(to, context.Clock))
            Go(puppet, to, context.Profile, context.Clock, isFlee: false);
    }

    private Vector3? PursueSearchGoal(Node3D puppet, in MoveContext context)
    {
        var threat = context.Threat;
        if (context.Phase == CombatPhase.Pursue)
        {
            if (threat.Seeing && HasLiveTarget(threat.Target))
                return threat.Target!.Node.GlobalPosition;
            return threat.LastKnownPosition;
        }
        if (context.Phase == CombatPhase.Search) return threat.LastKnownPosition;
        if (context.Phase == CombatPhase.Attack && HasLiveTarget(threat.Target))
        {
            Halt(puppet);
            FaceTarget(puppet, threat.Target!.Node.GlobalPosition);
        }
        return null;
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

    private bool ShouldRepath(Vector3 to, float clock) =>
        clock >= _repathAt && (!_goalSet || _goalIsFlee || _goal.DistanceTo(to) > GoalMoveMeters);

    private static void HoldWeaponPose(Node3D puppet, string? clip) =>
        puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.HoldUpperBody(clip);

    internal static void PlayHit(Node3D puppet)
    {
        // Constraint: callers report every hit; only the hit that staggered may play, since the clip moves the actor.
        if (GodotObject.IsInstanceValid(puppet) && ActorCombat.Of(puppet)?.State.StaggerClock.TakeFlinch() == true)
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
        {
            NpcWeaponClips.Ensure(puppet, _weaponKey ?? _timings?.WeaponKey);
            HoldWeaponPose(puppet, NpcWeaponClips.ReadyPose);
            NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Draw, profile);
        }
        else if (wasEngaged && next == CombatPhase.Idle)
        {
            HoldWeaponPose(puppet, null);
            if (!NpcAnimation.PlayCombatAction(puppet, NpcCombatAction.Sheathe, profile))
                NpcAnimation.StopCombatAction(puppet);
        }
        if (next == CombatPhase.Flee && previous != CombatPhase.Flee)
        {
            ReleaseCover();
            _repathAt = 0f;
            Halt(puppet);
        }
        if (next == CombatPhase.Idle) ReleaseCover();
        if (next != CombatPhase.Idle || !wasEngaged) return;
        _rangedShotsSinceReload = 0;
        _pendingReload = false;
        _reloading = false;
        _reloadPuppet = null;
        _reloadElapsed = 0f;
        Halt(puppet);
        Feed(puppet);
    }

    private bool TryCover(Node3D puppet, ActorIdentity target, NavProfile? profile, float clock)
    {
        var self = puppet.GlobalPosition;
        var threat = target.Node.GlobalPosition;
        float threatX = (float)threat.X, threatZ = (float)threat.Z;
        bool threatMoved = !_coverThreatSet || (threatX - _coverThreatX) * (threatX - _coverThreatX) + (threatZ - _coverThreatZ) * (threatZ - _coverThreatZ) >= 4f;
        if (!threatMoved && _coverKey is not null) { Feed(puppet); return true; }
        if (threatMoved && clock < _repathAt && _goalSet) { Feed(puppet); return true; }
        var query = new NavCoverQuery(
            new NavCoverPoint((float)self.X, (float)self.Y, (float)self.Z),
            new NavCoverThreat(threatX, threatZ),
            CoverSettings);
        var covers = CoversNear(puppet, query.Settings.MaxSearchMeters);
        if (covers.Count == 0) return false;
        string actorKey = ActorKeyOf(puppet);
        var best = NavCoverRules.Best(covers, query, c => CoverReservations.IsReservedByOther(actorKey, c));
        if (best is not { } cover) return false;
        if (!CoverReservations.TryReserve(actorKey, cover)) return false;
        var (sx, sy, sz) = cover.StandPosition(threatX, threatZ, query.Settings.StandOffMeters);
        if (!Go(puppet, new Vector3(sx, sy, sz), profile, clock, isFlee: false)) { CoverReservations.Release(actorKey); return false; }
        _coverActorKey = actorKey;
        _coverKey = NavCoverReservations.Key(cover);
        _coverThreatX = threatX; _coverThreatZ = threatZ; _coverThreatSet = true;
        return true;
    }

    private static List<NavCoverNode> CoversNear(Node3D puppet, float radiusMeters)
    {
        float radius = NavCoverRules.EffectiveMaxSearchMeters(radiusMeters);
        var self = puppet.GlobalPosition;
        return NavmeshBuilder.CoversNear(puppet, (float)self.X, (float)self.Z, radius);
    }

    private static string ActorKeyOf(Node3D puppet)
    {
        foreach (var meta in new[] { "fo4_form_key", "fo4_base_form_key" })
            if (puppet.HasMeta(meta) && puppet.GetMeta(meta).AsString() is { Length: > 0 } key) return key;
        return puppet.GetPath().ToString();
    }

    private void ReleaseCover()
    {
        if (_coverKey is null) return;
        if (_coverActorKey is not null) CoverReservations.Release(_coverActorKey);
        _coverKey = null;
        _coverActorKey = null;
        _coverThreatSet = false;
    }

    internal void ReleaseAll() => ReleaseCover();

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
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree() || puppet.GetWorld3D() is not { } world || !NavMapState.IsMapReady(world.NavigationMap))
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
