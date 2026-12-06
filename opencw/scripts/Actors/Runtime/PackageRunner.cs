using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

public partial class PackageRunner : Node
{
    public const string NodeName = "PackageRunner";
    public const float RetrySeconds = 2f;
    public const int MaxRetries = 5;
    public const float MaxSnapMeters = PackageAnchorResolver.DefaultMaxSnapMeters;
    public const float MaxIndoorSnapMeters = PackageAnchorResolver.DefaultMaxIndoorSnapMeters;
    public const float NearbyAnchorMeters = PackageAnchorResolver.DefaultNearbyAnchorMeters;

    public IPackageSource Source { get; private set; } = null!;
    public ActorIdentity Actor { get; private set; } = null!;
    public Func<GameClock?> Clock { get; set; } = () => EnvironmentController.Active?.Clock;
    public ActivePackage? Current { get; private set; }
    public PackagePhase Phase { get; private set; }
    public NavProfile? Profile { get; private set; }
    public string BlockReason { get; private set; } = "";
    public int Retries => _retries;
    public int SeatSlot => _seating.SeatSlot;
    public Func<ActivePackage, NpcLocoState, SeatResult>? SeatSource { get; set; }
    public ulong Occupant => _occupant;

    public enum SeatResult { NoFurniture, NoSeat, Seated }

    private readonly HashSet<string> _failures = new();
    private readonly PackageSeating _seating = new();
    private Node3D _puppet = null!;
    private PackageMovement _movement = null!;
    private long _minute = long.MinValue;
    private int _questRevision;
    private int _overrideRevision;
    private long _assignmentRevision;
    private float _timer;
    private Vector3 _home;
    private Vector3? _editorLocation;
    private bool _noted;
    private PackagePhase _tracedPhase = PackagePhase.None;
    private int _retries;
    private bool _forced;
    private ulong _occupant;

    public void Reevaluate() => _forced = true;

    /* Requires: called before the load moves the puppet, because Stop restores the pre-seat transform; the next tick selects again from the loaded quest state. */
    public void RestartAfterLoad()
    {
        Stop();
        _minute = long.MinValue;
        _noted = false;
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
        _editorLocation ??= _puppet.GlobalPosition;
        _minute = long.MinValue;
        _questRevision = 0;
        _overrideRevision = 0;
    }

    public override void _ExitTree() => Stop();

    public override void _Process(double delta) => Tick(delta);

    public void Tick(double delta)
    {
        if (!IsInsideTree()) return;
        if (!NpcCrowdBudget.IsActive(_puppet) || CompanionFollower.Controls(_puppet) || NpcCombatDriver.Controls(_puppet))
        {
            if (Current != null || _movement.HasWalker) Stop();
            _minute = long.MinValue;
            return;
        }
        if (Clock() is { } clock)
        {
            long minute = (long)Math.Floor(clock.TotalHours * 60.0);
            var runtime = PapyrusRuntime.Find(this);
            int revision = runtime?.QuestRevision ?? 0;
            int overrides = runtime?.SceneHost?.Overrides.Revision ?? 0;
            long assignments = SettlerAssignments.Current.Revision;
            if (minute != _minute || revision != _questRevision || overrides != _overrideRevision || assignments != _assignmentRevision || _forced)
            {
                _forced = false;
                _minute = minute;
                _questRevision = revision;
                _overrideRevision = overrides;
                _assignmentRevision = assignments;
                Reselect(clock);
            }
        }
        if (_seating.FinishPendingExit())
        {
            RestoreSeat();
            Begin();
        }
        Advance((float)delta);
        _movement.FeedLocomotion(_puppet);
    }

