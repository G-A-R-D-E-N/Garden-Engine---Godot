using System;
using Godot;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth;

internal sealed class PlayerMovementState
{
    public double Yaw;
    public float Gravity = 9.8f;
    public bool AnimationAdvanced;
    public double RootFallSpeed;
}

internal readonly record struct PlayerMovementTuning(
    float StandTall,
    float StandEye,
    float Accel,
    float Decel,
    float AirSteer,
    float JumpRise,
    float StepAhead,
    float StepMin,
    float StepMax,
    float ReverseAngle);

internal sealed record PlayerMovementContext(
    CharacterBody3D Body,
    PlayerMovementState State,
    Func<PlayerMovementTuning> Tuning,
    Func<Basis> CameraBasis,
    Func<float> CapsuleRadius,
    Func<double> WaterSurface,
    Func<double> SubmergedDepthMeters,
    Func<Vector2, float> SpeedOfMove,
    Func<bool, float, float?> Thrust,
    Func<MoveDriver> ActiveDriver,
    Func<MoveDriver, bool> RequestDriver,
    Func<AnimationGraphBridge?> GraphBridge,
    Func<double?> LastMoveHeading,
    Action<double?> SetLastMoveHeading,
    Action Jumped);

internal sealed class PlayerMovementService
{
    private readonly PlayerMovementContext _context;
    private readonly CharacterBody3D _body;
    private readonly PlayerMovementState _state;
    private CapsuleShape3D? _standShape;
    private PhysicsShapeQueryParameters3D? _standQuery;
    private Godot.Collections.Array<Rid>? _standExclude;
    private bool _warnedStandUnchecked;
    private float _idleSlideElapsed;
    private bool _onStaticFloor;
    private Vector3 _lastIdlePos;
    private ulong _idleFloorId;
    private Transform3D _idleFloorTransform;

    public PlayerMovementService(PlayerMovementContext context)
    {
        _context = context;
        _body = context.Body;
        _state = context.State;
    }

    private PlayerMovementTuning Tuning => _context.Tuning();

    private float PlanarSpeed => (float)new Vector2((float)_body.Velocity.X, (float)_body.Velocity.Z).Length();

    public void ApplyNoClip(Vector2 move, float elevate, float dt)
    {
        if (!GodotObject.IsInstanceValid(_body)) return;
        _body.Velocity = Vector3.Zero;
        Vector3 direction = _context.CameraBasis() * new Vector3(move.X, 0f, -move.Y) + Vector3.Up * elevate;
        _body.GlobalPosition += direction * (_context.SpeedOfMove(new Vector2(0, 1)) * 2f * dt);
    }

    public void ApplySwimming(Vector2 move, float elevate, float dt)
    {
        if (!GodotObject.IsInstanceValid(_body)) return;
        Vector3 direction = _context.CameraBasis() * new Vector3(move.X, 0f, -move.Y);
        direction += Vector3.Up * elevate;
        if (direction.LengthSquared() > 1f) direction = direction.Normalized();
        float speed = _context.SpeedOfMove(move.LengthSquared() > 0f ? move : new Vector2(0, 1));
        var target = direction * speed;
        double submergedDepth = _context.SubmergedDepthMeters();
        double restSurface = _context.WaterSurface() + (double.IsFinite(submergedDepth) && submergedDepth > 0 ? submergedDepth : 0);
        double restY = SwimRules.BuoyantTargetY(_context.WaterSurface(), Tuning.StandEye, submergedDepth);
        if (direction.LengthSquared() < 0.001f)
            target.Y = PlayerMovementKinematics.ComputeSwimIdleVerticalTarget(restSurface, Tuning.StandEye, _body.GlobalPosition.Y);
        _body.Velocity = _body.Velocity.MoveToward(target, Tuning.Accel * dt);
        if (_body.Velocity.Y > 0f && dt > 0f && double.IsFinite(restY))
        {
            double clampedY = PlayerMovementKinematics.ClampSwimRiseVelocity(_body.Velocity.Y, restSurface, Tuning.StandEye, _body.GlobalPosition.Y, dt);
            _body.Velocity = new Vector3(_body.Velocity.X, clampedY, _body.Velocity.Z);
        }
        _body.MoveAndSlide();
    }

    public Vector2 LocalPlanarVelocity()
    {
        if (!GodotObject.IsInstanceValid(_body)) return Vector2.Zero;
        Vector3 local = _body.Transform.Basis.Inverse() * new Vector3(_body.Velocity.X, 0f, _body.Velocity.Z);
        return new Vector2((float)local.X, (float)-local.Z);
    }

