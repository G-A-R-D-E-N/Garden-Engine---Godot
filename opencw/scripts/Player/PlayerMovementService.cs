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
    private bool _warnedStandUnchecked;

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
        if (!_body.TestMove(from, ahead)) return;

        using var landing = new KinematicCollision3D();
        for (float probe = Tuning.StepMin; probe < Tuning.StepMax + 0.04f; probe += 0.04f)
        {
            float clearance = Mathf.Min(probe, Tuning.StepMax);
            var raised = from;
            raised.Origin += Vector3.Up * clearance;
            if (_body.TestMove(from, Vector3.Up * clearance)) return;
            if (_body.TestMove(raised, ahead)) continue;
            raised.Origin += ahead;
            if (!_body.TestMove(raised, Vector3.Down * clearance, landing)) continue;
            float lift = clearance + (float)landing.GetTravel().Y;
            if (!PlayerMovementKinematics.IsStepLandingValid(
                lift,
                Tuning.StepMin,
                Tuning.StepMax,
                landing.GetPosition().Y - from.Origin.Y,
                landing.GetNormal().Dot(Vector3.Up),
                Mathf.Cos(_body.FloorMaxAngle))) continue;
            _body.GlobalPosition += Vector3.Up * lift;
            return;
        }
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
        using var shape = new CapsuleShape3D
        {
            Radius = _context.CapsuleRadius(),
            Height = Tuning.StandTall - 0.02f,
        };
        var transform = _body.GlobalTransform;
        transform.Origin += Vector3.Up * (Tuning.StandTall * 0.5f + 0.01f);
        using var query = new PhysicsShapeQueryParameters3D
        {
            Shape = shape, Transform = transform, CollisionMask = _body.CollisionMask,
            Exclude = new Godot.Collections.Array<Rid> { _body.GetRid() },
        };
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

        if (_body.IsOnFloor())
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

        if (_context.Thrust(_body.IsOnFloor(), dt) is { } thrust) velocity.Y = Mathf.Max(velocity.Y, thrust);

        Vector3 wish = _body.Transform.Basis * new Vector3(move.X, 0f, -move.Y);
        wish.Y = 0f;

        Vector3 target = wish * _context.SpeedOfMove(move);
        var horiz = new Vector3(velocity.X, 0f, velocity.Z);
        float maxDelta = PlayerMovementKinematics.ComputeHorizontalStep(
            (float)target.LengthSquared(),
            (float)horiz.LengthSquared(),
            Tuning.Accel,
            Tuning.Decel,
            _body.IsOnFloor(),
            Tuning.AirSteer,
            dt);
        horiz = horiz.MoveToward(target, maxDelta);
        velocity.X = horiz.X;
        velocity.Z = horiz.Z;

        _body.Velocity = velocity;
        _body.MoveAndSlide();
        ClutterPhysicsLive.WakeBumped(_body, velocity);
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
