using System;
using Godot;

namespace OpenCommonwealth;

internal sealed class PlayerMovementState
{
    public double Yaw;
    public float Gravity = 9.8f;
    public bool AnimationAdvanced;
    public double RootFallSpeed;
}

internal readonly record struct PlayerMovementTuning(
    float StandHeight,
    float StandEyeHeight,
    float Acceleration,
    float Deceleration,
    float AirControl,
    float JumpHeight,
    float StepProbe,
    float MinStepHeight,
    float StepHeight,
    float ReverseDirectionThreshold);

internal sealed record PlayerMovementContext(
    CharacterBody3D Body,
    PlayerMovementState State,
    Func<PlayerMovementTuning> Tuning,
    Func<Basis> CameraBasis,
    Func<float> CapsuleRadius,
    Func<double> WaterSurface,
    Func<Vector2, float> CurrentSpeed,
    Func<bool, float, float?> JetpackThrust,
    Func<MoveDriver> Driver,
    Func<MoveDriver, bool> RequestDriver,
    Func<AnimationGraphBridge?> AnimationBridge,
    Func<double?> LastMoveHeading,
    Action<double?> SetLastMoveHeading,
    Action Jumped);

internal sealed class PlayerMovementService
{
    private readonly PlayerMovementContext _context;
    private readonly CharacterBody3D _body;
    private readonly PlayerMovementState _state;

    public PlayerMovementService(PlayerMovementContext context)
    {
        _context = context;
        _body = context.Body;
        _state = context.State;
    }

    private PlayerMovementTuning Tuning => _context.Tuning();

    private float PlanarSpeed => (float)new Vector2((float)_body.Velocity.X, (float)_body.Velocity.Z).Length();

    public void ApplySwimming(Vector2 move, float elevate, float dt)
    {
        Vector3 direction = _context.CameraBasis() * new Vector3(move.X, 0f, -move.Y);
        direction += Vector3.Up * elevate;
        if (direction.LengthSquared() > 1f) direction = direction.Normalized();
        float speed = _context.CurrentSpeed(move.LengthSquared() > 0f ? move : new Vector2(0, 1));
        var target = direction * speed;
        if (direction.LengthSquared() < 0.001f)
            target.Y = Mathf.Clamp(_context.WaterSurface() - Tuning.StandEyeHeight - _body.GlobalPosition.Y, -1.0, 1.0);
        _body.Velocity = _body.Velocity.MoveToward(target, Tuning.Acceleration * dt);
        if (_body.Velocity.Y > 0f && dt > 0f)
        {
            double rise = Math.Max(0.0, _context.WaterSurface() - Tuning.StandEyeHeight - _body.GlobalPosition.Y);
            _body.Velocity = new Vector3(_body.Velocity.X, Math.Min(_body.Velocity.Y, rise / dt), _body.Velocity.Z);
        }
        _body.MoveAndSlide();
    }

    public Vector2 LocalPlanarVelocity()
    {
        Vector3 local = _body.Transform.Basis.Inverse() * new Vector3(_body.Velocity.X, 0f, _body.Velocity.Z);
        return new Vector2((float)local.X, (float)-local.Z);
    }

    public void ClimbStep(Vector2 move)
    {
        if (!_body.IsOnFloor() || move.LengthSquared() < 0.01) return;

        Vector3 ahead = _body.Transform.Basis * new Vector3(move.X, 0f, -move.Y);
        ahead.Y = 0f;
        if (ahead.LengthSquared() < 0.0001) return;
        ahead = ahead.Normalized() * Tuning.StepProbe;

        var from = _body.GlobalTransform;
        if (!_body.TestMove(from, ahead)) return;

        for (float probe = Tuning.MinStepHeight; probe < Tuning.StepHeight + 0.04f; probe += 0.04f)
        {
            float clearance = Mathf.Min(probe, Tuning.StepHeight);
            var raised = from;
            raised.Origin += Vector3.Up * clearance;
            if (_body.TestMove(from, Vector3.Up * clearance)) return;
            if (_body.TestMove(raised, ahead)) continue;
            raised.Origin += ahead;
            var landing = new KinematicCollision3D();
            if (!_body.TestMove(raised, Vector3.Down * clearance, landing)) continue;
            float lift = clearance + (float)landing.GetTravel().Y;
            if (lift < Tuning.MinStepHeight || lift > Tuning.StepHeight ||
                landing.GetPosition().Y - from.Origin.Y > Tuning.StepHeight + 0.001f ||
                landing.GetNormal().Dot(Vector3.Up) < Mathf.Cos(_body.FloorMaxAngle)) continue;
            _body.GlobalPosition += Vector3.Up * lift;
            return;
        }
    }

