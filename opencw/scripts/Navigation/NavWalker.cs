using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;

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
    public Vector3[] Path { get; private set; } = [];

    public PathOwnership Ownership { get; } = new();

    internal int Steps { get; private set; }

    private static readonly List<NavWalker> Live = [];

    private int _next;
    private bool _failNoted;
    private Vector3 _target;
    private NavProfile? _profile;
    private Node3D? _body;
    private float _radius = NavProfile.Biped.RadiusMeters;
    private float _height = NavProfile.Biped.HeightMeters;
    private float _stuckTime;
    private Vector3 _stuckFrom;
    private int _stuckRepaths;
    private int _ticks;
    private double _owed;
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
        Live.Add(this);
    }

    public override void _ExitTree()
    {
        Live.Remove(this);
        _body = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        _owed += delta;
        if (++_ticks < NavWalkerMotion.TickDivisor(GetParent())) return;
        var owed = _owed;
        _ticks = 0;
        _owed = 0;
        Step(owed);
    }

    public bool GoTo(Vector3 target, float speed = DefaultSpeed, NavProfile? profile = null, PathOwner owner = PathOwner.None)
    {
        _stuckRepaths = 0;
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
        if (!Plan(target, speed, profile)) return false;
        Ownership.Claim(owner);
        BeginTurn();
        return true;
    }

    public void Stop() => Halt();

    public void Step(double delta)
    {
        if (!Moving || GetParent() is not Node3D puppet) return;
        var map = puppet.GetWorld3D().NavigationMap;
        if (NavMapState.DoorUpdatePending(map)) return;
        if (_planPending || _doorRevision != NavMapState.DoorRevision(map)
            || NavMapState.IntersectsDirtyTopology(map, _topologyRevision, Path, _next))
        {
            if (Plan(_target, _speed, _profile)) BeginTurn();
            return;
        }
        if (_turnLeft > 0f)
        {
            NavWalkerMotion.ApplyTurn(puppet, (float)delta, ref _turnLeft, _turnRate);
            return;
        }
        Steps++;
        var step = (float)delta * Speed;
        NavWalkerMotion.AdvanceAlongPath(puppet, Path, ref _next, step);
        if (_next >= Path.Length)
        {
            Finish();
            return;
        }
        if (Steer(puppet, step) && _next == Path.Length - 1 && puppet.GlobalPosition.DistanceTo(Path[_next]) <= 2f * _radius + NavMapState.ReachTolerance)
        {
            Finish();
            return;
        }
        Watch(puppet, (float)delta);
    }

    private bool Plan(Vector3 target, float speed, NavProfile? profile)
    {
        _speed = speed;
        _target = target;
        _profile = profile;
        var body = profile ?? NavProfile.Biped;
        _radius = body.RadiusMeters;
        _height = body.HeightMeters;
        if (GetParent() is not Node3D puppet || !puppet.IsInsideTree() || !NavMapState.TryFindPath(puppet.GetWorld3D(), puppet.GlobalPosition, target, out var path, NavMapState.ReachTolerance, profile))
        {
            if (!_failNoted && GetParent() is Node3D from)
            {
                _failNoted = true;
                GD.Print($"[Nav] {from.Name}: no path from {from.GlobalPosition} to {target}" + (from.IsInsideTree() ? "" : " (puppet not in tree)") + "; the walk fails.");
            }
            Halt();
            EmitSignal(SignalName.Failed);
            return false;
        }
        var navMap = puppet.GetWorld3D().NavigationMap;
        Path = SmoothWaypoints(navMap, path, _radius);
        _planPending = false;
        _doorRevision = NavMapState.DoorRevision(navMap);
        _topologyRevision = NavMapState.TopologyRevision(navMap);
        _next = 0;
        _stuckTime = 0f;
        _stuckFrom = puppet.GlobalPosition;
        SetMoving(true);
        return true;
    }

    private bool Steer(Node3D puppet, float step)
    {
        var heading = Path[_next] - puppet.GlobalPosition;
        heading.Y = 0f;
        if (heading.LengthSquared() < 1e-6f) return false;
        var push = Neighbours(puppet, heading.Normalized());
        var length = (float)push.Length();
        if (length < 1e-4f) return false;
        if (length > NavSteering.MaxPush) push *= NavSteering.MaxPush / length;
        var moved = puppet.GlobalPosition + push * step;
        puppet.GlobalPosition = NavigationServer3D.MapGetClosestPoint(puppet.GetWorld3D().NavigationMap, moved);
        return true;
    }

    private Vector3 Neighbours(Node3D puppet, Vector3 heading)
    {
        if (NavWalkerMotion.Hidden(puppet)) return Vector3.Zero;
        var here = puppet.GlobalPosition;
        var sum = Vector3.Zero;
        foreach (var other in Live)
        {
            if (other == this || other._body is not { } body) continue;
            var there = body.GlobalPosition;
            if (Math.Abs(there.Y - here.Y) > _height) continue;
            sum += NavSteering.Push(here, heading, _radius, there, other._radius);
        }
        return sum;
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
            return;
        }
        if (++_stuckRepaths > MaxStuckRepaths)
        {
            Halt();
            EmitSignal(SignalName.Failed);
            return;
        }
        Plan(_target, _speed, _profile);
    }

    private static Vector3[] SmoothWaypoints(Rid map, Vector3[] raw, float agentRadius)
    {
        if (raw.Length < 3) return raw;
        var input = new NavPoint3[raw.Length];
        for (int i = 0; i < raw.Length; i++)
            input[i] = new NavPoint3((float)raw[i].X, (float)raw[i].Y, (float)raw[i].Z);

        float cornerRadius = MathF.Min(NavPathSmoother.DefaultCornerRadiusMeters, MathF.Max(0.25f, agentRadius * 1.5f));
        var smoothed = NavPathSmoother.Smooth(input, cornerRadius, NavPathSmoother.DefaultSubdivisions, sample =>
        {
            var probe = new Vector3(sample.X, sample.Y, sample.Z);
            var closest = NavigationServer3D.MapGetClosestPoint(map, probe);
            double dx = closest.X - sample.X;
            double dz = closest.Z - sample.Z;
            return dx * dx + dz * dz <= NavPathSmoother.MaxContainmentDriftMeters * NavPathSmoother.MaxContainmentDriftMeters;
        });

        var result = new Vector3[smoothed.Length];
        for (int i = 0; i < smoothed.Length; i++)
            result[i] = new Vector3(smoothed[i].X, smoothed[i].Y, smoothed[i].Z);
        return result;
    }

    private void Finish()
    {
        Halt();
        EmitSignal(SignalName.Arrived);
    }

    private void BeginTurn()
    {
        _turnLeft = 0f;
        if (GetParent() is Node3D puppet && NavWalkerMotion.TryBeginTurn(puppet, Path, out var turnLeft, out var turnRate))
        {
            _turnLeft = turnLeft;
            _turnRate = turnRate;
        }
    }

    private void Halt()
    {
        _turnLeft = 0f;
        _planPending = false;
        Path = [];
        _next = 0;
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
