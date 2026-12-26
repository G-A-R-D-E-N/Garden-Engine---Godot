using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Diagnostics;
using OpenCommonwealth.Runtime.Diagnostics;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public partial class NavWalker : Node
{
    public const float DefaultSpeed = 1.5f;
    public const float StuckWindow = 1f;
    public const float StuckFraction = 0.2f;
    public const int MaxStuckRepaths = 3;

    [Signal] public delegate void ArrivedEventHandler();
    [Signal] public delegate void FailedEventHandler();
    [Signal] public delegate void MovingChangedEventHandler(bool moving);

    public float Speed => _turnLeft > 0f ? 0f : _speed;
    public bool Turning => _turnLeft > 0f;
    public bool Moving { get; private set; }
    public Vector3[] WalkWaypoints { get; private set; } = [];

    public PathOwnership Ownership { get; } = new();

    internal int Steps { get; private set; }

    private const ulong DoorCacheRefreshMs = 1000;

    private static readonly List<NavWalker> Live = [];
    private static readonly NavSpatialHash<NavWalker> CrowdHash = new();
    private static readonly List<NavSpatialEntry<NavWalker>> CrowdScratch = new(16);
    private static readonly Comparer<NavWalker> WalkerOrder = Comparer<NavWalker>.Create(static (a, b) =>
    {
        ulong idA = GodotObject.IsInstanceValid(a) ? a.GetInstanceId() : 0UL;
        ulong idB = GodotObject.IsInstanceValid(b) ? b.GetInstanceId() : 0UL;
        return idA.CompareTo(idB);
    });
    private static ulong _crowdHashFrame = ulong.MaxValue;
    private static readonly StringName DoorsGroupSn = new("doors");
    private static readonly StringName TeleportDoorsGroupSn = new("teleport_doors");
    private static readonly StringName DoorFormKeyMetaSn = new(DoorToggle.FormKeyMeta);
    private static readonly StringName DoorOpenMetaSn = new(DoorToggle.OpenMeta);
    private static readonly NavDoorSpatialCache<Node3D> DoorCache = new();
    private static readonly List<NavSpatialEntry<Node3D>> DoorScratch = new(8);
    private static SceneTree? _doorCacheTree;
    private static int _doorGroupCount = -1;
    private static ulong _doorCacheRebuildMs;

    private int _next;
    private NavTraversalState _traversal;
    private bool _failNoted;
    private Vector3 _target;
    private NavProfile? _profile;
    private Node3D? _body;
    private float _radius = NavProfile.Biped.RadiusMeters;
    private float _height = NavProfile.Biped.HeightMeters;
    private float _stuckTime;
    private Vector3 _stuckFrom;
    private int _stuckRepaths;
    private int _navcutRepaths;
    private int _ticks;
    private double _owed;
    private TickStepClamper? _tickSteps;

    internal ITickStepService TickSteps => _tickSteps ??= new TickStepClamper { Config = UnifiedPlayRuntimeHost.ReadTickConfig() };
    private float _speed = DefaultSpeed;
    private float _turnLeft;
    private float _turnRate;
    private int _doorRevision;
    private int _topologyRevision;
    private bool _planPending;

    public override void _Ready() => SetPhysicsProcess(false);

    public override void _EnterTree()
    {
        _body = GetParent() as Node3D;
        if (!Live.Contains(this)) Live.Add(this);
        _crowdHashFrame = ulong.MaxValue;
    }

    public override void _ExitTree()
    {
        Live.Remove(this);
        _body = null;
        _crowdHashFrame = ulong.MaxValue;
        if (Live.Count == 0)
        {
            CrowdHash.Clear();
            CrowdScratch.Clear();
            DoorCache.BeginRebuild();
            DoorCache.MarkDirty();
            DoorScratch.Clear();
            ReleaseDoorTreeHook();
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!TickSteps.TryClamp(delta, out double clamped)) return;
        if (GetParent() is { } actor && ActorCombat.Of(actor)?.State?.CanAct == false) return;
        _owed += clamped;
        if (++_ticks < NavWalkerMotion.TickDivisor(GetParent())) return;
        var owed = _owed;
        _ticks = 0;
        _owed = 0;
        Step(owed);
    }

    public bool GoTo(Vector3 target, float speed = DefaultSpeed, NavProfile? profile = null, PathOwner owner = PathOwner.None)
    {
        _stuckRepaths = 0;
        _navcutRepaths = 0;
        _failNoted = false;
        if (GetParent() is Node3D puppet && puppet.IsInsideTree() && NavMapState.DoorUpdatePending(puppet.GetWorld3D().NavigationMap))
        {
            _target = target;
            _speed = speed;
            _profile = profile;
            _planPending = true;
            SetMoving(true);
            Ownership.Claim(owner);
            return true;
        }
        if (!PlanRoute(target, speed, profile)) return false;
        Ownership.Claim(owner);
        BeginTurn();
        return true;
    }

    public void Stop() => Halt();

    internal void SetSpeed(float speed)
    {
        if (float.IsFinite(speed) && speed > 0f) _speed = speed;
    }

    public void Step(double delta)
    {
        if (!Moving || GetParent() is not Node3D puppet) return;
        var map = puppet.GetWorld3D().NavigationMap;
        if (NavMapState.DoorUpdatePending(map)) return;
        if (NeedsRouteRefresh(map))
        {
            if (PlanRoute(_target, _speed, _profile)) BeginTurn();
            return;
        }
        if (_turnLeft > 0f)
        {
            NavWalkerMotion.ApplyTurn(puppet, (float)delta, ref _turnLeft, _turnRate);
            return;
        }
        Steps++;
        var step = (float)delta * Speed;
        if (!TryClearCurrentLeg(puppet)) return;
        AdvanceAndMonitor(puppet, step, (float)delta);
    }

    private bool NeedsRouteRefresh(Rid map) =>
        _planPending
        || _doorRevision != NavMapState.DoorRevision(map)
        || NavMapState.IntersectsDirtyTopology(map, _topologyRevision, WalkWaypoints, _next);

    private bool TryClearCurrentLeg(Node3D puppet)
    {
        if (_next >= WalkWaypoints.Length) return true;
        var nextWaypoint = WalkWaypoints[_next];
        if (IsNavcutLegBlocked(puppet, puppet.GlobalPosition, nextWaypoint))
        {
            HandleBlockedNavcutLeg(puppet, nextWaypoint);
            return false;
        }
        _navcutRepaths = 0;
        if (TraverseDoorsAlongLeg(puppet, puppet.GlobalPosition, nextWaypoint)) return true;
        Halt();
        EmitSignal(SignalName.Failed);
        return false;
    }

    private void HandleBlockedNavcutLeg(Node3D puppet, Vector3 blockedWaypoint)
    {
        if (++_navcutRepaths > MaxStuckRepaths)
        {
            GD.PushWarning($"[Nav] {puppet.Name}: path leg to {blockedWaypoint} stayed blocked by dynamic navcut after {MaxStuckRepaths} replans; halting walk.");
            GardenDiagnostics.ReportPathQueryFailure(puppet.Name.ToString(), "navcut blocked leg", puppet.GlobalPosition.DistanceTo(_target), _target.ToString());
            Halt();
            EmitSignal(SignalName.Failed);
            return;
        }
        if (PlanRoute(_target, _speed, _profile)) BeginTurn();
    }

    private void AdvanceAndMonitor(Node3D puppet, float step, float delta)
    {
        float rootStep = NavWalkerMotion.RootMotionStep(puppet);
        NavWalkerMotion.AdvanceAlongPath(puppet, WalkWaypoints, ref _next, float.IsFinite(rootStep) && rootStep > 0f ? Math.Min(rootStep, step) : step, ref _traversal);
        RuntimeDiagnosticsMonitor.TrackActorMovement(puppet.Name.ToString(), puppet.GlobalPosition, _target, "walking");
        if (_next >= WalkWaypoints.Length)
        {
            Finish();
            return;
        }
        if (Steer(puppet, step) && _next == WalkWaypoints.Length - 1 && puppet.GlobalPosition.DistanceTo(WalkWaypoints[_next]) <= 2f * _radius + NavMapState.ReachTolerance)
        {
            Finish();
            return;
        }
        Watch(puppet, delta);
    }

    private bool PlanRoute(Vector3 target, float speed, NavProfile? profile)
    {
        _speed = speed;
        _target = target;
        _profile = profile;
        var body = profile ?? NavProfile.Biped;
        _radius = body.RadiusMeters;
        _height = body.HeightMeters;
        if (GetParent() is not Node3D puppet || !puppet.IsInsideTree())
        {
            if (!_failNoted)
            {
                _failNoted = true;
                GD.PushWarning($"[Nav] {Name}: walk failed because parent puppet is not in tree.");
            }
            Halt();
            EmitSignal(SignalName.Failed);
            return false;
        }
        if (!NavService.AllowsWalkTo(puppet, puppet.GlobalPosition, target))
        {
            if (!_failNoted)
            {
                _failNoted = true;
                GD.PushWarning($"[Nav] {puppet.Name}: cross-cell walk denied by the global nav map; the walk fails.");
                GardenDiagnostics.ReportPathQueryFailure(puppet.Name.ToString(), "cross-cell exit denied", puppet.GlobalPosition.DistanceTo(target), target.ToString());
            }
            Halt();
            EmitSignal(SignalName.Failed);
            return false;
        }
        if (!NavMapState.TryFindPath(puppet.GetWorld3D(), puppet.GlobalPosition, target, out var path, NavMapState.ReachTolerance, profile))
        {
            if (!_failNoted)
            {
                _failNoted = true;
                GD.Print($"[Nav] {puppet.Name}: no path from {puppet.GlobalPosition} to {target}; the walk fails.");
                GardenDiagnostics.ReportPathQueryFailure(puppet.Name.ToString(), "no navmesh route", puppet.GlobalPosition.DistanceTo(target), target.ToString());
            }
            Halt();
            EmitSignal(SignalName.Failed);
            return false;
        }
        var navMap = puppet.GetWorld3D().NavigationMap;
        WalkWaypoints = SmoothWaypoints(navMap, path, _radius);
        _planPending = false;
        _doorRevision = NavMapState.DoorRevision(navMap);
        _topologyRevision = NavMapState.TopologyRevision(navMap);
        _next = 0;
        _traversal = default;
        _stuckTime = 0f;
        _stuckFrom = puppet.GlobalPosition;
        SetMoving(true);
        return true;
    }

    private bool Steer(Node3D puppet, float step)
    {
        var heading = WalkWaypoints[_next] - puppet.GlobalPosition;
        heading.Y = 0f;
        if (heading.LengthSquared() < 1e-6f) return false;
        var push = PushFromNeighbours(puppet, heading.Normalized());
        var length = (float)push.Length();
        if (length < 1e-4f) return false;
        if (length > NavSteering.MaxPush) push *= NavSteering.MaxPush / length;
        var moved = puppet.GlobalPosition + push * step;
        if (!NavMapState.TryGetClosestPoint(puppet.GetWorld3D().NavigationMap, moved, out var snapped))
            return false;
        if (!NavSteeringSafety.IsSafeVerticalSnap(ToNavPoint(puppet.GlobalPosition), ToNavPoint(snapped)))
            return false;
        puppet.GlobalPosition = snapped;
        return true;
    }

    private Vector3 PushFromNeighbours(Node3D puppet, Vector3 heading)
    {
        if (NavWalkerMotion.Hidden(puppet)) return Vector3.Zero;
        var here = puppet.GlobalPosition;
        EnsureCrowdHashCurrent();
        var sum = Vector3.Zero;
        try
        {
            CrowdHash.QueryRadius(
                (float)here.X,
                (float)here.Y,
                (float)here.Z,
                _radius + NavSteering.Lookahead,
                _height,
                CrowdScratch);
            var (sepX, sepZ) = NavCrowdSolver.ComputeSeparation(
                this,
                (float)here.X,
                (float)here.Y,
                (float)here.Z,
                _radius,
                CrowdScratch,
                NavSteering.MaxPush,
                _height,
                orderComparer: WalkerOrder);
            sum += new Vector3(sepX, 0f, sepZ);
            for (int i = 0; i < CrowdScratch.Count; i++)
            {
                var entry = CrowdScratch[i];
                var other = entry.Item;
                if (other == this || !GodotObject.IsInstanceValid(other)) continue;
                var there = new Vector3(entry.X, entry.Y, entry.Z);
                float dx = (float)(here.X - entry.X);
                float dz = (float)(here.Z - entry.Z);
                float personalGap = _radius + entry.RadiusMeters + NavCrowdSolver.DefaultPersonalPaddingMeters;
                if (dx * dx + dz * dz < personalGap * personalGap) continue;
                sum += NavSteering.Push(here, heading, _radius, there, entry.RadiusMeters);
            }
        }
        finally
        {
            CrowdScratch.Clear();
        }
        if (puppet.GetTree()?.GetFirstNodeInGroup("player") is Node3D player
            && GodotObject.IsInstanceValid(player)
            && !ReferenceEquals(player, puppet))
        {
            var playerPos = player.GlobalPosition;
            if (Math.Abs(playerPos.Y - here.Y) <= _height)
            {
                sum += NavSteering.Push(here, heading, _radius, playerPos, NavProfile.Biped.RadiusMeters);
                var playerVel = player is CharacterBody3D body ? body.Velocity : Vector3.Zero;
                var (px, pz) = NavVelocityAvoidance.PredictPush(
                    (float)here.X, (float)here.Z, (float)(heading.X * _speed), (float)(heading.Z * _speed), _radius,
                    (float)playerPos.X, (float)playerPos.Z, (float)playerVel.X, (float)playerVel.Z, NavProfile.Biped.RadiusMeters);
                sum += new Vector3(px, 0f, pz);
            }
        }
        // M6: avoid stationary live NPCs that do not currently have an active NavWalker.
        var npcs = ActorRegistry.Npcs();
        float maxCheckSq = (_radius + NavSteering.Lookahead + 1f) * (_radius + NavSteering.Lookahead + 1f);
        for (int i = 0; i < npcs.Length; i++)
        {
            var otherNode = npcs[i].Node;
            if (!GodotObject.IsInstanceValid(otherNode) || !otherNode.IsInsideTree() || ReferenceEquals(otherNode, puppet)) continue;
            if (otherNode.GetNodeOrNull<NavWalker>(NavService.WalkerName) is { Moving: true }) continue;
            var otherPos = otherNode.GlobalPosition;
            if (Math.Abs(otherPos.Y - here.Y) > _height) continue;
            float dx = (float)(here.X - otherPos.X);
            float dz = (float)(here.Z - otherPos.Z);
            if (dx * dx + dz * dz > maxCheckSq) continue;
            var (vx, vz) = NavVelocityAvoidance.PredictPush(
                (float)here.X, (float)here.Z, (float)(heading.X * _speed), (float)(heading.Z * _speed), _radius,
                (float)otherPos.X, (float)otherPos.Z, 0f, 0f, NavProfile.Biped.RadiusMeters);
            sum += new Vector3(vx, 0f, vz);
        }
        return sum;
    }

    private static void EnsureCrowdHashCurrent()
    {
        ulong frame = Engine.GetPhysicsFrames();
        if (frame == _crowdHashFrame) return;
        _crowdHashFrame = frame;
        CrowdHash.Clear();
        for (int i = 0; i < Live.Count; i++)
        {
            var walker = Live[i];
            if (!GodotObject.IsInstanceValid(walker) || walker._body is not { } body
                || !GodotObject.IsInstanceValid(body) || !body.IsInsideTree())
                continue;
            var pos = body.GlobalPosition;
            CrowdHash.Add(walker, (float)pos.X, (float)pos.Y, (float)pos.Z, walker._radius, 1.0f);
        }
    }

    private void Watch(Node3D puppet, float delta)
    {
        var window = (float)((double)StuckWindow * NavWalkerMotion.TickDivisor(puppet));
        _stuckTime += delta;
        if (_stuckTime < window) return;
        var here = puppet.GlobalPosition;
        var moved = (float)new Vector2(here.X - _stuckFrom.X, here.Z - _stuckFrom.Z).Length();
        _stuckTime = 0f;
        _stuckFrom = here;
        if (moved >= Speed * window * StuckFraction)
        {
            _stuckRepaths = 0;
            _navcutRepaths = 0;
            return;
        }
        if (++_stuckRepaths > MaxStuckRepaths)
        {
            Halt();
            EmitSignal(SignalName.Failed);
            return;
        }
        TryRecoverStuckPosition(puppet, _stuckRepaths);
        PlanRoute(_target, _speed, _profile);
    }

    private void TryRecoverStuckPosition(Node3D puppet, int attempt)
    {
        if (!puppet.IsInsideTree()) return;
        var map = puppet.GetWorld3D().NavigationMap;
        if (!NavMapState.IsMapReady(map)) return;
        var before = ToNavPoint(puppet.GlobalPosition);
        var snapped = NavigationServer3D.MapGetClosestPoint(map, puppet.GlobalPosition);
        var snappedPt = ToNavPoint(snapped);
        if (before.DistanceXzTo(snappedPt) > 0.15f && NavSteeringSafety.CanSnapEndpoint(before, snappedPt))
        {
            puppet.GlobalPosition = snapped;
            _stuckFrom = snapped;
            return;
        }
        var probe = NavSteeringSafety.ComputeUnstickProbe(before, ToNavPoint(_target), attempt);
        var projected = NavigationServer3D.MapGetClosestPoint(map, new Vector3(probe.X, probe.Y, probe.Z));
        if (NavSteeringSafety.IsSafeVerticalSnap(before, ToNavPoint(projected))
            && projected.DistanceTo(puppet.GlobalPosition) > 0.05)
        {
            puppet.GlobalPosition = projected;
            _stuckFrom = projected;
        }
    }

    private static NavPoint3 ToNavPoint(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static Vector3[] SmoothWaypoints(Rid map, Vector3[] raw, float agentRadius)
    {
        if (raw.Length < 3 || !NavMapState.IsMapReady(map)) return raw;
        var input = new NavPoint3[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            input[i] = new NavPoint3((float)raw[i].X, (float)raw[i].Y, (float)raw[i].Z);

        float cornerRadius = MathF.Min(NavPathSmoother.DefaultCornerRadiusMeters, MathF.Max(0.25f, agentRadius * 1.5f));
        var smoothed = NavPathSmoother.Smooth(input, cornerRadius, NavPathSmoother.DefaultSubdivisions, sample =>
        {
            var probe = new Vector3(sample.X, sample.Y, sample.Z);
            var closest = NavigationServer3D.MapGetClosestPoint(map, probe);
            return NavPathSmoother.IsWithinWalkableSnap(sample, ToNavPoint(closest));
        });

        var result = new Vector3[smoothed.Length];
        for (int i = 0; i < smoothed.Length; i++)
            result[i] = new Vector3(smoothed[i].X, smoothed[i].Y, smoothed[i].Z);
        return result;
    }

    private static bool IsNavcutLegBlocked(Node3D puppet, Vector3 from, Vector3 to)
    {
        if (NavService.NavcutCount == 0) return false;
        return NavService.SegmentBlockedByNavcut(from, to, NavService.CellKeyOfNode(puppet) ?? string.Empty);
    }

    internal static bool AllowsSlide(Node3D puppet, Vector3 from, Vector3 to) =>
        !IsNavcutLegBlocked(puppet, from, to)
        && NavService.AllowsWalkTo(puppet, from, to)
        && TraverseDoorsAlongLeg(puppet, from, to, mayOpen: false);

    private static bool TraverseDoorsAlongLeg(Node3D puppet, Vector3 from, Vector3 to, bool mayOpen = true)
    {
        if (puppet.GetTree() is not { } tree) return true;
        EnsureDoorCacheCurrent(tree);
        var mid = (from + to) * 0.5f;
        float halfLen = (float)(new Vector2(to.X - from.X, to.Z - from.Z).Length() * 0.5);
        float verticalReach = MathF.Abs((float)(to.Y - from.Y)) * 0.5f + NavDoorTraversal.MaxVerticalOffsetMeters;
        DoorOpenAccess? access = null;
        try
        {
            DoorCache.QueryDoorsNear(
                (float)mid.X,
                (float)mid.Y,
                (float)mid.Z,
                halfLen + NavDoorTraversal.ApproachRadiusMeters,
                DoorScratch,
                verticalReach);
            for (int i = 0; i < DoorScratch.Count; i++)
            {
                var door = DoorScratch[i].Item;
                if (!GodotObject.IsInstanceValid(door) || !door.IsInsideTree()) continue;
                if (door.IsInGroup(TeleportDoorsGroupSn) || !door.HasMeta(DoorFormKeyMetaSn)) continue;
                if (!NavDoorTraversal.IsNearSegment(from, to, door.GlobalPosition)) continue;
                string key;
                using (var keyMeta = door.GetMeta(DoorFormKeyMetaSn))
                    key = keyMeta.AsString();
                if (string.IsNullOrEmpty(key)) continue;
                bool openMeta = false;
                if (door.HasMeta(DoorOpenMetaSn))
                {
                    using var openVariant = door.GetMeta(DoorOpenMetaSn);
                    openMeta = openVariant.AsBool();
                }
                bool isOpen = ContainerLedger.Current.IsOpened(key) || openMeta;
                bool isBlocked = NavService.DoorVerdicts.DoorVerdictFor(key, null) == DoorVerdict.Blocked
                    || (!isOpen && ScriptRuntimeAccess.Of(door)?.Blocks.IsBlocked(key) == true);
                if (!mayOpen && !isOpen)
                {
                    if (NavDoorTraversal.IsApproaching(from, to, door.GlobalPosition)) return false;
                    continue;
                }
                var action = NavDoorTraversal.EvaluateDoor(isOpen, isBlocked, () => (access ??= new DoorOpenAccess()).TrySetOpen(key, true));
                if (action == NavDoorAction.Blocked) return false;
            }
            return true;
        }
        finally
        {
            DoorScratch.Clear();
        }
    }

    private static void EnsureDoorCacheCurrent(SceneTree tree)
    {
        if (!ReferenceEquals(_doorCacheTree, tree))
        {
            _doorCacheTree = tree;
            _doorGroupCount = -1;
            _doorCacheRebuildMs = 0;
            DoorCache.MarkDirty();
        }
        int groupCount = tree.GetNodeCountInGroup(DoorsGroupSn);
        ulong now = Time.GetTicksMsec();
        if (!DoorCache.IsDirty && groupCount == _doorGroupCount && now - _doorCacheRebuildMs < DoorCacheRefreshMs) return;
        _doorGroupCount = groupCount;
        _doorCacheRebuildMs = now;
        DoorCache.BeginRebuild();
        if (groupCount > 0)
        {
            foreach (var candidate in tree.GetNodesInGroup(DoorsGroupSn))
            {
                if (candidate is not Node3D door || !GodotObject.IsInstanceValid(door) || !door.IsInsideTree()) continue;
                if (door.IsInGroup(TeleportDoorsGroupSn) || !door.HasMeta(DoorFormKeyMetaSn)) continue;
                var pos = door.GlobalPosition;
                DoorCache.AddDoor(door, (float)pos.X, (float)pos.Y, (float)pos.Z, NavDoorTraversal.ApproachRadiusMeters);
            }
        }
        DoorCache.FinishRebuild();
    }

    private static void ReleaseDoorTreeHook()
    {
        _doorCacheTree = null;
        _doorGroupCount = -1;
        _doorCacheRebuildMs = 0;
    }

    private void Finish()
    {
        Halt();
        EmitSignal(SignalName.Arrived);
    }

    private void BeginTurn()
    {
        _turnLeft = 0f;
        if (GetParent() is Node3D puppet && NavWalkerMotion.TryBeginTurn(puppet, WalkWaypoints, out var turnLeft, out var turnRate))
        {
            _turnLeft = turnLeft;
            _turnRate = turnRate;
        }
    }

    private void Halt()
    {
        if (GetParent() is Node3D puppet)
            GardenDiagnostics.StuckActors.RemoveActor(puppet.Name.ToString());
        _turnLeft = 0f;
        _planPending = false;
        _navcutRepaths = 0;
        WalkWaypoints = [];
        _next = 0;
        _traversal = default;
        Ownership.Release();
        SetMoving(false);
    }

    private void SetMoving(bool moving)
    {
        _ticks = 0;
        _owed = 0;
        SetPhysicsProcess(moving);
        if (Moving == moving) return;
        Moving = moving;
        EmitSignal(SignalName.MovingChanged, moving);
    }
}
