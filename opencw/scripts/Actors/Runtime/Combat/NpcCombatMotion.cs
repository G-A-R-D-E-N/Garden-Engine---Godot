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
    private float _coverRetryAt;
    private Vector3 _goal;
    private int _rangedShotsSinceReload;
    private int _rangedCapacity;
    private float _reloadSeconds;
    private bool _pendingReload;
    private bool _reloading;
    private bool _engaged;
    private float _reloadElapsed;
    private WeaponAnimTimings? _timings;
    private Node3D? _reloadPuppet;
    private string? _weaponKey;
    private string? _coverKey;
    private string? _coverActorKey;
    private float _coverThreatX;
    private float _coverThreatZ;
    private bool _coverThreatSet;
    private Vector3 _coverStandPos;
    private bool _coverStandPosSet;
    private Vector3 _dangerPos;
    private bool _dangerPosSet;
    private float _appliedTacticSpeedScale = 1f;

    internal bool InCover { get; private set; }
    internal bool Crouching { get; private set; }
    internal bool CorneredCowering { get; private set; }
    internal CombatTacticDecision LastTactic { get; private set; }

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
        if (!hit && !_pendingReload && !_engaged) return;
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
        bool CanMove = true,
        bool Ranged = false,
        float AttackRange = 2f,
        bool Suppressed = false,
        bool FriendlyBlockingLane = false,
        float LaneStrafeX = 0f,
        float LaneStrafeZ = 0f,
        bool IncomingExplosive = false,
        bool LegCrippled = false,
        int ActorSeed = 0);

    internal void Move(Node3D puppet, in MoveContext context)
    {
        if (!context.Engaged || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree())
        {
            if (!context.Engaged)
            {
                ReleaseCover();
                SetCrouching(puppet, false);
            }
            return;
        }
        if (!context.CanMove) { Halt(puppet); return; }
        if (context.IncomingExplosive)
        {
            if (_coverKey is not null) ReleaseCover();
            SetCrouching(puppet, false);
            Feed(puppet);
            return;
        }
        _dangerPosSet = false;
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
        if (!TryCover(puppet, context.Threat.Target!, in context)) return false;
        Feed(puppet);
        return true;
    }

    internal bool TryMoveFromDanger(Node3D puppet, Vector3 dangerPosition, float blastRadiusMeters, NavProfile? profile, float clock)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()) return false;
        bool sameDanger = _dangerPosSet && _dangerPos.DistanceSquaredTo(dangerPosition) < GoalMoveMeters * GoalMoveMeters;
        bool activeEscape = _goalIsFlee && _goalSet && puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true };
        if (activeEscape && sameDanger && clock < _repathAt)
        {
            CorneredCowering = false;
            SetCrouching(puppet, false);
            Feed(puppet);
            return true;
        }
        _dangerPos = dangerPosition;
        _dangerPosSet = true;
        var away = puppet.GlobalPosition - dangerPosition;
        away.Y = 0f;
        var dir = away.LengthSquared() > 1e-4f ? away.Normalized() : -puppet.GlobalBasis.Z;
        float fleeDist = Math.Max(FleeMeters * 0.6f, blastRadiusMeters + CombatExplosivesAi.DangerPaddingMeters + 4f);
        var goal = puppet.GlobalPosition + dir * fleeDist;
        if (Go(puppet, goal, profile, clock, isFlee: true))
        {
            CorneredCowering = false;
            SetCrouching(puppet, false);
            Feed(puppet);
            return true;
        }
        return TryFlee(puppet, dangerPosition, profile, clock);
    }

    private bool TryMoveFlee(Node3D puppet, in MoveContext context)
    {
        if (context.Phase != CombatPhase.Flee || !HasLiveTarget(context.Threat.Target))
        {
            if (context.Clock >= _noFleeUntil)
                CorneredCowering = false;
            if (!CorneredCowering)
                return false;
            LastTactic = new CombatTacticDecision(CombatTacticKind.Cower, 0f, 0f, Crouch: true, HoldFire: true, BlindFire: false, SpeedScale: 0f);
            SetCrouching(puppet, true);
            HaltMovement(puppet);
            if (HasLiveTarget(context.Threat.Target))
                FaceTarget(puppet, context.Threat.Target!.Node.GlobalPosition);
            Feed(puppet);
            return true;
        }
        var threatPos = context.Threat.Target!.Node.GlobalPosition;
        if (ShouldReplanFlee(puppet, threatPos, context.Clock) && !TryFlee(puppet, threatPos, context.Profile, context.Clock))
        {
            // When cornered with no escape route, cower and hold fire until escape succeeds or combat ends.
            CorneredCowering = true;
            _noFleeUntil = context.Clock + CorneredSeconds;
            LastTactic = new CombatTacticDecision(CombatTacticKind.Cower, 0f, 0f, Crouch: true, HoldFire: true, BlindFire: false, SpeedScale: 0f);
            SetCrouching(puppet, true);
            HaltMovement(puppet);
            FaceTarget(puppet, threatPos);
        }
        else if (_goalIsFlee)
        {
            CorneredCowering = false;
            SetCrouching(puppet, false);
        }
        else if (CorneredCowering)
        {
            LastTactic = new CombatTacticDecision(CombatTacticKind.Cower, 0f, 0f, Crouch: true, HoldFire: true, BlindFire: false, SpeedScale: 0f);
            SetCrouching(puppet, true);
        }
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
        float tacticScale = context.Phase == CombatPhase.Attack && LastTactic.SpeedScale > 0.05f ? LastTactic.SpeedScale : 1f;
        if (goal is { } to && ShouldRepath(to, context.Clock))
        {
            Go(puppet, to, context.Profile, context.Clock, isFlee: false, tacticScale);
        }
        else if (MathF.Abs(tacticScale - _appliedTacticSpeedScale) > 0.05f
            && puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true } walker)
        {
            var rawSpeed = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.RunSpeed ?? NavWalker.DefaultSpeed;
            walker.SetSpeed(NpcMovementSpeeds.Scale(puppet, rawSpeed, weaponDrawn: _engaged) * tacticScale);
            _appliedTacticSpeedScale = tacticScale;
        }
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
            var targetPos = threat.Target!.Node.GlobalPosition;
            var toTarget = targetPos - puppet.GlobalPosition;
            var tacticInput = new CombatTacticInput(
                Ranged: context.Ranged,
                DistanceMeters: (float)Math.Sqrt(toTarget.X * toTarget.X + toTarget.Z * toTarget.Z),
                AttackRangeMeters: context.AttackRange,
                InCover: InCover,
                CoverAvailable: context.SeekCover || CoverAvailable(puppet),
                Suppressed: context.Suppressed,
                FriendlyBlockingLane: context.FriendlyBlockingLane,
                LaneStrafeX: context.LaneStrafeX,
                LaneStrafeZ: context.LaneStrafeZ,
                IncomingExplosive: context.IncomingExplosive,
                CorneredFlee: CorneredCowering,
                LegCrippled: context.LegCrippled,
                ClockSeconds: context.Clock,
                ActorSeed: context.ActorSeed);
            var decision = CombatTactics.Select(in tacticInput, (float)toTarget.X, (float)toTarget.Z);
            LastTactic = decision;
            SetCrouching(puppet, decision.Crouch);
            FaceTarget(puppet, targetPos);
            if (decision.SpeedScale > 0.05f && (MathF.Abs(decision.MoveX) > 0.05f || MathF.Abs(decision.MoveZ) > 0.05f))
            {
                float stepDist = decision.Kind == CombatTacticKind.Fallback ? 4.5f : 3.2f;
                var dir = new Vector3(decision.MoveX, 0f, decision.MoveZ).Normalized();
                return puppet.GlobalPosition + dir * stepDist;
            }
            Halt(puppet);
            return null;
        }
        LastTactic = default;
        SetCrouching(puppet, false);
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
        _engaged = isEngaged;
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
        if (next == CombatPhase.Idle)
        {
            CorneredCowering = false;
            _dangerPosSet = false;
            SetCrouching(puppet, false);
            ReleaseCover();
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

    private bool TryCover(Node3D puppet, ActorIdentity target, in MoveContext context)
    {
        var threat = target.Node.GlobalPosition;
        float threatX = (float)threat.X, threatZ = (float)threat.Z;
        bool threatMoved = !_coverThreatSet || (threatX - _coverThreatX) * (threatX - _coverThreatX) + (threatZ - _coverThreatZ) * (threatZ - _coverThreatZ) >= 4f;
        if (!threatMoved && _coverKey is not null)
        {
            InCover = _coverStandPosSet && puppet.GlobalPosition.DistanceTo(_coverStandPos) <= 1.6f;
            if (InCover)
            {
                var toThreat = threat - puppet.GlobalPosition;
                var tactic = CombatTactics.Select(new CombatTacticInput(
                    Ranged: context.Ranged,
                    DistanceMeters: (float)Math.Sqrt(toThreat.X * toThreat.X + toThreat.Z * toThreat.Z),
                    AttackRangeMeters: context.AttackRange,
                    InCover: true,
                    CoverAvailable: true,
                    Suppressed: context.Suppressed,
                    FriendlyBlockingLane: context.FriendlyBlockingLane,
                    LaneStrafeX: context.LaneStrafeX,
                    LaneStrafeZ: context.LaneStrafeZ,
                    IncomingExplosive: context.IncomingExplosive,
                    CorneredFlee: CorneredCowering,
                    LegCrippled: context.LegCrippled,
                    ClockSeconds: context.Clock,
                    ActorSeed: context.ActorSeed), (float)toThreat.X, (float)toThreat.Z);
                LastTactic = tactic;
                SetCrouching(puppet, tactic.Crouch);
                FaceTarget(puppet, threat);
            }
            else
            {
                SetCrouching(puppet, false);
            }
            Feed(puppet);
            return true;
        }
        if (threatMoved && context.Clock < _repathAt && _goalSet) { Feed(puppet); return true; }
        if (context.Clock < _coverRetryAt) return false;
        if (SearchCover(puppet, threatX, threatZ, context.Profile, context.Clock)) return true;
        _coverRetryAt = context.Clock + CoverSettings.FailedDelaySeconds(Random.Shared.NextSingle());
        return false;
    }

    private bool SearchCover(Node3D puppet, float threatX, float threatZ, NavProfile? profile, float clock)
    {
        var self = puppet.GlobalPosition;
        var query = new NavCoverQuery(
            new NavCoverPoint((float)self.X, (float)self.Y, (float)self.Z),
            new NavCoverThreat(threatX, threatZ),
            CoverSettings);
        var covers = CoversNear(puppet, query.Settings.MaxSearchMeters);
        if (covers.Count == 0) return false;
        string actorKey = ActorKeyOf(puppet);
        float radius = CoverSettings.ReservationRadiusMeters;
        var best = NavCoverRules.Best(covers, query, c => CoverReservations.IsReservedByOther(actorKey, c, radius));
        if (best is not { } cover) return false;
        if (!CoverReservations.TryReserve(actorKey, cover, radius)) return false;
        var (sx, sy, sz) = cover.StandPosition(threatX, threatZ, query.Settings.StandOffMeters);
        if (!Go(puppet, new Vector3(sx, sy, sz), profile, clock, isFlee: false)) { CoverReservations.Release(actorKey); return false; }
        _coverActorKey = actorKey;
        _coverKey = NavCoverReservations.Key(cover);
        _coverThreatX = threatX; _coverThreatZ = threatZ; _coverThreatSet = true;
        _coverStandPos = new Vector3(sx, sy, sz);
        _coverStandPosSet = true;
        InCover = false;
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
        _coverStandPosSet = false;
        InCover = false;
    }

    private void SetCrouching(Node3D? puppet, bool crouch)
    {
        if (Crouching == crouch) return;
        Crouching = crouch;
        if (puppet is not null && GodotObject.IsInstanceValid(puppet))
            puppet.SetMeta("fo4_npc_crouching", crouch);
    }

    internal void ReleaseAll()
    {
        _engaged = false;
        CorneredCowering = false;
        _dangerPosSet = false;
        _appliedTacticSpeedScale = 1f;
        Crouching = false;
        ReleaseCover();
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

    private bool Go(Node3D puppet, Vector3 goal, NavProfile? profile, float clock, bool isFlee, float tacticSpeedScale = 1f)
    {
        _repathAt = clock + RepathSeconds;
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree() || puppet.GetWorld3D() is not { } world || !NavMapState.IsMapReady(world.NavigationMap))
            return false;
        var snapped = NavigationServer3D.MapGetClosestPoint(world.NavigationMap, goal);
        if (snapped.DistanceTo(goal) > PackageAnchorResolver.DefaultMaxSnapMeters) return false;
        if (!CombatSteeringCandidates.IsSnapOnFloor((float)goal.Y, (float)snapped.Y)) return false;
        var rawSpeed = puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName)?.RunSpeed ?? NavWalker.DefaultSpeed;
        float clampedScale = float.IsFinite(tacticSpeedScale) && tacticSpeedScale > 0f ? tacticSpeedScale : 1f;
        var speed = NpcMovementSpeeds.Scale(puppet, rawSpeed, weaponDrawn: _engaged) * clampedScale;
        if (NavService.WalkTo(puppet, snapped, speed, profile, PathOwner.Combat) == null) return false;
        _goal = goal;
        _goalSet = true;
        _goalIsFlee = isFlee;
        _appliedTacticSpeedScale = clampedScale;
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
