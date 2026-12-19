using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Scenes;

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
    public ulong Occupant => _occupant;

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
    private Vector3 _home;
    private Vector3? _editorLocation;
    private int _retries;
    private ulong _occupant;
    private ActivePackage? _selected;
    private string? _patrolStartKey;
    private string? _patrolNodeKey;
    private string? _tripNotedFor;
    private readonly PackageGreetAct _greet = new();
    private bool _escortWaiting;
    private float _guardTimer;
    private bool _intruding;
    private bool _place;
    private string? _announced;
    private string? _completedPatrolId;
    private long _completedPatrolMinute = long.MinValue;

    static PackageRunner() => NpcSnapshots.SleepProbe = puppet =>
        puppet.GetNodeOrNull<PackageRunner>(NodeName) is { } runner && NpcSnapshots.Asleep(runner.Current, runner.CurrentPhase);

    internal Vector3? EditorLocation => _editorLocation;

    public void Reevaluate() => _selection.Force();

    public PackageMotion MotionOf(ActivePackage package)
    {
        if (_selected != package) return PackageMotion.NotStarted;
        if (_seating.ExitPending || Current?.Then != null) return PackageMotion.Moving;
        if (CurrentPhase == PackagePhase.Waiting && BlockReason == EscortWaitReason
            && package.Escortee is { } led && PackageAnchorResolver.AnchorRefKey(Actor.RefKey, led, this) is { } who
            && LiveFactionOwner.IsPlayer(RuntimeFormKey.Normalize(who) ?? who))
            return PackageMotion.HeldForPlayer;
        return CurrentPhase is PackagePhase.ToAnchor or PackagePhase.Blocked or PackagePhase.Waiting ? PackageMotion.Moving : PackageMotion.Settled;
    }

    public void RestartAfterLoad()
    {
        StopPackage(notify: false);
        _announced = null;
        _selection.ResetClock();
        _selection.ResetNoted();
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

    public override void _EnterTree()
    {
        _puppet = GetParent<Node3D>();
        _occupant = _puppet.GetInstanceId();
        _seating.Sat = furniture => RaiseSeat(furniture, sat: true);
        _seating.Left = furniture => RaiseSeat(furniture, sat: false);
        _editorLocation ??= _puppet.GlobalPosition;
        _selection.ResetOnEnter();
    }

    public override void _ExitTree()
    {
        NpcPowerArmor.Release(_puppet, Actor.RefKey);
        StopPackage(notify: false);
    }

    public override void _Process(double delta) => Tick(delta);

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
        AdvanceTick((float)delta);
        _flee.Step(Current, CurrentPhase, (float)delta, this);
        Fly((float)delta);
        WatchGuardedArea((float)delta);
        WatchPlayerBarks((float)delta);
        _movement.FeedLocomotion(_puppet);
    }

    private bool CanRunTick(IScriptRuntime? runtime, ActorCombat? combat)
    {
        bool aiDisabled = runtime?.ActorRuntimeOverlay is { AnyAiDisabled: true } overlay && !overlay.IsAiEnabled(Actor.RefKey);
        bool down = combat?.State is { IsDead: true } or { Unconscious: true };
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

    private bool IsExternallyHeld(bool down) =>
        ActorCombat.IsPairedLocked(_puppet)
        || !NpcPuppetMeta.IsCrowdActive(_puppet) || down
        || NpcPuppetMeta.IsCompanionControlling(_puppet)
        || NpcPuppetMeta.IsCombatControlling(_puppet);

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
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return;
        var center = guard.Area is { } area ? PositionOf(area) : _puppet.GlobalPosition;
        var inside = center is { } at && player.GlobalPosition.DistanceTo(at) <= guard.RadiusMeters;
        _intruding = PackageTreeConditions.GuardWarned(_intruding, inside, () =>
        {
            if (PlayerOwnership.Rank(guard.Suspect) < 0) return false;
            NpcAnimation.TurnTo(_puppet, player.GlobalPosition, out _);
            _puppet.GetNodeOrNull<ActorPerception>(ActorPerception.NodeName)?.Notice(player.GlobalPosition, ActorRegistry.Player.RefKey);
            return NpcDialogue.TryBark(_puppet, BarkKind.Intruder, NpcDialogue.BarkClockSeconds);
        });
    }

    private float _barkCheckTimer;
    private float _idleTimer;
    private bool _wasNearPlayer;

    private void WatchPlayerBarks(float delta)
    {
        _barkCheckTimer += delta;
        if (_barkCheckTimer < BarkCheckSeconds) return;
        float dt = _barkCheckTimer;
        _barkCheckTimer = 0f;
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return;
        var settings = NpcDialogue.CameraSettings;
        double distSq = _puppet.GlobalPosition.DistanceSquaredTo(player.GlobalPosition);
        double proxRange = settings.ProximityRangeValue;
        if (proxRange > 0 && distSq <= proxRange * proxRange)
        {
            if (!_wasNearPlayer)
            {
                _wasNearPlayer = true;
                if (Current?.Hellos != false) NpcDialogue.TryBark(_puppet, BarkKind.Proximity, NpcDialogue.BarkClockSeconds);
            }
        }
        else if (_wasNearPlayer)
        {
            if (Current?.Hellos != false) NpcDialogue.TryBark(_puppet, BarkKind.Goodbye, NpcDialogue.BarkClockSeconds);
            _wasNearPlayer = false;
        }
        if (CurrentPhase is not (PackagePhase.Holding or PackagePhase.Dwell)) return;
        if (Current is { } held && _greet.Step(this, Actor.RefKey, _puppet, held) is { } near && !WalkTo(near, PackagePhase.ToAnchor)) Block("the walker could not reach the player");
        if (Current?.IdleChatter == false) return;
        double idleRange = settings.IdleRangeValue;
        if (distSq > idleRange * idleRange) return;
        _idleTimer += dt;
        if (_idleTimer < settings.IdleCooldownValue) return;
        _idleTimer = 0f;
        NpcDialogue.TryBark(_puppet, BarkKind.Idle, NpcDialogue.BarkClockSeconds);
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
        if (Clock() is not { } clock) return;
        long minute = (long)Math.Floor(clock.TotalHours * 60.0);
        if (_completedPatrolId is not null && _completedPatrolMinute != minute)
        {
            _completedPatrolId = null;
            _completedPatrolMinute = long.MinValue;
            _selection.Force();
        }
        _selection.ExcludedPackageId = FinishedPatrolPolicy.ExcludedId(_completedPatrolId, _completedPatrolMinute, minute);
        if (_selection.TryRefresh(this, _editorLocation, Actor, Source, clock, out var next, _place))
        {
            if (FinishedPatrolPolicy.ShouldBlock(_completedPatrolId, _completedPatrolMinute, next, minute)) next = null;
            ApplySelection(next);
        }
    }

    private void ApplySelection(ActivePackage? next)
    {
        if (!PackagePlacementPolicy.Keeps(_selected, next)) _place = false;
        if (next == _selected)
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
        _flee.Reset();
        _greet.PackageChanged();
        Current = _selected = next;
        PackageFragmentRunner.Fire(_puppet, Actor.RefKey, _fragments.Switch(next?.Id));
        RaisePackageChange(next?.Id);
        _selection.ResetNoted();
        PackageSelection.LogSelection(Actor.RefKey, next);
        GardenDiagnostics.ReportPackageTransition(Actor.RefKey, previousId, next?.Id ?? "(none)", next?.Kind.ToString());
        if (_seating.TryRequestExit()) return;
        RestoreSeat();
        Begin();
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
        if (BeginFlight(package)) return;
        if (package.Kind == PackageProcedureKind.Flee)
        {
            _flee.Begin(package, this);
            return;
        }
        if (!ResolveTargetOrWait(package, out var target)) return;
        FinishBegin(package, target);
    }

    private bool BeginHeld(ActivePackage package)
    {
        if (package.Kind is not (PackageProcedureKind.Stay or PackageProcedureKind.Unsupported)) return false;
        if (package.Kind == PackageProcedureKind.Unsupported)
        {
            GD.Print($"[Package] {Actor.RefKey}: stub, procedure of {package.Id} is not executed; holding position.");
            GardenDiagnostics.ReportUnsupportedProcedure(Actor.RefKey, package.Id, package.Kind.ToString(), "procedure not executed; holding position");
        }
        CurrentPhase = PackagePhase.Holding;
        _place = false;
        _greet.Step(this, Actor.RefKey, _puppet, package);
        if (PackageBeginRule.EndsOnBegin(package)) FireEnd(package.Kind, null, false);
        return true;
    }

    private bool BeginFlight(ActivePackage package)
    {
        if (package.Flight is not { } flight) return false;
        _home = _puppet.GlobalPosition;
        _flight.Begin(Actor, package.Run);
        CurrentPhase = flight.RingMeters > 0f ? PackagePhase.Holding : PackagePhase.ToAnchor;
        return true;
    }

    private bool ResolveTargetOrWait(ActivePackage package, out Vector3? target)
    {
        target = null;
        _patrolStartKey = null;
        _patrolNodeKey = null;
        if (package.Anchor is not { } anchor)
        {
            if (package.Kind == PackageProcedureKind.Travel && PackageTreeTravel.UnanchoredNote(package.Id, package.StaysPut) is { } gap) Note(gap);
            return true;
        }
        if (package.Kind == PackageProcedureKind.Patrol)
        {
            _patrolStartKey = PackageAnchorResolver.AnchorRefKey(Actor.RefKey, anchor, this);
            _patrolNodeKey = package.Patrol?.StartAtNearest == true ? NearestPatrolNode() : _patrolStartKey;
            _patrolNodeKey ??= _patrolStartKey;
            if (_patrolNodeKey is not null && !string.Equals(_patrolNodeKey, _patrolStartKey, StringComparison.OrdinalIgnoreCase))
                anchor = new PackageAnchor(RefKey: _patrolNodeKey);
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
            if (WalkTo(to, PackagePhase.ToAnchor)) return;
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

    private string? NearestPatrolNode() => PackageTreeConditions.NearestOnChain(
        _patrolStartKey,
        key => PackageAnchorResolver.ResolveLinkedRef(key, null),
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
        if (package.Kind is PackageProcedureKind.Sandbox or PackageProcedureKind.Wander or PackageProcedureKind.Patrol or PackageProcedureKind.Follow or PackageProcedureKind.UseWeapon)
        {
            _retries = 0;
            CurrentPhase = PackagePhase.Dwell;
            _timer = package.Kind == PackageProcedureKind.Patrol ? MarkerStage.StopAtPatrolPoint(_markerIdles, _patrolNodeKey, package.Id, EscortCheckSeconds) : EscortCheckSeconds;
            return;
        }
        CurrentPhase = PackagePhase.Holding;
        if (package.Kind is not (PackageProcedureKind.Sleep or PackageProcedureKind.Eat or PackageProcedureKind.Sit or PackageProcedureKind.UseIdleMarker))
        {
            _retries = 0;
            FireEnd(package.Kind, null, package.Kind == PackageProcedureKind.Activate && Activate(package));
            return;
        }
        var pose = package.Kind switch
        {
            PackageProcedureKind.Sleep => NpcLocoState.Sleep,
            PackageProcedureKind.Eat or PackageProcedureKind.UseIdleMarker => NpcLocoState.Use,
            _ => NpcLocoState.Sit,
        };
        var seat = TakeSeat(package, pose);
        FireEnd(package.Kind, seat, false);
        if (seat == PackageSeatOutcome.NoSeat)
        {
            Block("every slot of the furniture is taken or out of reach");
            return;
        }
        _retries = 0;
        if (_markerIdles.Settle(MarkerStage, seat, package.Kind, pose, Actor.RefKey, package.Id) is { } note) GD.Print(note);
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
        if (!leading && CurrentPhase is not (PackagePhase.Dwell or PackagePhase.Blocked or PackagePhase.Waiting)) return;
        if (!PackageRecheckPolicy.Due(ref _timer, delta, EscortCheckSeconds)) return;
        if (leading)
        {
            _timer = EscortCheckSeconds;
            if (EscortMustWait(Current!, _home)) WaitForEscortee();
        }
        else if (CurrentPhase != PackagePhase.Dwell) Begin();
        else if (Current is { Weapon: { } use } armed) _timer = _weapon.Step(_puppet, Actor, use, armed.Aim is { } aim ? PositionOf(aim) : null);
        else if (Current?.Kind == PackageProcedureKind.Patrol) AdvancePatrol();
        else if (Current?.Kind == PackageProcedureKind.Follow) AdvanceFollow();
        else Roam();
    }

    private void Fly(float delta)
    {
        if (Current is not { Flight: { } flight } package || CurrentPhase is not (PackagePhase.ToAnchor or PackagePhase.Holding)) return;
        if ((package.Anchor is { } anchor ? PositionOf(anchor) : _home) is not { } center)
            Note($"{package.Id}: its flight target is not loaded, so the flyer waits.");
        else if (_flight.Step(_puppet, flight, center, delta) && CurrentPhase == PackagePhase.ToAnchor)
            Arrive();
    }

    private void AdvancePatrol()
    {
        if (Current is not { } package) return;
        if (package.Patrol is { } patrol && PackageTreeConditions.PatrolFinished(
                patrol.Repeatable, _patrolNodeKey, _patrolStartKey,
                key => PackageAnchorResolver.ResolveLinkedRef(key, null)))
        {
            CompletePatrol(package);
            return;
        }
        string? nextKey = _patrolNodeKey is not null ? PackageAnchorResolver.ResolveLinkedRef(_patrolNodeKey, null) : null;
        if (nextKey is null && _patrolStartKey is not null && !string.Equals(_patrolNodeKey, _patrolStartKey, StringComparison.OrdinalIgnoreCase))
            nextKey = _patrolStartKey;
        if (nextKey is not null)
        {
            var resolved = PackageAnchorResolver.ResolveTarget(
                GetTree().Root, _puppet.GlobalPosition, _puppet.GetWorld3D(),
                _editorLocation, Actor.RefKey, package.Id, new PackageAnchor(RefKey: nextKey), this);
            if (resolved.Status == AnchorTargetStatus.Resolved && resolved.Position is { } to)
            {
                EndMarkerIdle();
                _patrolNodeKey = nextKey;
                _home = to;
                if (_puppet.GlobalPosition.DistanceTo(to) <= NavMapState.ReachTolerance || WalkTo(to, PackagePhase.Roam))
                {
                    if (CurrentPhase != PackagePhase.Roam) _timer = MarkerStage.StopAtPatrolPoint(_markerIdles, _patrolNodeKey, package.Id, EscortCheckSeconds);
                    return;
                }
            }
        }
        Roam();
    }

    private void CompletePatrol(ActivePackage package)
    {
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
        float minFollow = package.Follow?.MinRadiusMeters ?? package.RadiusMeters;
        if (resolved.Status == AnchorTargetStatus.Resolved && resolved.Position is { } to
            && PackageTreeConditions.FollowShouldMove((float)_puppet.GlobalPosition.DistanceTo(to), minFollow)
            && WalkTo(to, PackagePhase.ToAnchor))
        {
            _home = to;
            return;
        }
        _timer = EscortCheckSeconds;
    }

    private void Roam()
    {
        if (Current is not { } package) return;
        if (package.Sandbox is { AllowWandering: false } && SeatSlot >= 0 && !_seating.InBed) return;
        EndMarkerIdle();
        if (package.Kind == PackageProcedureKind.Sandbox && SeatSlot >= 0) { if (_seating.TryRequestSandboxExit()) return; RestoreSeat(); RoamWalk(); return; }
        if (package.Kind == PackageProcedureKind.Sandbox && TryVisitSandboxSpot(package)) return;
        RoamWalk();
    }

    private bool TryVisitSandboxSpot(ActivePackage package)
    {
        var request = new PackageSeating.SeatRequest(Actor.RefKey, _occupant, NpcLocoState.Use, Locomotion(), EvictSeat);
        if (PackageSeating.PickSandboxSpot(_puppet, _home, package, request) is not { } spot) return false;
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
        Current = _selected = null;
        CurrentPhase = PackagePhase.None;
        BlockReason = "";
        _retries = 0;
        _patrolStartKey = _tripNotedFor = _patrolNodeKey = null;
        _escortWaiting = false;
        if (!notify) _fragments.Quiet();
        _intruding = false;
        _greet.Reset();
        _flee.Reset();
        _place = false;
    }
}
