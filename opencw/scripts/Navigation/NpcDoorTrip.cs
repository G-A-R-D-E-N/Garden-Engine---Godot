using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public partial class NpcDoorTrip : Node
{
    public const string NodeName = "NpcDoorTrip";
    public const float RetrySeconds = 2f;
    public const int MaxWalkRetries = 3;

    private static readonly DoorOpenAccess Doors = new();

    private Node3D _puppet = null!;
    private NavTrip? _trip;
    private NavTripExecutor _executor = new();
    private NavProfile? _profile;
    private float _speed = NavWalker.DefaultSpeed;
    private float _retryAt;
    private float _clock;
    private int _walkRetries;
    private bool _reparenting;
    private string? _goalKey;
    private string? _goalCellKey;
    private Vector3 _goal;
    private Action? _onArrived;
    private Action? _onFailed;

    public bool Active => _trip is not null && _executor.Status is NavTripStatus.WalkingLeg or NavTripStatus.WaitingForDoor;

    public bool IsRunningTo(string? goalKey, string? goalCellKey, Vector3 goal) =>
        Active && ((goalKey is not null && string.Equals(_goalKey, goalKey, StringComparison.OrdinalIgnoreCase))
            || (goalKey is null && goalCellKey is not null && string.Equals(_goalCellKey, goalCellKey, StringComparison.OrdinalIgnoreCase)
                && _goal.DistanceTo(goal) <= 1f));

    public static NpcDoorTrip Ensure(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<NpcDoorTrip>(NodeName) is { } existing) return existing;
        var trip = new NpcDoorTrip { Name = NodeName };
        puppet.AddChild(trip);
        return trip;
    }

    public static NpcDoorTrip? Of(Node3D puppet) =>
        GodotObject.IsInstanceValid(puppet) ? puppet.GetNodeOrNull<NpcDoorTrip>(NodeName) : null;

    public override void _EnterTree() => _puppet = GetParent<Node3D>();

    public override void _ExitTree()
    {
        if (ShouldCancelOnExitTree(_reparenting)) CancelTrip();
    }

    public bool StartToRef(string? goalKey, Vector3 goal, NavProfile? profile, float speed, Action? onArrived, Action? onFailed)
    {
        if (!ValidPuppet() || string.IsNullOrWhiteSpace(goalKey)) return false;
        if (IsRunningTo(goalKey, null, goal)) return true;
        CancelTrip();
        _goalKey = goalKey;
        _goalCellKey = null;
        return Begin(profile, speed, NavService.PlanTrip(_puppet, goalKey, goal), goal, onArrived, onFailed);
    }

    public bool StartToCell(string? goalCellKey, Vector3 goal, NavProfile? profile, float speed, Action? onArrived, Action? onFailed)
    {
        if (!ValidPuppet() || string.IsNullOrWhiteSpace(goalCellKey)) return false;
        if (IsRunningTo(null, goalCellKey, goal)) return true;
        CancelTrip();
        _goalKey = null;
        _goalCellKey = goalCellKey;
        return Begin(profile, speed, NavService.PlanTripToCell(_puppet, goalCellKey, goal), goal, onArrived, onFailed);
    }

    public static bool ShouldReportStarted(NavTripStatus status) =>
        status is NavTripStatus.WalkingLeg or NavTripStatus.WaitingForDoor or NavTripStatus.Completed;

    public static bool CanOpenExitDoor(DoorVerdict verdict) =>
        verdict is DoorVerdict.Passable or DoorVerdict.NeedsOpening;

    public static bool IsTeleportLeg(NavTripLeg leg) =>
        !string.IsNullOrWhiteSpace(leg.DestinationDoor);

    public static bool ShouldCancelOnExitTree(bool reparenting) => !reparenting;

    public static bool CanUseCompanionHolder(bool isCompanion) => isCompanion;

    public static bool ExceededRetryLimit(int retries) => retries > MaxWalkRetries;

    private bool Begin(NavProfile? profile, float speed, NavTrip? trip, Vector3 goal, Action? onArrived, Action? onFailed)
    {
        _profile = profile;
        _speed = speed > 0f ? speed : NavWalker.DefaultSpeed;
        _goal = goal;
        _onArrived = onArrived;
        _onFailed = onFailed;
        _trip = trip;
        _executor = new NavTripExecutor();
        _retryAt = 0f;
        _walkRetries = 0;
        if (!_executor.Start(trip))
        {
            Fail();
            return false;
        }
        if (_executor.Status == NavTripStatus.Completed)
        {
            Arrive();
            return true;
        }
        WalkCurrentLeg();
        return ShouldReportStarted(_executor.Status);
    }

    public override void _Process(double delta)
    {
        if (!ValidPuppet() || _trip is null) return;
        _clock += (float)delta;
        if (_executor.Status == NavTripStatus.Failed)
        {
            Fail();
            return;
        }
        if (_executor.Status == NavTripStatus.WaitingForDoor)
        {
            CrossPendingDoor();
            return;
        }
        if (_executor.CurrentLeg is not { } leg) return;
        if (IsWalkerMoving()) return;
        if (_clock < _retryAt) return;
        WalkCurrentLeg();
    }

    private bool ValidPuppet() => _puppet is not null && GodotObject.IsInstanceValid(_puppet) && _puppet.IsInsideTree();

    private bool IsWalkerMoving() =>
        _puppet.GetNodeOrNull<NavWalker>(NavService.WalkerPath) is { Moving: true } walker && GodotObject.IsInstanceValid(walker);

    private bool WalkCurrentLeg()
    {
        if (_executor.CurrentLeg is not { } leg) return false;
        var target = LegTarget(leg);
        if (target is null) return RetryLater();
        var walker = NavService.WalkTo(_puppet, target.Value, _speed, _profile, PathOwner.None);
        if (walker is null) return RetryLater();
        _walkRetries = 0;
        HookWalker(walker);
        return true;
    }

    private Vector3? LegTarget(NavTripLeg leg)
    {
        if (!NavDoorTripPlan.HasExitDoor(leg)) return _goal;
        return NavService.DoorCentroid(leg);
    }

    private void HookWalker(NavWalker walker)
    {
        walker.Arrived -= OnWalkerArrived;
        walker.Arrived += OnWalkerArrived;
        walker.Failed -= OnWalkerFailed;
        walker.Failed += OnWalkerFailed;
    }

    private void UnhookWalker()
    {
        if (_puppet is null || !GodotObject.IsInstanceValid(_puppet)) return;
        if (_puppet.GetNodeOrNull<NavWalker>(NavService.WalkerPath) is not { } walker) return;
        walker.Arrived -= OnWalkerArrived;
        walker.Failed -= OnWalkerFailed;
    }

    private void OnWalkerArrived()
    {
        if (_executor.Status != NavTripStatus.WalkingLeg || _executor.CurrentLeg is not { } leg) return;
        if (NavDoorTripPlan.Decide(leg, new NavDoorTripFacts(true, IsDoorOpen(leg), VerdictOf(leg))) == NavDoorTripStep.Blocked)
        {
            Fail();
            return;
        }
        if (NavDoorTripPlan.HasExitDoor(leg) && NavDoorTripPlan.DecideAfterOpen(leg, OpenDoor(leg)) == NavDoorTripStep.Blocked)
        {
            Fail();
            return;
        }
        AdvanceAfterLeg();
    }

    private void AdvanceAfterLeg()
    {
        var status = _executor.OnLegReached();
        if (status == NavTripStatus.WaitingForDoor)
        {
            CrossPendingDoor();
            return;
        }
        if (status == NavTripStatus.Completed)
        {
            Arrive();
            return;
        }
        WalkCurrentLeg();
    }

    private void OnWalkerFailed()
    {
        if (_executor.Status != NavTripStatus.WalkingLeg) return;
        if (!_executor.OnLegFailed() || _executor.Status == NavTripStatus.Failed)
        {
            Fail();
            return;
        }
        WalkCurrentLeg();
    }

    private bool RetryLater()
    {
        UnhookWalker();
        _walkRetries++;
        if (ExceededRetryLimit(_walkRetries))
        {
            Fail();
            return false;
        }
        _retryAt = _clock + RetrySeconds;
        return false;
    }

    private DoorVerdict VerdictOf(NavTripLeg leg)
    {
        if (string.IsNullOrWhiteSpace(leg.ExitDoor)) return DoorVerdict.Passable;
        if (ScriptRuntimeAccess.Of(_puppet)?.Blocks.IsBlocked(leg.ExitDoor) == true)
            return DoorVerdict.Blocked;
        var actorKey = _puppet.HasMeta(NpcPuppetMeta.RefKeyMeta) ? _puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString() : null;
        return NavService.DoorVerdicts.DoorVerdictFor(leg.ExitDoor, string.IsNullOrWhiteSpace(actorKey) ? null : actorKey);
    }

    private bool IsDoorOpen(NavTripLeg leg) =>
        !string.IsNullOrWhiteSpace(leg.ExitDoor) && ContainerLedger.Current.IsOpened(leg.ExitDoor);

    private bool OpenDoor(NavTripLeg leg)
    {
        if (string.IsNullOrWhiteSpace(leg.ExitDoor)) return true;
        if (IsDoorOpen(leg)) return true;
        if (!CanOpenExitDoor(VerdictOf(leg))) return false;
        if (IsTeleportLeg(leg)) return true;
        return Doors.TrySetOpen(leg.ExitDoor, true);
    }

    private void CrossPendingDoor()
    {
        if (_executor.CurrentLeg is not { } leg || _executor.PendingExitDoor is null) return;
        var destinationDoor = leg.DestinationDoor;
        var destinationCell = leg.DestinationCell;
        if (!_executor.OnDoorCrossed(_executor.PendingExitDoor)) return;
        if (string.IsNullOrWhiteSpace(destinationDoor))
        {
            ContinueAfterCrossing();
            return;
        }
        var landing = NavService.TeleportLanding(destinationDoor);
        if (landing is null)
        {
            Fail();
            return;
        }
        var toInterior = InteriorOf(destinationCell);
        if (LandAtTeleport(destinationCell, destinationDoor, landing.Value))
        {
            ContinueAfterCrossing();
            return;
        }
        if (LeavesForUnloadedInterior(IsCompanionPuppet(_puppet), toInterior))
        {
            LeaveScene(destinationCell!, landing.Value);
            return;
        }
        Fail();
    }

    public static bool CanLand(bool holderFound, bool? fromInterior, bool? toInterior) =>
        holderFound || (fromInterior == false && toInterior == false);

    public static bool LeavesForUnloadedInterior(bool isCompanion, bool? toInterior) =>
        !isCompanion && toInterior == true;

    private void LeaveScene(string destinationCell, Transform3D landing)
    {
        var puppet = _puppet;
        SavedSpawns.Relocate(puppet, destinationCell, Upright(landing));
        if (puppet.GetParent()?.GetParent() is Node3D cellRoot)
        {
            // Actor state is saved relative to its cell, so pose it as the destination will read it.
            puppet.GlobalTransform = cellRoot.GlobalTransform * Upright(landing);
            GameSaveService.Capture(cellRoot);
        }
        GD.Print($"[Nav] {puppet.Name}: left through a door into unloaded cell {destinationCell}.");
        Stop();
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(puppet)) NpcPuppetSpawner.Despawn(puppet);
        }).CallDeferred();
    }

    private static Transform3D Upright(Transform3D landing) =>
        new(new Basis(Vector3.Up, landing.Basis.GetEuler().Y), landing.Origin);

    private bool LandAtTeleport(string? destinationCell, string destinationDoor, Transform3D landing)
    {
        var currentCell = NavService.CellKeyOfNode(_puppet);
        var crossCell = !string.IsNullOrWhiteSpace(destinationCell)
            && !string.Equals(destinationCell, currentCell, StringComparison.OrdinalIgnoreCase);
        var yaw = (float)landing.Basis.GetEuler().Y;
        if (!crossCell)
        {
            _puppet.GlobalPosition = landing.Origin;
            _puppet.GlobalRotation = new Vector3(_puppet.GlobalRotation.X, yaw, _puppet.GlobalRotation.Z);
            return true;
        }
        var tree = _puppet.GetTree();
        var holder = ResolveTeleportParent(tree, destinationCell, IsCompanionPuppet(_puppet));
        if (!CanLand(holder is not null, InteriorOf(currentCell), InteriorOf(destinationCell))) return false;
        if (holder is not null) MoveUnder(holder);
        _puppet.GlobalPosition = landing.Origin;
        _puppet.GlobalRotation = new Vector3(_puppet.GlobalRotation.X, yaw, _puppet.GlobalRotation.Z);
        if (!IsCompanionPuppet(_puppet)) FollowInto(destinationCell!, Upright(landing));
        GD.Print($"[Nav] {_puppet.Name}: crossed door {destinationDoor} into cell {destinationCell} at {landing.Origin}.");
        return true;
    }

    private void FollowInto(string destinationCell, Transform3D landing)
    {
        if (InteriorOf(destinationCell) == true) SavedSpawns.Relocate(_puppet, destinationCell, landing);
        else if (SavedSpawns.ExteriorRootAt(landing.Origin) is { } root)
        {
            if (SavedSpawns.PuppetsFor(root) is { } puppets) MoveUnder(puppets);
            if (SavedSpawns.HoldsMarkerOf(root, _puppet)) SavedSpawns.ReturnToMarker(_puppet);
            else SavedSpawns.Relocate(_puppet, AutosaveCellResetHost.CellKeyOf(root)!, root.GlobalTransform.AffineInverse() * landing);
        }
        else SavedSpawns.ReturnToMarker(_puppet);
    }

    private void MoveUnder(Node holder)
    {
        if (ReferenceEquals(_puppet.GetParent(), holder)) return;
        if (_puppet.IsInsideTree())
        {
            _reparenting = true;
            try { _puppet.Reparent(holder, true); }
            finally { _reparenting = false; }
        }
        else holder.AddChild(_puppet);
    }

    private static bool? InteriorOf(string? cellKey) => cellKey is null ? null : RadicleCellFacts.IsInterior(cellKey);

    public static bool IsCompanionRef(string? refKey, Func<string, bool> isCompanion) =>
        !string.IsNullOrWhiteSpace(refKey) && isCompanion(refKey);

    private static bool IsCompanionPuppet(Node3D puppet)
    {
        if (!puppet.HasMeta(NpcPuppetMeta.RefKeyMeta)) return false;
        var refKey = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta, "").AsString();
        return IsCompanionRef(refKey, ContainerLedger.Current.Companions.IsCompanion);
    }

    private static Node? ResolveTeleportParent(SceneTree? tree, string? destinationCell, bool isCompanion)
    {
        var root = tree?.Root;
        if (!string.IsNullOrWhiteSpace(destinationCell) && root is not null
            && FindResidentCellNode(root, destinationCell) is { } cellNode)
        {
            return cellNode.GetNodeOrNull<Node>(NpcPuppetMeta.PuppetsName) ?? cellNode;
        }
        if (CanUseCompanionHolder(isCompanion) && CompanionCarry.Holder is { } companionHolder)
            return companionHolder;
        return null;
    }

    private static Node? FindResidentCellNode(Node node, string cellKey)
    {
        if (node.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            using var meta = node.GetMeta(CellCompiler.CellFormKeyMetadata);
            if (string.Equals(meta.AsString(), cellKey, StringComparison.OrdinalIgnoreCase))
                return node;
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (GodotObject.IsInstanceValid(child) && FindResidentCellNode(child, cellKey) is { } found)
                return found;
        }
        return null;
    }

    private void ContinueAfterCrossing()
    {
        if (_executor.Status == NavTripStatus.Completed || _executor.CurrentLegIndex >= _executor.TotalLegs)
        {
            Arrive();
            return;
        }
        WalkCurrentLeg();
    }

    private void Arrive()
    {
        var arrived = _onArrived;
        CancelTrip();
        arrived?.Invoke();
    }

    private void Fail()
    {
        var failed = _onFailed;
        CancelTrip();
        failed?.Invoke();
    }

    private void CancelTrip()
    {
        UnhookWalker();
        _trip = null;
        _executor.Reset();
        _walkRetries = 0;
        _goalKey = null;
        _goalCellKey = null;
        _onArrived = null;
        _onFailed = null;
    }

    public void Stop()
    {
        if (!ShouldCancelOnExitTree(_reparenting)) return;
        CancelTrip();
        if (ValidPuppet() && _puppet.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { } walker && GodotObject.IsInstanceValid(walker))
            walker.Stop();
    }
}