    public void ClimbStep(Vector2 move)
    {
        if (!GodotObject.IsInstanceValid(_body) || !_body.IsOnFloor() || move.LengthSquared() < 0.01) return;

        Vector3 ahead = _body.Transform.Basis * new Vector3(move.X, 0f, -move.Y);
        ahead.Y = 0f;
        if (ahead.LengthSquared() < 0.0001) return;
        ahead = ahead.Normalized() * Tuning.StepAhead;

        var from = _body.GlobalTransform;
        using var blocker = new KinematicCollision3D();
        if (!_body.TestMove(from, ahead, blocker)) return;

        double cosFloorMax = Mathf.Cos(_body.FloorMaxAngle);
        if (blocker.GetNormal().Dot(Vector3.Up) >= cosFloorMax) return;

        float clearance = Tuning.StepMax;
        using var ceiling = new KinematicCollision3D();
        if (_body.TestMove(from, Vector3.Up * clearance, ceiling))
        {
            clearance = (float)ceiling.GetTravel().Y;
            if (clearance < Tuning.StepMin) return;
        }

        var raised = from;
        raised.Origin += Vector3.Up * clearance;
        if (_body.TestMove(raised, ahead))
        {
            const int probeSteps = 4;
            float span = clearance - Tuning.StepMin;
            bool cleared = false;
            if (span > 0.01f)
            {
                for (int i = 1; i <= probeSteps; i++)
                {
                    float candidate = MathF.Max(Tuning.StepMin, clearance - span * i / probeSteps);
                    raised = from;
                    raised.Origin += Vector3.Up * candidate;
                    if (!_body.TestMove(raised, ahead))
                    {
                        clearance = candidate;
                        cleared = true;
                        break;
                    }
                }
            }
            if (!cleared) return;
        }

        raised.Origin += ahead;
        using var landing = new KinematicCollision3D();
        if (!_body.TestMove(raised, Vector3.Down * clearance, landing)) return;

        float lift = clearance + (float)landing.GetTravel().Y;
        if (!PlayerMovementKinematics.IsStepLandingValid(
            lift,
            Tuning.StepMin,
            Tuning.StepMax,
            landing.GetPosition().Y - from.Origin.Y,
            landing.GetNormal().Dot(Vector3.Up),
            cosFloorMax)) return;

        _body.GlobalPosition += Vector3.Up * lift;
    }

    public bool CanStand()
    {
        if (!GodotObject.IsInstanceValid(_body) || _body.GetWorld3D() is not { } world || world.DirectSpaceState is not { } space)
        {
            if (!_warnedStandUnchecked)
            {
                _warnedStandUnchecked = true;
                GD.PushWarning("[PlayerMovement] stand clearance not checked: the body or its physics space is unavailable; staying crouched.");
            }
            return false;
        }
        var shape = _standShape ??= new CapsuleShape3D();
        shape.Radius = _context.CapsuleRadius();
        shape.Height = Tuning.StandTall - 0.02f;
        var transform = _body.GlobalTransform;
        transform.Origin += Vector3.Up * (Tuning.StandTall * 0.5f + 0.01f);
        var exclude = _standExclude ??= new Godot.Collections.Array<Rid> { default };
        exclude[0] = _body.GetRid();
        var query = _standQuery ??= new PhysicsShapeQueryParameters3D { Shape = shape, Exclude = exclude };
        query.Transform = transform;
        query.CollisionMask = _body.CollisionMask;
        var hits = space.IntersectShape(query, 1);
        var clear = hits.Count == 0;
        for (int i = 0; i < hits.Count; i++)
            hits[i].Dispose();
        return clear;
    }