    public string StatusLine()
    {
        var anchor = Current?.Anchor is { } a ? $"ref={a.RefKey} editorLocation={a.EditorLocation}" : "none";
        var nav = Phase switch
        {
            PackagePhase.Blocked => $"blocked retry {_retries}/{MaxRetries} ({BlockReason})",
            PackagePhase.Unreachable => $"unreachable after {MaxRetries} retries ({BlockReason})",
            PackagePhase.Waiting => $"waiting ({BlockReason})",
            _ => _movement.IsMoving ? "walking" : "idle",
        };
        return $"phase={Phase} package={Current?.Id ?? "none"} kind={Current?.Kind} anchor={anchor} home={_home} nav={nav} seatSlot={SeatSlot}";
    }

    private void Reselect(GameClock clock)
    {
        ActivePackage? next = null;
        try
        {
            var assignments = SettlerAssignments.Current;
            var root = GetTree().Root;
            next = PapyrusRuntime.Find(this)?.SceneHost?.Overrides.Of(Actor.RefKey)
                ?? SettlerAssignmentPolicy.Apply(Source.Active(Actor, clock),
                    assignments.WorkObjectOf(Actor.RefKey), assignments.BedOf(Actor.RefKey),
                    key => PackageAnchorResolver.ResolvePosition(root, _editorLocation, Actor.RefKey, new PackageAnchor(RefKey: key), this) != null);
        }
        catch (Exception ex)
        {
            if (_failures.Add($"{ex.GetType().Name}: {ex.Message}")) GD.PrintErr($"[Package] {Actor.RefKey}: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        if (next == Current)
        {
            if (Phase != PackagePhase.Unreachable) return;
            _retries = 0;
            Begin();
            return;
        }
        _retries = 0;
        _movement.PauseAndRelease(_puppet);
        Current = next;
        _noted = false;
        GD.Print($"[Package] {Actor.RefKey}: selected " + (next is null ? "none (no package applies or the list is undecided)"
            : $"{next.Id} kind={next.Kind} procedure={next.Procedure} anchor={(next.Anchor is null ? "none" : $"ref={next.Anchor.RefKey} pos={next.Anchor.Position} editorLocation={next.Anchor.EditorLocation}")} radius={next.RadiusMeters}"));
        if (_seating.TryRequestExit()) return;
        RestoreSeat();
        Begin();
    }

    private void Begin()
    {
        BeginCore();
        if (Phase == _tracedPhase) return;
        _tracedPhase = Phase;
        GD.Print($"[Package] {Actor.RefKey}: {StatusLine()}");
    }

    private void BeginCore()
    {
        Phase = PackagePhase.None;
        if (Current is not { } package) return;
        if (package.Kind is PackageProcedureKind.Stay or PackageProcedureKind.Unsupported)
        {
            if (package.Kind == PackageProcedureKind.Unsupported) GD.Print($"[Package] {Actor.RefKey}: stub, procedure of {package.Id} is not executed; holding position.");
            Phase = PackagePhase.Holding;
            return;
        }
        Vector3? target = null;
        if (package.Anchor != null)
        {
            var resolved = PackageAnchorResolver.ResolveTarget(
                GetTree().Root, _puppet.GlobalPosition, _puppet.GetWorld3D(),
                _editorLocation, Actor.RefKey, package.Id, package.Anchor, this);
            if (resolved.Note != null) Note(resolved.Note);
            if (resolved.Status == AnchorTargetStatus.Waiting)
            {
                Wait(resolved.Reason);
                return;
            }
            if (resolved.Status == AnchorTargetStatus.Blocked)
            {
                Block(resolved.Reason);
                return;
            }
            target = resolved.Position;
        }
        else if (package.Kind == PackageProcedureKind.Travel) Note($"stub, travel package {package.Id} has no anchor; holding position.");
        _home = target ?? _puppet.GlobalPosition;
        if (target is { } to && _puppet.GlobalPosition.DistanceTo(to) > NavService.ReachTolerance)
        {
            if (WalkTo(to, PackagePhase.ToAnchor)) return;
            Block("no navmesh route to the anchor");
            return;
        }
        Arrive();
    }

    private void Wait(string reason)
    {
        BlockReason = reason;
        Phase = PackagePhase.Waiting;
        _timer = RetrySeconds;
    }

    private void Block(string reason)
    {
        BlockReason = reason;
        if (++_retries > MaxRetries)
        {
            Phase = PackagePhase.Unreachable;
            return;
        }
        Phase = PackagePhase.Blocked;
        _timer = RetrySeconds;
    }

    private void Arrive()
    {
        if (Current is not { } package) return;
        if (package.Kind is PackageProcedureKind.Sandbox or PackageProcedureKind.Wander)
        {
            _retries = 0;
            Phase = PackagePhase.Dwell;
            _timer = _movement.DwellSeconds(package.Kind);
            return;
        }
        Phase = PackagePhase.Holding;
        if (package.Kind is not (PackageProcedureKind.Sleep or PackageProcedureKind.Eat or PackageProcedureKind.Sit))
        {
            _retries = 0;
            return;
        }
        var pose = package.Kind switch { PackageProcedureKind.Sleep => NpcLocoState.Sleep, PackageProcedureKind.Eat => NpcLocoState.Use, _ => NpcLocoState.Sit };
        var seat = (SeatSource ?? TakeSeat)(package, pose);
        if (seat == SeatResult.NoSeat)
        {
            Block("every slot of the furniture is taken or out of reach");
            return;
        }
        _retries = 0;
        if (seat == SeatResult.NoFurniture && Locomotion()?.Request(pose) != true)
            GD.Print($"[Package] {Actor.RefKey}: stub, {package.Id} has no furniture slot at its anchor and no {pose} pose clip; standing at the anchor.");
    }

    private SeatResult TakeSeat(ActivePackage package, NpcLocoState pose) =>
        (SeatResult)(int)_seating.TrySeat(_puppet, GetTree().Root, Actor.RefKey, _occupant, package, pose, Locomotion(), EvictSeat);

    private void EvictSeat()
    {
        Stop();
        _forced = true;
    }

    private void RestoreSeat() =>
        _seating.Restore(_puppet, _occupant, _puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.IsInsideTree() && NpcPuppetMeta.IsAlive(_puppet));

    private void Advance(float delta)
    {
        if (Phase is not (PackagePhase.Dwell or PackagePhase.Blocked or PackagePhase.Waiting)) return;
        _timer -= delta;
        if (_timer > 0f) return;
        if (Phase != PackagePhase.Dwell) Begin();
        else Roam();
    }

    private void Roam()
    {
        if (Current is not { } package) return;
        if (_movement.TryRoam(_puppet, _home, package, Profile, OnArrived, OnFailed))
        {
            Phase = PackagePhase.Roam;
            return;
        }
        _timer = _movement.DwellSeconds(package.Kind);
    }

    private bool WalkTo(Vector3 target, PackagePhase phase)
    {
        if (!_movement.WalkTo(_puppet, target, Profile, OnArrived, OnFailed)) return false;
        Phase = phase;
        return true;
    }

    private void OnArrived()
    {
        if (Phase is not (PackagePhase.ToAnchor or PackagePhase.Roam)) return;
        Locomotion()?.SetVelocity(Vector3.Zero);
        Arrive();
    }

    private void OnFailed()
    {
        if (Phase is not (PackagePhase.ToAnchor or PackagePhase.Roam)) return;
        Block("the walker could not reach the target");
    }

    private void Note(string message)
    {
        if (_noted) return;
        _noted = true;
        GD.Print($"[Package] {Actor.RefKey}: {message}");
    }

    private NpcLocomotion? Locomotion() => _puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);

    private void Stop()
    {
        _seating.Reset(_puppet, _occupant, _puppet != null && GodotObject.IsInstanceValid(_puppet) && _puppet.IsInsideTree() && NpcPuppetMeta.IsAlive(_puppet));
        _movement.Stop(_puppet);
        Current = null;
        Phase = PackagePhase.None;
        _retries = 0;
    }
}

public interface IPackageSource
{
    ActivePackage? Active(ActorIdentity actor, GameClock clock);
}