    public bool CanStand()
    {
        var shape = new CapsuleShape3D
        {
            Radius = _context.CapsuleRadius(),
            Height = Tuning.StandHeight - 0.02f,
        };
        var transform = _body.GlobalTransform;
        transform.Origin += Vector3.Up * (Tuning.StandHeight * 0.5f + 0.01f);
        var query = new PhysicsShapeQueryParameters3D
        {
            Shape = shape, Transform = transform, CollisionMask = _body.CollisionMask,
            Exclude = new Godot.Collections.Array<Rid> { _body.GetRid() },
        };
        return _body.GetWorld3D().DirectSpaceState.IntersectShape(query, 1).Count == 0;
    }

    public void ApplyMotion(Vector2 move, bool jump, float dt)
    {
        Vector3 velocity = _body.Velocity;

        if (_body.IsOnFloor())
        {
            if (jump)
            {
                velocity.Y = Mathf.Sqrt(2f * _state.Gravity * Tuning.JumpHeight);
                _context.Jumped();
            }
            else velocity.Y = 0f;
        }
        else
            velocity.Y -= _state.Gravity * dt;

        if (_context.JetpackThrust(_body.IsOnFloor(), dt) is { } thrust) velocity.Y = Mathf.Max(velocity.Y, thrust);

        Vector3 wish = _body.Transform.Basis * new Vector3(move.X, 0f, -move.Y);
        wish.Y = 0f;

        Vector3 target = wish * _context.CurrentSpeed(move);
        var horiz = new Vector3(velocity.X, 0f, velocity.Z);
        float rate = target.LengthSquared() > horiz.LengthSquared() ? Tuning.Acceleration : Tuning.Deceleration;
        horiz = horiz.MoveToward(target, rate * dt * (_body.IsOnFloor() ? 1f : Tuning.AirControl));
        velocity.X = horiz.X;
        velocity.Z = horiz.Z;

        _body.Velocity = velocity;
        _body.MoveAndSlide();
    }

    public void UpdateReversal(Vector2 move)
    {
        if (move.LengthSquared() < 0.0001 || _context.Driver() != MoveDriver.ControlsDriven)
        { _context.SetLastMoveHeading(null); return; }
        double heading = Mathf.Atan2(move.X, move.Y);
        if (Tuning.ReverseDirectionThreshold >= 0 && _context.LastMoveHeading() is double previous && PlanarSpeed > 0.1f &&
            Math.Abs(Mathf.AngleDifference(previous, heading)) > Tuning.ReverseDirectionThreshold)
            _context.AnimationBridge()?.SendEvent("reverseDirection");
        _context.SetLastMoveHeading(heading);
    }

    public void AdvanceAnimation(double delta)
    {
        _state.AnimationAdvanced = true;
        _context.AnimationBridge()?.Publish();
        if (_context.AnimationBridge()?.Advance(delta) != true) _context.RequestDriver(MoveDriver.ControlsDriven);
    }

    public void ApplyRootMotion(float dt)
    {
        if (dt <= 0 || _context.AnimationBridge()?.IsUsingBehavior != true) return;
        _state.RootFallSpeed = _body.IsOnFloor() ? 0 : _state.RootFallSpeed - _state.Gravity * dt;
        _body.Velocity = _context.AnimationBridge()!.RootMotionPosition / dt + Vector3.Up * _state.RootFallSpeed;
        _state.Yaw += _context.AnimationBridge()!.RootMotionRotation.GetEuler().Y;
        _body.Rotation = new Vector3(0, _state.Yaw, 0);
        _body.MoveAndSlide();
    }
}