    public void ApplyMotion(Vector2 move, bool jump, float dt)
    {
        if (!GodotObject.IsInstanceValid(_body)) return;
        Vector3 velocity = _body.Velocity;

        bool onFloor = _body.IsOnFloor();
        if (onFloor)
        {
            if (jump)
            {
                velocity.Y = PlayerMovementKinematics.ComputeJumpVelocity(_state.Gravity, Tuning.JumpRise);
                _context.Jumped();
            }
            else velocity.Y = 0f;
        }
        else
            velocity.Y -= _state.Gravity * dt;

        float? thrust = _context.Thrust(onFloor, dt);
        PowerArmorAudio.JetpackThrusting = thrust is not null;
        if (thrust is { } thrustVal)
            velocity.Y = PlayerMovementKinematics.ApplyJetpackThrust((float)velocity.Y, thrustVal * Services.WorldScale.Fo4UnitsPerMeter, _state.Gravity, dt, onFloor);

        Vector3 wish = _body.Transform.Basis * new Vector3(move.X, 0f, -move.Y);
        wish.Y = 0f;

        Vector3 target = wish * _context.SpeedOfMove(move);
        var horiz = new Vector3(velocity.X, 0f, velocity.Z);
        float maxDelta = PlayerMovementKinematics.ComputeHorizontalStep(
            (float)target.LengthSquared(),
            (float)horiz.LengthSquared(),
            Tuning.Accel,
            Tuning.Decel,
            onFloor,
            Tuning.AirSteer,
            dt);
        horiz = horiz.MoveToward(target, maxDelta);
        velocity.X = horiz.X;
        velocity.Z = horiz.Z;

        bool stationary = onFloor && _onStaticFloor && !jump && thrust is null
            && move == Vector2.Zero
            && velocity.LengthSquared() < 1e-6f
            && _body.GetPlatformVelocity().LengthSquared() < 1e-6f;
        if (stationary)
        {
            var pos = _body.GlobalPosition;
            if (_idleSlideElapsed + dt < 0.10f && pos.DistanceSquaredTo(_lastIdlePos) < 1e-8 && IsIdleFloorStillValid())
            {
                _idleSlideElapsed += dt;
                if (_body.Velocity.LengthSquared() >= 1e-6f) _body.Velocity = Vector3.Zero;
                return;
            }
            _idleSlideElapsed = 0f;
            _lastIdlePos = pos;
        }
        else
        {
            _idleSlideElapsed = 0f;
        }

        _body.Velocity = velocity;
        _body.MoveAndSlide();
        _onStaticFloor = AllSlideCollidersStatic();
        if (velocity.LengthSquared() >= 1e-6f)
            ClutterPhysicsLive.WakeBumped(_body, velocity);
    }

    private bool AllSlideCollidersStatic()
    {
        _idleFloorId = 0;
        int count = _body.GetSlideCollisionCount();
        if (count == 0) return false;
        StaticBody3D? floorBody = null;
        for (int i = 0; i < count; i++)
        {
            var col = _body.GetSlideCollision(i);
            if (col?.GetCollider() is not StaticBody3D sb || sb is AnimatableBody3D)
                return false;
            if (floorBody == null && col.GetNormal().Dot(_body.UpDirection) > 0.5f)
                floorBody = sb;
        }
        if (floorBody == null) return false;
        _idleFloorId = floorBody.GetInstanceId();
        _idleFloorTransform = floorBody.GlobalTransform;
        return true;
    }

    private bool IsIdleFloorStillValid()
    {
        if (_idleFloorId == 0 || !GodotObject.IsInstanceIdValid(_idleFloorId)) return false;
        if (GodotObject.InstanceFromId(_idleFloorId) is not StaticBody3D sb || !sb.IsInsideTree()) return false;
        return (sb.CollisionLayer & _body.CollisionMask) != 0 && sb.GlobalTransform == _idleFloorTransform;
    }

    public void UpdateReversal(Vector2 move)
    {
        if (move.LengthSquared() < 0.0001 || _context.ActiveDriver() != MoveDriver.ControlsDriven)
        { _context.SetLastMoveHeading(null); return; }
        double heading = Mathf.Atan2(move.X, move.Y);
        if (_context.LastMoveHeading() is double previous &&
            PlayerMovementKinematics.ShouldTriggerReversal(previous, heading, PlanarSpeed, Tuning.ReverseAngle))
            _context.GraphBridge()?.SendEvent("reverseDirection");
        _context.SetLastMoveHeading(heading);
    }

    public void AdvanceAnimation(double delta)
    {
        _state.AnimationAdvanced = true;
        _context.GraphBridge()?.Publish();
        if (_context.GraphBridge()?.Advance(delta) != true) _context.RequestDriver(MoveDriver.ControlsDriven);
    }

    public void ApplyRootMotion(float dt)
    {
        if (dt <= 0 || !GodotObject.IsInstanceValid(_body) || _context.GraphBridge()?.IsUsingBehavior != true) return;
        _state.RootFallSpeed = _body.IsOnFloor() ? 0 : _state.RootFallSpeed - _state.Gravity * dt;
        _body.Velocity = _context.GraphBridge()!.RootMotionPosition / dt + Vector3.Up * _state.RootFallSpeed;
        _state.Yaw += _context.GraphBridge()!.RootMotionRotation.GetEuler().Y;
        _body.Rotation = new Vector3(0, _state.Yaw, 0);
        _body.MoveAndSlide();
    }
}
