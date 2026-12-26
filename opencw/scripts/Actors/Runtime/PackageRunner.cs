using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Offscreen;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public partial class PackageRunner : Node, IPackageFleeHost
{
    public const string NodeName = "PackageRunner";
    public static readonly NodePath NodePath = new(NodeName);
    public const float RetrySeconds = 2f;
    public const int MaxRetries = 5;
    public const float MaxSnapMeters = PackageSnapDefaults.MaxMeters;
    public const float MaxIndoorSnapMeters = PackageSnapDefaults.MaxIndoorMeters;
    public const float NearbyAnchorMeters = PackageSnapDefaults.NearbyAnchorMeters;
    public const float EscortCheckSeconds = 0.5f;
    private const float GuardCheckSeconds = 0.5f;
    private const float BarkCheckSeconds = 0.15f;
    private const string EscortWaitReason = "waiting for the escorted actor";

    public IPackageSource Source { get; private set; } = null!;
    public ActorIdentity Actor { get; private set; } = null!;
    public Func<GameClock?> Clock { get; set; } = PackageSelection.DefaultClock;
    public ActivePackage? Current { get; private set; }
    public PackagePhase CurrentPhase { get; private set; }
    public NavProfile? Profile { get; private set; }
    public string BlockReason { get; private set; } = "";
    public int Retries => _retries;
    public int SeatSlot => _seating.SeatSlot;
    public OpenCommonwealth.Services.FurnitureState CurrentFurnitureState => _seating.CurrentFurnitureState;
    public ulong Occupant => _occupant;
    public bool IsAsleep => NpcSnapshots.Asleep(Current, CurrentPhase)
        || (Current?.Kind == PackageProcedureKind.Sandbox && CurrentPhase == PackagePhase.Dwell && SeatSlot >= 0 && _seating.InBed);

    private readonly PackageSelection _selection = new();
    private readonly PackageSeating _seating = new();
    private readonly PackageFragmentCues _fragments = new();
    private readonly PackageIdleMarker _markerIdles = new();
    private PackageMarkerStage? _markerStageCache;
    private PackageMarkerStage MarkerStage => _markerStageCache ??= new(this, _puppet, () => Actor.RefKey, () => Current?.Anchor);
    private readonly PackageWeaponAct _weapon = new();
    private readonly PackageFlightAct _flight = new();
    private readonly PackageFleeAct _flee = new();
    private Node3D _puppet = null!;
    private ActorCombat? _cachedCombat;
    private PackageMovement _movement = null!;
    private float _timer;
    private (double From, double Until) _stay;
    private (double From, double Until) _wander;
    private Vector3 _home;
    private Vector3? _editorLocation;
    private int _retries;
    private ulong _occupant;
    private ActivePackage? _selected;
    private string? _patrolStartKey;
    private string? _patrolOriginKey;
    private string? _patrolNodeKey;
    private string? _tripNotedFor;
    private readonly PackageGreetAct _greet = new();
    private bool _escortWaiting;
    private float _guardTimer;
    private float _guardWarnElapsed;
    private string? _guardIntruderKey;
    private bool _intruding;
    private readonly PackageTreeCursor _treeCursor = new();
    private readonly PackageActions _actions = new();
    private float _magicCooldown;
    private float _treePreemptTimer;
    private float _waitRemainingSeconds;
    private double _waitStartGameHours;
    private bool _headtrackActive;
    private bool _place;
    private string? _announced;
    private string? _completedPatrolId;
    private long _completedPatrolMinute = long.MinValue;
    private bool _forced;
    private bool _resetAi;
    private bool _followRunning;
    private (string Id, PackagePhase Phase, float Elapsed)? _pendingProgress;
    private Func<GameClock, ActivePackage?>? _holding;
    private ActivePackage? _crimeFlee;
    private string? _crimeFleeFaction;

    internal void StartCrimeFlee(string threatRefKey, float radiusMeters = 25f, string? factionKey = null)
    {
        if (string.IsNullOrWhiteSpace(threatRefKey) || !GodotObject.IsInstanceValid(_puppet) || !_puppet.IsInsideTree()) return;
        _crimeFleeFaction = !string.IsNullOrWhiteSpace(factionKey)
            ? factionKey
            : RadicleCrimeFactions.FactionOfActor(Actor.RefKey, Actor.NpcKey);
        _crimeFlee = new ActivePackage("crime_flee", PackageProcedureKind.Flee, null, radiusMeters, "Flee")
        {
            Flee = new PackageFlee(new PackageAnchor(RefKey: threatRefKey), null, radiusMeters),
            Run = true,
            IgnoreCombat = true,
        };
        _selection.Force();
        ApplySelection(_crimeFlee);
    }

    internal void CancelCrimeFleeIfCleared()
    {
        if (_crimeFlee is null || IsCrimeFleeActive()) return;
        bool wasCrimeFlee = Current == _crimeFlee;
        _crimeFlee = null;
        _crimeFleeFaction = null;
        if (wasCrimeFlee) StopPackage(notify: false);
        _selection.Force();
    }

    private bool IsCrimeFleeActive()
    {
        if (!string.IsNullOrWhiteSpace(_crimeFleeFaction))
            return CrimeLedger.Current.Bounty(_crimeFleeFaction) > 0 || CrimeLedger.Current.IsEnemy(_crimeFleeFaction);
        return CrimeLedger.Current.Factions.Values.Any(f => f.Bounty > 0);
    }

    internal double StartedHours { get; private set; }

    static PackageRunner() => NpcSnapshots.SleepProbe = puppet =>
        puppet.GetNodeOrNull<PackageRunner>(NodeName) is { IsAsleep: true };

    internal Vector3? EditorLocation => _editorLocation;

    public void Reevaluate() => _selection.Force();

    internal void Resume(ActivePackage package, double startedHours)
    {
        if (_selected?.Id != package.Id)
        {
            if (Current is not null) StopPackage(notify: false);
            _selected = package;
        }
        StartedHours = startedHours;
        _selection.Force();
    }

    public void EvaluatePackage(bool resetAi = false)
    {
        var ctx = BuildEvalContext(resetAi);
        if (!PackageEvalGuard.CanEvaluatePackage(ctx)) return;
        if (resetAi && _puppet is not null && GodotObject.IsInstanceValid(_puppet))
        {
            var actors = ScriptRuntimeAccess.Of(_puppet)?.Session?.Services?.ActorState;
            CompanionPackDriver.SetWaiting(actors, Actor.RefKey, false);
            _puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.ClearAggro();
            _puppet.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName)?.Brain.Reset();
            _completedPatrolId = null;
            _completedPatrolMinute = long.MinValue;
            if (Current is not null) StopPackage(notify: false);
        }
        _resetAi = resetAi;
        _forced = true;
        Reevaluate();
    }

    public void EvaluatePackageForCompanionCommand()
    {
        var ctx = BuildEvalContext(resetAi: false);
        if (!PackageEvalGuard.CanEvaluatePackage(ctx, allowWaiting: true)) return;
        _resetAi = false;
        _forced = true;
        Reevaluate();
    }

    internal PackageEvalContext BuildEvalContext(bool resetAi = false)
    {
        bool validPuppet = _puppet is not null && GodotObject.IsInstanceValid(_puppet);
        var combat = _cachedCombat is { } c && GodotObject.IsInstanceValid(c)
            ? c
            : (validPuppet ? (_cachedCombat = ActorCombat.Of(_puppet!)) : null);
        bool isDead = combat is { State.IsDead: true } || (validPuppet && !NpcPuppetMeta.IsAlive(_puppet!));
        bool isInDialogue = Actor is not null
            && (string.Equals(NpcDialogue.ActiveRefKey, Actor.RefKey, StringComparison.OrdinalIgnoreCase)
                || SceneSpeechPlayer.IsActorTalking(Actor.RefKey));
        byte activePackType = Current?.PackType ?? 0;
        bool isAlarmed = PackageEvalGuard.IsAlarmPackageType(activePackType);
        bool isTransitional = _seating.IsTransitional;
        bool isWaitingForPlayer = validPuppet && Actor is not null && CompanionPackDriver.IsWaiting(_puppet, Actor.RefKey);
        return new PackageEvalContext(
            isDead,
            isInDialogue,
            isAlarmed,
            isTransitional,
            isWaitingForPlayer,
            activePackType,
            resetAi);
    }

    public PackageMotion MotionOf(ActivePackage package)
    {
        if (_selected != package || Current is null) return PackageMotion.NotStarted;
        if (_seating.ExitPending || Current?.Then != null) return PackageMotion.Moving;
        if (CurrentPhase == PackagePhase.Waiting && BlockReason == EscortWaitReason
            && package.Escortee is { } led && PackageAnchorResolver.AnchorRefKey(Actor.RefKey, led, this) is { } who
            && LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(who) ?? who))
            return PackageMotion.HeldForPlayer;
        return CurrentPhase is PackagePhase.ToAnchor or PackagePhase.Blocked or PackagePhase.Waiting ? PackageMotion.Moving : PackageMotion.Settled;
    }

    public void RestartAfterLoad()
    {
        _pendingProgress = null;
        StopPackage(notify: false);
        _announced = null;
        _selection.ResetClock();
        _selection.ResetNoted();
    }

    public (string Id, int Phase, double Elapsed)? CaptureProgress() =>
        Current is { Id.Length: > 0 } current
            ? (current.Id, (int)CurrentPhase, Math.Max(0.0, _timer))
            : null;

    public void RestoreProgress(string packageId, int phase, double elapsed)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return;
        var resolvedPhase = Enum.IsDefined(typeof(PackagePhase), phase) ? (PackagePhase)phase : PackagePhase.None;
        var resolvedElapsed = double.IsFinite(elapsed) && elapsed >= 0.0 ? (float)elapsed : 0f;
        _pendingProgress = (packageId, resolvedPhase, resolvedElapsed);
        if (Current is { } current && string.Equals(current.Id, packageId, StringComparison.OrdinalIgnoreCase))
            ApplyPendingProgress(current);
        _puppet?.SetMeta("fo4_saved_package_id", packageId);
        _puppet?.SetMeta("fo4_saved_package_proc", (int)resolvedPhase);
        _puppet?.SetMeta("fo4_saved_package_elapsed", (double)resolvedElapsed);
    }

    private void ApplyPendingProgress(ActivePackage package)
    {
        if (_pendingProgress is not { } pending || !string.Equals(pending.Id, package.Id, StringComparison.OrdinalIgnoreCase))
            return;
        _pendingProgress = null;
        if (pending.Phase is PackagePhase.Holding or PackagePhase.Dwell && CurrentPhase == PackagePhase.ToAnchor)
            Arrive();
        else if (pending.Phase != PackagePhase.None)
            CurrentPhase = pending.Phase;
        _timer = pending.Elapsed;
    }

    public static PackageRunner Attach(Node3D puppet, ActorIdentity actor, IPackageSource source, NavProfile? profile = null)
    {
        if (puppet.GetNodeOrNull<PackageRunner>(NodeName) is { } existing) return existing;
        ulong seed = NpcPuppetMeta.SeedFor(actor.RefKey);
        var runner = new PackageRunner
        {
            Name = NodeName,
            Actor = actor,
            Source = source,
            Profile = profile,
            _movement = new PackageMovement(new Random(unchecked((int)(seed ^ (seed >> 32))))),
        };
        puppet.AddChild(runner);
        return runner;
    }

    internal bool HasActiveWalker => _movement.HasWalker || (Current?.Flight is not null && CurrentPhase is PackagePhase.ToAnchor or PackagePhase.Holding);

    public override void _EnterTree()
    {
        _puppet = GetParent<Node3D>(); _occupant = _puppet.GetInstanceId();
        _seating.Sat = furniture => RaiseSeat(furniture, sat: true); _seating.Left = furniture => RaiseSeat(furniture, sat: false);
        _editorLocation ??= _puppet.GlobalPosition; _selection.ResetOnEnter();
        SetProcess(false); NpcTickDispatcher.Register(this);
    }

    public override void _ExitTree()
    {
        NpcTickDispatcher.Unregister(this); NpcPowerArmor.Release(_puppet, Actor.RefKey); StopPackage(notify: false);
    }

    public void Tick(double delta)
    {
        if (!IsInsideTree()) return;
        var combat = _cachedCombat is { } c && GodotObject.IsInstanceValid(c) ? c : (_cachedCombat = ActorCombat.Of(_puppet));
        if (combat is { State.IsDead: true } && Current == null && !_movement.HasWalker && SeatSlot < 0 && !_markerIdles.Holding) { _selection.ResetClock(); return; }
        var runtime = ScriptRuntimeAccess.Of(_puppet);
        if (PrewarSanctuary.IsLoadingOverlayVisible && runtime?.RereadPackageOverride(Actor.RefKey) is null) return;
        if (!CanRunTick(runtime, combat)) return;
        if (runtime?.ActorRuntimeOverlay.TakePackagePlacement(Actor.RefKey) == true)
        {
            StopPackage();
            _selection.Force();
            _place = true;
        }
        ApplyDueSelection();
        FinishPendingSeatExit();
        NpcDialogue.TickBarksOncePerFrame(delta);
        if (ActorMountState.Current.RouteOf(Actor.RefKey) is not null && ActorMountState.Current.AllowsFlying(Actor.RefKey))
        {
            _movement.PauseAndRelease(_puppet);
            VertibirdFlightController.TickMount(_puppet, Actor.RefKey, (float)delta);
            WatchGuardedArea((float)delta);
            WatchPlayerBarks((float)delta);
            return;
        }
        AdvanceTick((float)delta);
        _actions.TickConcurrent(_puppet, Actor, Current, (float)delta, Clock, AnchorNode, ResolveTargetActor, PositionOf, () => _headtrackActive = true);
        CheckTreePreemption((float)delta);
        _flee.Step(Current, CurrentPhase, (float)delta, this);
        Fly((float)delta);
        WatchGuardedArea((float)delta);
        WatchPlayerBarks((float)delta);
        _movement.FeedLocomotion(_puppet);
    }

    private bool CanRunTick(IScriptRuntime? runtime, ActorCombat? combat)
    {
        bool aiDisabled = OpenCommonwealth.UI.DevConsole.GameConsoleWorld.AiDisabled
            || (runtime?.ActorRuntimeOverlay is { AnyAiDisabled: true } overlay && !overlay.IsAiEnabled(Actor.RefKey));
        bool down = combat?.State is { IsDead: true } or { Unconscious: true } or { Paralyzed: true };
        var aiOff = AiOffPolicy.For(aiDisabled && !down, CurrentPhase);
        if (aiOff != AiOffStep.Run)
        {
            if (aiOff == AiOffStep.StopWalk) HoldForAiOff();
            return false;
        }
        if (!IsExternallyHeld(down)) return true;
        if (Current != null || _movement.HasWalker || (down && (SeatSlot >= 0 || _markerIdles.Holding))) StopPackage();
        _selection.ResetClock();
        return false;
    }

    /* Invariant: the crowd budget hiding a distant actor does not stop its package; disabled and dead actors stay stopped. */
    private bool IsExternallyHeld(bool down) =>
        ActorCombat.IsPairedLocked(_puppet)
        || !NpcPuppetMeta.IsEnabled(_puppet) || !NpcPuppetMeta.IsAlive(_puppet) || ReferenceEnableApplier.IsSwitchedOff(_puppet) || down
        || NpcPuppetMeta.IsCompanionControlling(_puppet)
        || NpcPuppetMeta.IsCombatControlling(_puppet)
        || TrespassWatch.Controls(_puppet);

    private void FinishPendingSeatExit()
    {
        if (!_seating.FinishPendingExit()) return;
        bool roamNext = _seating.TakeRoamAfterExit();
        RestoreSeat();
        if (roamNext) RoamWalk(); else Begin();
    }

    private void WatchGuardedArea(float delta)
    {
        if (Current?.Guard is not { } guard || (_guardTimer -= delta) > 0f) return;
        _guardTimer = GuardCheckSeconds;
        var center = guard.Area is { } area ? PositionOf(area) : _puppet.GlobalPosition;
        if (center is not { } at) return;

        ActorIdentity? intruder = null;
        var player = ActorRegistry.Player;
        if (player?.Node is { } pNode && GodotObject.IsInstanceValid(pNode) && pNode.GlobalPosition.DistanceTo(at) <= guard.RadiusMeters
            && (guard.Suspect == "any" || string.IsNullOrEmpty(guard.Suspect) || PlayerOwnership.Rank(guard.Suspect) < 0))
        {
            intruder = player;
        }
        if (intruder is null)
        {
            foreach (var candidate in ActorRegistry.Npcs())
            {
                if (candidate.RefKey == Actor.RefKey) continue;
                if (!GodotObject.IsInstanceValid(candidate.Node) || candidate.Node.GlobalPosition.DistanceTo(at) > guard.RadiusMeters) continue;
                if (ActorCombat.Of(candidate.Node) is { State.IsDead: true }) continue;
                if (guard.Suspect == "any" || string.IsNullOrEmpty(guard.Suspect) || ActorRelations.Source.Between(Actor, candidate) == ActorRelation.Enemy)
                {
                    intruder = candidate;
                    break;
                }
            }
        }

        bool inside = intruder is not null;
        if (!inside)
        {
            _intruding = false;
            _guardWarnElapsed = 0f;
            _guardIntruderKey = null;
            return;
        }

        var intruderNode = intruder!.Node;
        if (!string.Equals(_guardIntruderKey, intruder.RefKey, StringComparison.OrdinalIgnoreCase))
        {
            _intruding = false;
            _guardWarnElapsed = 0f;
            _guardIntruderKey = intruder.RefKey;
        }
        if (!_intruding)
        {
            _intruding = true;
            _guardWarnElapsed = 0f;
            NpcAnimation.TurnTo(_puppet, intruderNode.GlobalPosition, out _);
            _puppet.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName)?.Notice(intruderNode.GlobalPosition, intruder.RefKey);
            NpcDialogue.TryBark(_puppet, BarkKind.Intruder, NpcDialogue.BarkClockSeconds);
        }

        _guardWarnElapsed += GuardCheckSeconds;
        if (_guardWarnElapsed >= Math.Max(1f, guard.WarnSeconds))
        {
            _guardWarnElapsed = 0f;
            NpcAnimation.TurnTo(_puppet, intruderNode.GlobalPosition, out _);
            _puppet.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName)?.Notice(intruderNode.GlobalPosition, intruder.RefKey);
            _puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Engage(intruder.RefKey);
        }
    }

    private void CheckTreePreemption(float delta)
    {
        if (Current is not { ProcedureTree: { Decoded: true, Nodes.Count: > 1 } tree } pkg) return;
        if ((_treePreemptTimer -= delta) > 0f) return;
        _treePreemptTimer = RetrySeconds;
        var preempted = _treeCursor.CheckPreemption(tree, conds => RadiclePackageSource.EvaluateTreeConditions(pkg.Id, Actor.RefKey, conds));
        if (preempted is null || preempted.PrimaryNodeIndex == pkg.ActiveNodeIndex) return;
        if (RadiclePackageSource.ResolveTreeNode(pkg.Id, Actor.RefKey, tree, preempted.PrimaryNodeIndex, preempted.PrimaryLeaf, preempted.ConcurrentLeaves) is { } next)
        {
            SwitchTreeStep(next);
        }
    }

    private bool TryAdvanceTreeStep()
    {
        if (Current is not { ProcedureTree: { Decoded: true, Nodes.Count: > 1 } tree, ActiveNodeIndex: >= 0 } pkg) return false;
        var nextPlan = _treeCursor.AdvanceOnCompletion(tree, pkg.ActiveNodeIndex, conds => RadiclePackageSource.EvaluateTreeConditions(pkg.Id, Actor.RefKey, conds));
        if (nextPlan is null) return false;
        if (RadiclePackageSource.ResolveTreeNode(pkg.Id, Actor.RefKey, tree, nextPlan.PrimaryNodeIndex, nextPlan.PrimaryLeaf, nextPlan.ConcurrentLeaves) is not { } next)
            return false;
        SwitchTreeStep(next);
        return true;
    }

    private void SwitchTreeStep(ActivePackage next)
    {
        if (_puppet is not null && GodotObject.IsInstanceValid(_puppet))
            NpcDoorTrip.Of(_puppet)?.Stop();
        _movement.PauseAndRelease(_puppet);
        EndMarkerIdle();
        _weapon.Stop(_puppet);
        _actions.StopConcurrent(_puppet);
        ClearHeadtrack();
        bool wasSeated = Current?.Kind is PackageProcedureKind.Sleep or PackageProcedureKind.Eat or PackageProcedureKind.Sit or PackageProcedureKind.UseIdleMarker;
        bool staysSeated = next.Kind is PackageProcedureKind.Sleep or PackageProcedureKind.Eat or PackageProcedureKind.Sit or PackageProcedureKind.UseIdleMarker;
        if (wasSeated && !staysSeated)
            _seating.Reset(_puppet, _occupant, _puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.IsInsideTree() && NpcPuppetMeta.IsAlive(_puppet), notify: true);
        Current = next;
        _retries = 0;
        Begin();
    }

    private void ClearHeadtrack()
    {
        if (!_headtrackActive) return;
        _headtrackActive = false;
        if (_puppet is not null && GodotObject.IsInstanceValid(_puppet))
            ActorIkModifier.SetLookAt(_puppet, null);
    }

    private ActorIdentity? ResolveTargetActor(PackageAnchor anchor)
    {
        var key = PackageAnchorResolver.AnchorRefKey(Actor.RefKey, anchor, this);
        if (key is null) return null;
        if (LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(key) ?? key)) return ActorRegistry.Player;
        return ActorRegistry.Find(key);
    }

    private float _barkCheckTimer;
    private bool _wasNearPlayer;

    private void WatchPlayerBarks(float delta)
    {
        _barkCheckTimer += delta;
        if (_barkCheckTimer < BarkCheckSeconds) return;
        _barkCheckTimer = 0f;
        if (ActorRegistry.Player is not { } target || target.Node is not { } player || !GodotObject.IsInstanceValid(player)) return;
        bool asleep = IsAsleep;
        var settings = NpcDialogue.CameraSettings;
        double distSq = _puppet.GlobalPosition.DistanceSquaredTo(player.GlobalPosition);
        double proxRange = settings.ProximityRangeValue;
        if (proxRange > 0 && distSq <= proxRange * proxRange)
        {
            if (!_wasNearPlayer && !asleep && _puppet.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Senses(target) != false)
            {
                _wasNearPlayer = true;
                if (Current?.Hellos != false && NpcDialogue.TryBark(_puppet, BarkKind.Proximity, NpcDialogue.BarkClockSeconds)) return;
            }
        }
        else if (_wasNearPlayer)
        {
            if (Current?.Hellos != false) NpcDialogue.TryBark(_puppet, BarkKind.Goodbye, NpcDialogue.BarkClockSeconds);
            _wasNearPlayer = false;
        }
        if (CurrentPhase is (PackagePhase.Holding or PackagePhase.Dwell) && Current is { } held
            && _greet.Step(this, Actor.RefKey, _puppet, held) is { } near && !WalkTo(near, PackagePhase.ToAnchor)) Block("the walker could not reach the greet position");
        if (asleep || Current is not { IdleChatter: true, Kind: PackageProcedureKind.Sandbox }) return;
        double idleRange = settings.IdleRangeValue;
        if (distSq <= idleRange * idleRange) NpcDialogue.TryChatter(_puppet, NpcDialogue.BarkClockSeconds);
    }

    private void HoldForAiOff()
    {
        CurrentPhase = PackagePhase.Blocked;
        _timer = 0f;
        _movement.PauseAndRelease(_puppet);
        _movement.FeedLocomotion(_puppet);
    }

    public string StatusLine() =>
        PackageSelection.FormatStatus(Current, CurrentPhase, BlockReason, _retries, MaxRetries, _home, _movement.IsMoving, SeatSlot);

    private void ApplyDueSelection()
    {
        if (_crimeFlee is not null)
        {
            if (Current == _crimeFlee
                && CurrentPhase is not (PackagePhase.Holding or PackagePhase.Blocked or PackagePhase.Unreachable)
                && IsCrimeFleeActive())
                return;
            bool wasCrimeFlee = Current == _crimeFlee;
            _crimeFlee = null;
            _crimeFleeFaction = null;
            if (wasCrimeFlee)
            {
                StopPackage(notify: false);
                _selection.Force();
            }
        }
        if (Clock() is not { } clock) return;
        if (!PackageEvalGuard.CanCheckNewPackage(BuildEvalContext(_resetAi))) return;
        long minute = (long)Math.Floor(clock.TotalHours * 60.0);
        if (_completedPatrolId is not null && _completedPatrolMinute != minute)
        {
            _completedPatrolId = null;
            _completedPatrolMinute = long.MinValue;
            _selection.Force();
        }
        _selection.ExcludedPackageId = FinishedPatrolPolicy.ExcludedId(_completedPatrolId, _completedPatrolMinute, minute);
        if (_selection.TryRefresh(this, _editorLocation, Actor, Source, clock, out var next, _place, _holding ??= Held))
        {
            _forced = false;
            _resetAi = false;
            if (FinishedPatrolPolicy.ShouldBlock(_completedPatrolId, _completedPatrolMinute, next, minute)) next = null;
            if (next?.Id != _selected?.Id) StartedHours = clock.TotalHours;
            ApplySelection(next);
        }
    }

    internal PackageKeeping? OwnKeeping => _selection.HoldsOverride ? null : Current?.Keeping;

    private ActivePackage? Held(GameClock clock)
    {
        if (_selected is null || _selected.Id == _selection.ExcludedPackageId
            || (Current is not null && CurrentPhase is PackagePhase.None or PackagePhase.Unreachable)
            || (Current is null ? _selected.Keeping : OwnKeeping) is not { } keeping) return null;
        var reached = Current is { Then: null } && CurrentPhase is PackagePhase.Holding or PackagePhase.Dwell;
        var hold = OffscreenPackages.Hold(keeping, StartedHours, clock.TotalHours, reached, _forced);
        if (hold == PackageHold.ReleaseAndMark) OffscreenSimulation.Actors.Marks.Add(Actor.RefKey, _selected.Id, clock.DayIndex);
        return hold == PackageHold.Keep ? _selected : null;
    }

    private void ApplySelection(ActivePackage? next)
    {
        if (!PackagePlacementPolicy.Keeps(_selected, next)) _place = false;
        if (next == _selected && (Current is not null || next is null))
        {
            if (CurrentPhase != PackagePhase.Unreachable) return;
            _retries = 0;
            Begin();
            return;
        }
        string? previousId = Current?.Id;
        _retries = 0;
        _escortWaiting = false;
        _movement.PauseAndRelease(_puppet);
        EndMarkerIdle();
        _weapon.Stop(_puppet);
        _actions.StopConcurrent(_puppet);
        ClearHeadtrack();
        _flight.End(_puppet);
        _flee.Reset();
        _greet.PackageChanged();
        _treeCursor.Reset();
        _waitRemainingSeconds = 0f;
        _guardWarnElapsed = 0f;
        _guardIntruderKey = null;
        _intruding = false;
        Current = _selected = next;
        if (next is { ProcedureTree: { Decoded: true, Nodes.Count: > 1 } tree })
        {
            var plan = _treeCursor.Begin(tree, conds => RadiclePackageSource.EvaluateTreeConditions(next.Id, Actor.RefKey, conds));
            if (plan is not null && plan.PrimaryNodeIndex != next.ActiveNodeIndex
                && RadiclePackageSource.ResolveTreeNode(next.Id, Actor.RefKey, tree, plan.PrimaryNodeIndex, plan.PrimaryLeaf, plan.ConcurrentLeaves) is { } synced)
            {
                Current = _selected = synced;
            }
        }
        _stay = _wander = default;
        PackageFragmentRunner.Fire(_puppet, Actor.RefKey, _fragments.Switch(next?.Id));
        RaisePackageChange(next?.Id);
        _selection.ResetNoted();
        PackageSelection.LogSelection(Actor.RefKey, next);
        GardenDiagnostics.ReportPackageTransition(Actor.RefKey, previousId, next?.Id ?? "(none)", next?.Kind.ToString());
        bool quickExit = next is not null && PackageEvalGuard.ShouldQuickExitForPackage(next.Kind, next.PackType);
        if (quickExit ? _seating.TryRequestQuickExit() : _seating.TryRequestExit()) return;
        RestoreSeat();
        Begin();
        if (Current is { } started) ApplyPendingProgress(started);
    }

    private void Begin()
    {
        BeginCore();
        _selection.TracePhaseIfChanged(Actor.RefKey, CurrentPhase, StatusLine());
    }

    private void BeginCore()
    {
        CurrentPhase = PackagePhase.None;
        BlockReason = "";
        if (Current is not { } package) return;
        if (BeginHeld(package)) return;
        if (BeginWait(package)) return;
        if (BeginHeadtrack(package)) return;
        if (BeginFlight(package)) return;
        if (package.Kind == PackageProcedureKind.Flee)
        {
            _flee.Begin(package, this);
            return;
        }
        if (!ResolveTargetOrWait(package, out var target)) return;
        FinishBegin(package, target);
    }

    private bool BeginWait(ActivePackage package)
    {
        if (package.Kind != PackageProcedureKind.Wait) return false;
        var wait = package.Wait ?? new PackageWaitData(0f, false);
        _waitRemainingSeconds = wait.GameHours ? 0f : wait.Seconds;
        _waitStartGameHours = Clock()?.TotalHours ?? 0.0;
        CurrentPhase = PackagePhase.Dwell;
        _timer = wait.Seconds > 0f && !wait.GameHours ? Math.Min(wait.Seconds, EscortCheckSeconds) : EscortCheckSeconds;
        _place = false;
        return true;
    }

    private bool BeginHeadtrack(ActivePackage package)
    {
        if (package.Kind is not (PackageProcedureKind.Headtrack or PackageProcedureKind.KeepAnEyeOn)) return false;
        if (AnchorNode(package.Headtrack?.Target ?? package.Anchor) is { } targetNode && GodotObject.IsInstanceValid(targetNode))
        {
            ActorIkModifier.SetLookAt(_puppet, targetNode);
            NpcAnimation.TurnTo(_puppet, targetNode.GlobalPosition, out _);
            _headtrackActive = true;
        }
        CurrentPhase = PackagePhase.Dwell;
        _timer = EscortCheckSeconds;
        _place = false;
        return true;
    }

    private bool BeginHeld(ActivePackage package)
    {
        if (package.Kind is not (PackageProcedureKind.Stay or PackageProcedureKind.ForceGreet or PackageProcedureKind.Unsupported)) return false;
        if (package.Kind == PackageProcedureKind.Unsupported)
        {
            GD.Print($"[Package] {Actor.RefKey}: stub, procedure of {package.Id} is not executed; holding position.");
            GardenDiagnostics.ReportUnsupportedProcedure(Actor.RefKey, package.Id, package.Kind.ToString(), "procedure not executed; holding position");
        }
        CurrentPhase = PackagePhase.Holding;
        _place = false;
        _greet.Step(this, Actor.RefKey, _puppet, package);
        if (PackageBeginRule.EndsOnBegin(package))
        {
            FireEnd(package.Kind, null, false);
            TryAdvanceTreeStep();
        }
        return true;
    }

    private bool BeginFlight(ActivePackage package)
    {
        if (package.Flight is not { } flight) return false;
        if (!ActorMountState.Current.AllowsFlying(Actor.RefKey))
        {
            HoldForReason("flight is currently disallowed");
            return true;
        }
        _home = _puppet.GlobalPosition;
        _flight.Begin(Actor, package.Run);
        CurrentPhase = flight.RingMeters > 0f ? PackagePhase.Holding : PackagePhase.ToAnchor;
        return true;
    }

    private bool ResolveTargetOrWait(ActivePackage package, out Vector3? target)
    {
        target = null;
        _patrolStartKey = null;
        _patrolOriginKey = null;
        _patrolNodeKey = null;
        if (package.Anchor is not { } anchor)
        {
            if (package.Kind == PackageProcedureKind.Travel && PackageTreeTravel.UnanchoredNote(package.Id, package.StaysPut) is { } gap) Note(gap);
            return true;
        }
        if (package.Kind == PackageProcedureKind.Patrol)
        {
            _patrolStartKey = PackageAnchorResolver.AnchorRefKey(Actor.RefKey, anchor, this);
            _patrolNodeKey = package.Patrol?.StartAtNearest == true ? NearestPatrolNode(anchor.LinkedKeyword) : _patrolStartKey;
            _patrolNodeKey ??= _patrolStartKey;
            _patrolOriginKey = _patrolNodeKey;
            if (_patrolNodeKey is not null && !string.Equals(_patrolNodeKey, _patrolStartKey, StringComparison.OrdinalIgnoreCase))
                anchor = new PackageAnchor(RefKey: _patrolNodeKey, LinkedKeyword: anchor.LinkedKeyword);
        }
        var resolved = PackageAnchorResolver.ResolveTarget(
            GetTree().Root, _puppet.GlobalPosition, _puppet.GetWorld3D(),
            _editorLocation, Actor.RefKey, package.Id, anchor, this);
        if (resolved.Note != null) Note(resolved.Note);
        if (resolved.Status == AnchorTargetStatus.Waiting)
        {
            NoteTrip(resolved);
            HoldForReason(resolved.Reason);
            return false;
        }
        if (resolved.Status == AnchorTargetStatus.Blocked)
        {
            Block(resolved.Reason);
            return false;
        }
        target = resolved.Position;
        return true;
    }

    private void FinishBegin(ActivePackage package, Vector3? target)
    {
        if (_place && target is { } there) _puppet.GlobalPosition = there;
        _place = false;
        _home = target ?? _puppet.GlobalPosition;
        if (package.Kind == PackageProcedureKind.Escort && EscortMustWait(package, _home))
        {
            WaitForEscortee();
            return;
        }
        if (target is { } to && _puppet.GlobalPosition.DistanceTo(to) > NavMapState.ReachTolerance)
        {
            if (WalkTo(to, PackagePhase.ToAnchor))
            {
                _followRunning = package.Run;
                return;
            }
            Block("no navmesh route to the anchor");
            return;
        }
        Arrive();
    }

    Node3D IPackageFleeHost.FleePuppet => _puppet;
    PackageMovement IPackageFleeHost.FleeMovement => _movement;
    Vector3? IPackageFleeHost.ResolveFleePosition(PackageAnchor anchor) => PositionOf(anchor);
    Vector3? IPackageFleeHost.ResolveFleePlacedRefuge(PackageAnchor anchor) =>
        PackageAnchorResolver.AnchorRefKey(Actor.RefKey, anchor, this) is { } key ? PackageRefIndex.PlacedPositions(key) : null;
    bool IPackageFleeHost.WalkFleeTo(Vector3 target) => WalkTo(target, PackagePhase.ToAnchor, forceRun: true);
    bool IPackageFleeHost.DoorTripFleeTo(Vector3 target) => TryDoorTripWalk(target, PackagePhase.ToAnchor, forceRun: true);
    void IPackageFleeHost.SetFleeHome(Vector3 home) => _home = home;
    void IPackageFleeHost.ArriveFromFlee() => Arrive();
    void IPackageFleeHost.BlockFromFlee(string reason) => Block(reason);

    private string? NearestPatrolNode(string? linkedKeyword = null) => PackageTreeConditions.NearestOnChain(
        _patrolStartKey,
        key => PackageAnchorResolver.ResolveLinkedRef(key, linkedKeyword),
        key =>
        {
            var at = PackageRefIndex.Find(GetTree().Root, key)?.GlobalPosition
                ?? PackageRefIndex.PlacedPositions(key);
            return at is { } place ? (float)_puppet.GlobalPosition.DistanceTo(place) : null;
        });

    private void NoteTrip(AnchorTargetResult waiting)
    {
        if (waiting.AnchorKey is not { } key || waiting.Position is not { } place || _tripNotedFor == key) return;
        _tripNotedFor = key;
        var trip = NavService.PlanTrip(_puppet, key, place);
        Note(trip == null
            ? $"trip to {key}: no route found through the record navmesh graph."
            : $"trip to {key}: {trip.Legs.Count} legs, {trip.DoorCrossings} door crossings, {trip.Navmeshes.Count} navmeshes.");
        if (trip is not null && StartDoorTrip(key, place, trip))
        {
            CurrentPhase = PackagePhase.ToAnchor;
            _timer = EscortCheckSeconds;
        }
    }

    private bool StartDoorTrip(string key, Vector3 place, NavTrip trip)
    {
        if (NpcDoorTrip.Of(_puppet) is { Active: true } running && running.IsRunningTo(key, null, place)) return true;
        var driver = NpcDoorTrip.Ensure(_puppet);
        var locomotion = _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        var speed = Current?.Run == true ? locomotion?.RunSpeed ?? NavWalker.DefaultSpeed : locomotion?.WalkSpeed ?? NavWalker.DefaultSpeed;
        return driver.StartToRef(key, place, Profile, speed, OnDoorTripArrived, OnDoorTripFailed);
    }

    private void OnDoorTripArrived()
    {
        if (CurrentPhase is not (PackagePhase.ToAnchor or PackagePhase.Roam or PackagePhase.Waiting)) return;
        Locomotion()?.SetVelocity(Vector3.Zero);
        Arrive();
    }

    private void OnDoorTripFailed()
    {
        if (CurrentPhase is not (PackagePhase.ToAnchor or PackagePhase.Roam or PackagePhase.Waiting)) return;
        Block("the door trip could not reach the anchor");
    }

    private void HoldForReason(string reason)
    {
        BlockReason = reason;
        CurrentPhase = PackagePhase.Waiting;
        _timer = RetrySeconds;
    }

    private bool EscortMustWait(ActivePackage package, Vector3 destination)
    {
        _escortWaiting = package.Escortee is { } anchor
            && PositionOf(anchor) is { } escortee
            && EscortRule.MustWait(_escortWaiting, _puppet.GlobalPosition.DistanceTo(escortee), escortee.DistanceTo(destination),
                _puppet.GlobalPosition.DistanceTo(destination), package.WaitMeters);
        return _escortWaiting;
    }

    private void WaitForEscortee()
    {
        HoldForReason(EscortWaitReason);
        _timer = EscortCheckSeconds;
        _movement.PauseAndRelease(_puppet);
    }

    private void Block(string reason)
    {
        BlockReason = reason;
        if (++_retries > MaxRetries)
        {
            CurrentPhase = PackagePhase.Unreachable;
            return;
        }
        CurrentPhase = PackagePhase.Blocked;
        _timer = RetrySeconds;
    }

    private void Arrive()
    {
        if (Current is not { } package) return;
        _greet.Step(this, Actor.RefKey, _puppet, package);
        if (package.Then is { } then)
        {
            Current = then;
            _retries = 0;
            Begin();
            return;
        }
        if (package.Kind is PackageProcedureKind.Sandbox or PackageProcedureKind.Wander or PackageProcedureKind.Patrol or PackageProcedureKind.Follow or PackageProcedureKind.Accompany or PackageProcedureKind.UseWeapon or PackageProcedureKind.Range or PackageProcedureKind.UseMagic)
        {
            _retries = 0;
            CurrentPhase = PackagePhase.Dwell;
            _timer = package.Kind == PackageProcedureKind.Patrol ? MarkerStage.StopAtPatrolPoint(_markerIdles, _patrolNodeKey, package.Id, EscortCheckSeconds) : EscortCheckSeconds;
            return;
        }
        if (package.Kind == PackageProcedureKind.HoldPosition)
        {
            _retries = 0;
            if (package.Hold?.FaceTarget is { } faceTarget && PositionOf(faceTarget) is { } faceAt)
                NpcAnimation.TurnTo(_puppet, faceAt, out _);
            CurrentPhase = PackagePhase.Holding;
            if (TryAdvanceTreeStep()) return;
            FireEnd(package.Kind, null, false);
            return;
        }
        if (package.Kind is PackageProcedureKind.UseItemAt or PackageProcedureKind.Find or PackageProcedureKind.Acquire)
        {
            _retries = 0;
            bool ok = ExecuteItemAction(package);
            FireEnd(package.Kind, null, ok);
            if (TryAdvanceTreeStep()) return;
            CurrentPhase = PackagePhase.Holding;
            return;
        }
        if (package.Kind is PackageProcedureKind.Say or PackageProcedureKind.Dialogue)
        {
            _retries = 0;
            PackageActions.PlaySpeech(_puppet, package, AnchorNode);
            FireEnd(package.Kind, null, true);
            if (TryAdvanceTreeStep()) return;
            CurrentPhase = PackagePhase.Holding;
            return;
        }
        if (package.Kind is PackageProcedureKind.LockDoors or PackageProcedureKind.UnlockDoors)
        {
            _retries = 0;
            bool changed = _actions.ExecuteDoor(_puppet, package, AnchorNode);
            FireEnd(package.Kind, null, changed);
            if (TryAdvanceTreeStep()) return;
            CurrentPhase = PackagePhase.Holding;
            return;
        }
        if (package.Kind == PackageProcedureKind.GuardArea)
        {
            _retries = 0;
            CurrentPhase = PackagePhase.Holding;
            return;
        }
        CurrentPhase = PackagePhase.Holding;
        if (package.Kind is not (PackageProcedureKind.Sleep or PackageProcedureKind.Eat or PackageProcedureKind.Sit or PackageProcedureKind.UseIdleMarker))
        {
            _retries = 0;
            bool activated = package.Kind == PackageProcedureKind.Activate && Activate(package);
            FireEnd(package.Kind, null, activated);
            if (!TryAdvanceTreeStep() && package.Kind == PackageProcedureKind.Travel)
                return;
            return;
        }
        var pose = package.Kind == PackageProcedureKind.Sleep ? NpcLocoState.Sleep
            : package.Kind is PackageProcedureKind.Eat or PackageProcedureKind.UseIdleMarker ? NpcLocoState.Use
            : NpcLocoState.Sit;
        var seat = TakeSeat(package, pose);
        FireEnd(package.Kind, seat, false);
        if (seat == PackageSeatOutcome.NoSeat)
        {
            Block("every slot of the furniture is taken or out of reach");
            return;
        }
        if (package.Kind == PackageProcedureKind.Eat)
            PackageActions.TryConsumeFood(_puppet, Actor);
        _retries = 0;
        if (_markerIdles.Settle(MarkerStage, seat, package.Kind, pose, Actor.RefKey, package.Id) is { } note) GD.Print(note);
        if (package.Sit is { ActualSeconds: > 0f } sit)
        {
            _waitRemainingSeconds = sit.ActualSeconds;
            CurrentPhase = PackagePhase.Dwell;
            _timer = Math.Min(sit.ActualSeconds, EscortCheckSeconds);
        }
    }

    private bool ExecuteItemAction(ActivePackage package)
    {
        if (package.ItemAction is not { } action) return false;
        if (AnchorNode(action.Target ?? package.Anchor) is { } targetNode && GodotObject.IsInstanceValid(targetNode))
        {
            ScriptRuntimeAccess.Of(_puppet)?.Activate(targetNode, _puppet);
            return true;
        }
        if (action.Consume && action.FormKey is { } itemKey
            && ScriptRuntimeAccess.Of(_puppet)?.Session?.Services?.Inventory is { } inv
            && inv.GetItemCount(Actor.RefKey, itemKey) > 0)
        {
            return inv.RemoveItem(Actor.RefKey, itemKey, Math.Max(1, action.Count), silent: true);
        }
        return false;
    }

    private void FireEnd(PackageProcedureKind kind, PackageSeatOutcome? seat, bool activated)
    {
        if (_fragments.Arrive(kind, seat, activated) is not { } end) return;
        _greet.Ended();
        PackageFragmentRunner.Fire(_puppet, Actor.RefKey, end.Package, end.Kind);
    }

    private bool Activate(ActivePackage package)
    {
        if (package.OnSelf) NpcPowerArmor.Exit(_puppet, Actor.RefKey);
        else if (AnchorNode(package.Anchor) is not { } target)
        {
            Note($"{package.Id} has nothing loaded to activate.");
            return false;
        }
        else if (NpcPowerArmor.IsFrame(target))
        {
            if (!NpcPowerArmor.Enter(Actor.RefKey, target))
            {
                Note($"{package.Id} could not enter the power armor frame {target.Name}.");
                return false;
            }
        }
        else ScriptRuntimeAccess.Of(_puppet)?.Activate(target, _puppet);
        _selection.Force();
        return true;
    }

    private Vector3? PositionOf(PackageAnchor anchor) =>
        PackageAnchorResolver.ResolvePosition(GetTree().Root, _editorLocation, Actor.RefKey, anchor, this);

    private Node3D? AnchorNode(PackageAnchor? anchor) =>
        anchor != null && PackageAnchorResolver.AnchorRefKey(Actor.RefKey, anchor, this) is { } key ? PackageRefIndex.Find(GetTree().Root, key) : null;

    private PackageSeatOutcome TakeSeat(ActivePackage package, NpcLocoState pose) =>
        AnchorNode(package.Anchor) is { } node && NpcPowerArmor.IsFrame(node)
            ? ClimbInto(node) ? PackageSeatOutcome.Seated : PackageSeatOutcome.NoSeat
            : _seating.TrySeat(_puppet, GetTree().Root, package, new PackageSeating.SeatRequest(Actor.RefKey, _occupant, pose, Locomotion(), EvictSeat));

    private bool ClimbInto(Node3D frame)
    {
        if (!NpcPowerArmor.Enter(Actor.RefKey, frame)) return false;
        _selection.Force();
        return true;
    }

    public bool SnapInto(Node3D furniture) =>
        NpcPowerArmor.IsFrame(furniture) ? ClimbInto(furniture) : _seating.TrySeat(_puppet, furniture, new PackageSeating.SeatRequest(Actor.RefKey, _occupant, PackageSeating.SnapPose(FurnitureLookup.Of(furniture)?.Use ?? FurnitureUse.None), Locomotion(), EvictSeat, () =>
        {
            Reevaluate();
            ApplyDueSelection();
            _movement.Stop(_puppet);
            _seating.Reset(_puppet, _occupant, false);
            CurrentPhase = PackagePhase.None;
        })) == PackageSeatOutcome.Seated;

    private void RaiseSeat(Node3D furniture, bool sat)
    {
        if (!GodotObject.IsInstanceValid(_puppet) || !GodotObject.IsInstanceValid(furniture)) return;
        var runtime = ScriptRuntimeAccess.Of(_puppet);
        if (sat) runtime?.SatDown(_puppet, furniture);
        else runtime?.StoodUp(_puppet, furniture);
    }

    private void RaisePackageChange(string? started)
    {
        var ended = _announced;
        _announced = started;
        if (ended == started || !GodotObject.IsInstanceValid(_puppet) || ScriptRuntimeAccess.Of(_puppet)?.Session is not { } session
            || ScriptRuntimeAccess.OwnerOf?.Invoke(_puppet, out var owner) != true) return;
        Callable.From(() => { session.PackageChanged(owner, ended, started); }).CallDeferred();
    }

    private void EvictSeat()
    {
        StopPackage();
        _selection.Force();
    }

    private void RestoreSeat() => _seating.Restore(_puppet, _occupant, _puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.IsInsideTree() && NpcPuppetMeta.IsAlive(_puppet));

    private void AdvanceTick(float delta)
    {
        if (CurrentPhase is PackagePhase.Holding or PackagePhase.Dwell && Current is { } held && MarkerStage.Replay(_markerIdles, delta, held.Id) is { } replayNote) GD.Print(replayNote);
        bool leading = CurrentPhase == PackagePhase.ToAnchor && Current?.Kind == PackageProcedureKind.Escort;
        bool following = CurrentPhase == PackagePhase.ToAnchor && (Current?.Kind == PackageProcedureKind.Follow || Current?.Kind == PackageProcedureKind.Accompany);
        if (!leading && !following && CurrentPhase is not (PackagePhase.Dwell or PackagePhase.Blocked or PackagePhase.Waiting)) return;
        if (CurrentPhase == PackagePhase.Dwell && Current is { Kind: PackageProcedureKind.Wait } waitPkg)
        {
            var wait = waitPkg.Wait ?? new PackageWaitData(0f, false);
            bool done;
            if (wait.GameHours)
                done = Clock() is { } clock && (clock.TotalHours - _waitStartGameHours) >= wait.Seconds;
            else
            {
                _waitRemainingSeconds -= delta;
                done = _waitRemainingSeconds <= 0f;
            }
            if (done)
            {
                FireEnd(waitPkg.Kind, null, true);
                if (!TryAdvanceTreeStep()) CurrentPhase = PackagePhase.Holding;
            }
            return;
        }
        if (CurrentPhase == PackagePhase.Dwell && Current is { Kind: PackageProcedureKind.Sit, Sit.ActualSeconds: > 0f } sitPkg)
        {
            _waitRemainingSeconds -= delta;
            if (_waitRemainingSeconds <= 0f)
            {
                if (!TryAdvanceTreeStep()) CurrentPhase = PackagePhase.Holding;
                return;
            }
        }
        if (!PackageRecheckPolicy.Due(ref _timer, delta, EscortCheckSeconds)) return;
        if (leading)
        {
            _timer = EscortCheckSeconds;
            if (EscortMustWait(Current!, _home)) WaitForEscortee();
        }
        else if (following) AdvanceFollow();
        else if (CurrentPhase != PackagePhase.Dwell) Begin();
        else if (Current is { Kind: PackageProcedureKind.Headtrack or PackageProcedureKind.KeepAnEyeOn } tracking)
        {
            if (AnchorNode(tracking.Headtrack?.Target ?? tracking.Anchor) is { } targetNode && GodotObject.IsInstanceValid(targetNode))
            {
                ActorIkModifier.SetLookAt(_puppet, targetNode);
                NpcAnimation.TurnTo(_puppet, targetNode.GlobalPosition, out _);
                _headtrackActive = true;
            }
            _timer = EscortCheckSeconds;
        }
        else if (Current is { Weapon: { } use } armed)
        {
            var targetActor = armed.Aim is { } aimActor ? ResolveTargetActor(aimActor) : null;
            var aimPos = targetActor is not null && GodotObject.IsInstanceValid(targetActor.Node)
                ? targetActor.Node.GlobalPosition
                : armed.Aim is { } aim ? PositionOf(aim) : null;
            _timer = _weapon.Step(_puppet, Actor, use, aimPos, targetActor);
            if (_weapon.Completed)
            {
                FireEnd(armed.Kind, null, true);
                if (!TryAdvanceTreeStep()) CurrentPhase = PackagePhase.Holding;
            }
        }
        else if (Current?.Kind == PackageProcedureKind.UseMagic)
        {
            if ((_magicCooldown -= Math.Max(delta, EscortCheckSeconds)) <= 0f)
            {
                bool cast = PackageActions.CastMagic(_puppet, Actor, Current, this, AnchorNode);
                _magicCooldown = 1.5f;
                FireEnd(Current.Kind, null, cast);
                if (!TryAdvanceTreeStep()) CurrentPhase = PackagePhase.Holding;
            }
            _timer = EscortCheckSeconds;
        }
        else if (Current?.Kind == PackageProcedureKind.Patrol) AdvancePatrol();
        else if (Current?.Kind == PackageProcedureKind.Follow || Current?.Kind == PackageProcedureKind.Accompany) AdvanceFollow();
        else Roam();
    }

    private void Fly(float delta)
    {
        if (!GodotObject.IsInstanceValid(_puppet)) return;
        if (ActorMountState.Current.RouteOf(Actor.RefKey) is not null && ActorMountState.Current.AllowsFlying(Actor.RefKey))
        {
            VertibirdFlightController.TickMount(_puppet, Actor.RefKey, delta);
            return;
        }
        if (Current is not { Flight: { } flight } package || CurrentPhase is not (PackagePhase.ToAnchor or PackagePhase.Holding)) return;
        if (!ActorMountState.Current.AllowsFlying(Actor.RefKey)) return;
        if ((package.Anchor is { } anchor ? PositionOf(anchor) : _home) is not { } center)
            Note($"{package.Id}: its flight target is not loaded, so the flyer waits.");
        else if (_flight.Step(_puppet, flight, center, delta) && CurrentPhase == PackagePhase.ToAnchor)
            Arrive();
    }

    private void AdvancePatrol()
    {
        if (Current is not { } package) return;
        var keyword = package.Anchor?.LinkedKeyword;
        var originKey = _patrolOriginKey ?? _patrolStartKey;
        if (package.Patrol is { } patrol && PackageTreeConditions.PatrolFinished(
                patrol.Repeatable, _patrolNodeKey, originKey,
                key => PackageAnchorResolver.ResolveLinkedRef(key, keyword)))
        {
            CompletePatrol(package);
            return;
        }
        string? nextKey = _patrolNodeKey is not null ? PackageAnchorResolver.ResolveLinkedRef(_patrolNodeKey, keyword) : null;
        if (nextKey is null && _patrolStartKey is not null && !string.Equals(_patrolNodeKey, _patrolStartKey, StringComparison.OrdinalIgnoreCase))
            nextKey = _patrolStartKey;
        if (nextKey is not null)
        {
            var resolved = PackageAnchorResolver.ResolveTarget(
                GetTree().Root, _puppet.GlobalPosition, _puppet.GetWorld3D(),
                _editorLocation, Actor.RefKey, package.Id, new PackageAnchor(RefKey: nextKey, LinkedKeyword: keyword), this);
            if (resolved.Status == AnchorTargetStatus.Waiting)
            {
                EndMarkerIdle();
                _patrolNodeKey = nextKey;
                NoteTrip(resolved);
                if (CurrentPhase != PackagePhase.ToAnchor) HoldForReason(resolved.Reason);
                return;
            }
            if (resolved.Status == AnchorTargetStatus.Resolved && resolved.Position is { } to)
            {
                EndMarkerIdle();
                bool alreadyAtPoint = _puppet.GlobalPosition.DistanceTo(to) <= NavMapState.ReachTolerance;
                if (alreadyAtPoint || WalkTo(to, PackagePhase.Roam))
                {
                    _patrolNodeKey = nextKey;
                    _home = to;
                    if (alreadyAtPoint || CurrentPhase != PackagePhase.Roam)
                        _timer = MarkerStage.StopAtPatrolPoint(_markerIdles, _patrolNodeKey, package.Id, EscortCheckSeconds);
                    return;
                }
            }
        }
        Roam();
    }

    private void CompletePatrol(ActivePackage package)
    {
        FireEnd(package.Kind, null, false);
        if (FinishedPatrolPolicy.IsFinishedNonRepeatable(package.Kind, package.Patrol))
        {
            _completedPatrolId = package.Id;
            _completedPatrolMinute = Clock() is { } clock ? (long)Math.Floor(clock.TotalHours * 60.0) : _selection.CurrentMinute;
            _selection.Force();
            ApplyDueSelection();
            return;
        }
        CurrentPhase = PackagePhase.Holding;
        _timer = EscortCheckSeconds;
    }

    private void AdvanceFollow()
    {
        if (Current is not { } package)
        {
            _timer = EscortCheckSeconds;
            return;
        }
        var resolved = package.Anchor is null ? default : PackageAnchorResolver.ResolveTarget(
            GetTree().Root, _puppet.GlobalPosition, _puppet.GetWorld3D(),
            _editorLocation, Actor.RefKey, package.Id, package.Anchor, this);
        if (resolved.Status == AnchorTargetStatus.Waiting)
        {
            NoteTrip(resolved);
            if (CurrentPhase != PackagePhase.ToAnchor) HoldForReason(resolved.Reason);
            return;
        }
        float minFollow = package.Follow?.MinRadiusMeters ?? package.RadiusMeters;
        float maxFollow = package.Follow?.MaxRadiusMeters ?? 0f;
        if (resolved.Status == AnchorTargetStatus.Resolved && resolved.Position is { } to)
        {
            float dist = (float)_puppet.GlobalPosition.DistanceTo(to);
            if (!PackageTreeConditions.FollowShouldMove(dist, minFollow))
            {
                if (CurrentPhase == PackagePhase.ToAnchor)
                {
                    _movement.PauseAndRelease(_puppet);
                    CurrentPhase = PackagePhase.Dwell;
                }
                _followRunning = false;
                _home = to;
                _timer = EscortCheckSeconds;
                return;
            }
            bool runToCatchUp = package.Run || PackageTreeConditions.FollowShouldRun(dist, maxFollow);
            if (PackageTreeConditions.FollowNeedsRepath(CurrentPhase == PackagePhase.ToAnchor, _movement.IsMoving, _followRunning, runToCatchUp, (float)to.DistanceTo(_home), NavMapState.ReachTolerance))
            {
                if (WalkTo(to, PackagePhase.ToAnchor, forceRun: runToCatchUp))
                {
                    _followRunning = runToCatchUp;
                    _home = to;
                    return;
                }
            }
        }
        _timer = EscortCheckSeconds;
    }

    private void Roam()
    {
        if (Current is not { } package) return;
        var routine = RoutineOf(package);
        var due = routine?.Activity is { } activity ? activity == SandboxActivity.Sleep ? NpcLocoState.Sleep : NpcLocoState.Sit : (NpcLocoState?)null;
        if (SeatSlot >= 0 && _seating.SeatPose == due) return;
        bool called = due is { } pose && HasSpot(package, routine, pose);
        bool inBed = SeatSlot >= 0 && _seating.InBed;
        bool holding = SeatSlot >= 0 || _markerIdles.Holding;
        if (holding && !called && !inBed && Within(_stay)) return;
        if (package.Sandbox is { AllowWandering: false } && SeatSlot >= 0 && !inBed && !called) return;
        EndMarkerIdle();
        if (holding && package.Sandbox is { AllowWandering: true }) _wander = StepPeriod(package, SandboxStep.Wandering);
        if (package.Kind == PackageProcedureKind.Sandbox && SeatSlot >= 0) { if (_seating.TryRequestSandboxExit()) return; RestoreSeat(); RoamWalk(); return; }
        if (package.Kind == PackageProcedureKind.Sandbox && (called || !Within(_wander)) && TryVisitSandboxSpot(package)) return;
        RoamWalk();
    }

    private bool Within((double From, double Until) period) =>
        Clock() is { } clock && clock.TotalHours >= period.From && clock.TotalHours < period.Until;

    private (double From, double Until) StepPeriod(ActivePackage package, SandboxStep step)
    {
        if (Clock() is not { } clock || SandboxRoutine.Steps is not { } rules) return default;
        float energy = package.Sandbox?.Energy ?? ServicesNpcCombatRuntimePort.ReadEnergy(Actor.NpcKey) ?? 0;
        return (clock.TotalHours, clock.TotalHours + rules.Hours(step, energy, Random.Shared.NextDouble()));
    }

    private SandboxStep StepOf(PackageSeating.SandboxSpot spot, ActivePackage package) =>
        spot.MarkerKey is not null ? SandboxStep.IdleMarker : spot.Request.Pose switch
        {
            NpcLocoState.Sleep => SandboxStep.Sleeping,
            NpcLocoState.Sit => RoutineOf(package)?.Activity is null or SandboxActivity.Sleep ? SandboxStep.Sitting : SandboxStep.EatSitting,
            _ => SandboxStep.Furniture,
        };

    private SandboxNow? RoutineOf(ActivePackage package)
    {
        if (package.Kind != PackageProcedureKind.Sandbox || package.Sandbox is not { } sandbox
            || SandboxRoutine.Now(NpcPuppetMeta.SeedFor(Actor.RefKey), Clock()) is not { } now) return null;
        bool allowed = now.Activity == SandboxActivity.Sleep ? sandbox.AllowSleeping : sandbox.AllowEating;
        return allowed ? now : new SandboxNow(null);
    }

    private bool HasSpot(ActivePackage package, SandboxNow? routine, NpcLocoState pose) =>
        PackageSeating.PickSandboxSpot(_puppet, _home, package, SandboxRequest(), routine) is { MarkerKey: null } spot && spot.Request.Pose == pose;

    private PackageSeating.SeatRequest SandboxRequest() => new(Actor.RefKey, _occupant, NpcLocoState.Use, Locomotion(), EvictSeat);

    private bool TryVisitSandboxSpot(ActivePackage package)
    {
        if (PackageSeating.PickSandboxSpot(_puppet, _home, package, SandboxRequest(), RoutineOf(package)) is not { } spot) return false;
        CurrentPhase = PackagePhase.Roam;
        void Arrived() => UseSandboxSpot(package, spot, reached: true);
        void Failed() => UseSandboxSpot(package, spot, reached: false);
        if (!_movement.WalkTo(_puppet, spot.Node.GlobalPosition, Profile, Arrived, Failed, package.Run)) Failed();
        return true;
    }

    private void UseSandboxSpot(ActivePackage package, PackageSeating.SandboxSpot spot, bool reached)
    {
        if (Current != package || CurrentPhase != PackagePhase.Roam) return;
        Locomotion()?.SetVelocity(Vector3.Zero);
        CurrentPhase = PackagePhase.Dwell;
        bool stays = (package.Sandbox is not { OwnedRefsOnly: true } || GodotObject.IsInstanceValid(spot.Node) && ActorOwnership.Owns(spot.Node, _puppet, Actor.RefKey)) && _seating.Occupy(_puppet, spot, reached, key => MarkerStage.Visit(_markerIdles, key, package.Id));
        var dwell = spot.MarkerKey is null ? 0f : _markerIdles.DwellSeconds;
        if (stays) _stay = StepPeriod(package, StepOf(spot, package));
        _timer = !stays ? EscortCheckSeconds : dwell > 0f ? dwell : RetrySeconds * 2f;
    }

    private void EndMarkerIdle() => MarkerStage.End(_markerIdles);

    private void RoamWalk()
    {
        if (Current is { } package && _movement.TryRoam(_puppet, _home, package, Profile, OnArrived, OnFailed)) CurrentPhase = PackagePhase.Roam;
        else _timer = Current?.Sandbox is { AllowWandering: false } ? RetrySeconds * 2f : EscortCheckSeconds;
    }

    private bool WalkTo(Vector3 target, PackagePhase phase, bool forceRun = false)
    {
        if (_movement.WalkTo(_puppet, target, Profile, OnArrived, OnFailed, forceRun || Current?.Run == true))
        {
            CurrentPhase = phase;
            _timer = EscortCheckSeconds;
            return true;
        }
        return TryDoorTripWalk(target, phase, forceRun);
    }

    private bool TryDoorTripWalk(Vector3 target, PackagePhase phase, bool forceRun = false)
    {
        if (Current?.Anchor is not { } anchor) return false;
        var key = PackageAnchorResolver.AnchorRefKey(Actor.RefKey, anchor, this);
        if (string.IsNullOrWhiteSpace(key)) return false;
        var runSpeed = forceRun || Current?.Run == true;
        var locomotion = _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
        var speed = runSpeed ? locomotion?.RunSpeed ?? NavWalker.DefaultSpeed : locomotion?.WalkSpeed ?? NavWalker.DefaultSpeed;
        if (NpcDoorTrip.Ensure(_puppet).StartToRef(key, target, Profile, speed, OnDoorTripArrived, OnDoorTripFailed))
        {
            CurrentPhase = phase;
            _timer = EscortCheckSeconds;
            return true;
        }
        return false;
    }

    private void OnArrived()
    {
        if (CurrentPhase is not (PackagePhase.ToAnchor or PackagePhase.Roam)) return;
        Locomotion()?.SetVelocity(Vector3.Zero);
        if (_flee.ContinueAfterArrival(Current, this)) return;
        Arrive();
    }

    private void OnFailed()
    {
        if (CurrentPhase is not (PackagePhase.ToAnchor or PackagePhase.Roam)) return;
        Locomotion()?.SetVelocity(Vector3.Zero);
        Block("the walker could not reach the target");
    }

    private void Note(string message) => _selection.NoteOnce(Actor.RefKey, message);

    private NpcLocomotion? Locomotion() => _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);

    private void StopPackage(bool notify = true)
    {
        _seating.Reset(_puppet, _occupant, _puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.IsInsideTree() && NpcPuppetMeta.IsAlive(_puppet), notify);
        if (_puppet != null && GodotObject.IsInstanceValid(_puppet)) NpcDoorTrip.Of(_puppet)?.Stop();
        _movement.Stop(_puppet);
        EndMarkerIdle();
        _weapon.Stop(_puppet);
        _actions.StopConcurrent(_puppet);
        ClearHeadtrack();
        _flight.End(_puppet);
        _treeCursor.Reset();
        _waitRemainingSeconds = 0f;
        _guardWarnElapsed = 0f;
        _guardIntruderKey = null;
        Current = _selected = null;
        _stay = _wander = default;
        CurrentPhase = PackagePhase.None;
        BlockReason = "";
        _retries = 0;
        _patrolStartKey = _patrolOriginKey = _tripNotedFor = _patrolNodeKey = null;
        _escortWaiting = false;
        _resetAi = false;
        _followRunning = false;
        _crimeFlee = null;
        _crimeFleeFaction = null;
        if (!notify) _fragments.Quiet();
        _intruding = false;
        _greet.Reset();
        _flee.Reset();
        _place = false;
    }
}
