using System;

namespace OpenCommonwealth;

public readonly record struct PlayerJumpClipSelection(
    bool InPlace,
    string JumpClip,
    string FallClip,
    string LandClip);

public readonly record struct PlayerLocomotionInput(
    float PlanarX,
    float PlanarY,
    float SpeedRatio,
    bool Grounded,
    bool IsWalking,
    bool IsSprinting,
    float SneakTarget);

public sealed class PlayerLocomotionBlendState
{
    public const float InPlaceJumpSpeedThreshold = 0.5f;
    public const float PlanarVelocityEpsilonSq = 0.0001f;

    public float BlendX { get; private set; }

    public float BlendY { get; private set; }

    public float Gait { get; private set; }

    public float Sprint { get; private set; }

    public float Sneak { get; private set; }

    public float Air { get; private set; }

    private float _airTime;

    public static PlayerJumpClipSelection SelectJumpClips(float planarSpeed)
    {
        bool inPlace = planarSpeed < InPlaceJumpSpeedThreshold;
        string prefix = inPlace ? "JumpInPlace" : "JumpRun";
        return new PlayerJumpClipSelection(inPlace, prefix, prefix + "Fall", prefix + "Land");
    }

    public void MarkJumpAir(float airDelay)
    {
        _airTime = airDelay;
    }

    public bool Step(
        float dt,
        float blendSharpness,
        float airDelay,
        float landAfterAirTime,
        PlayerLocomotionInput input)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
            return false;
        float sharpness = float.IsFinite(blendSharpness) && blendSharpness > 0f ? blendSharpness : 0f;
        float weight = sharpness > 0f ? 1f - MathF.Exp(-sharpness * dt) : 0f;
        float planarX = float.IsFinite(input.PlanarX) ? input.PlanarX : 0f;
        float planarY = float.IsFinite(input.PlanarY) ? input.PlanarY : 0f;
        float speedRatio = float.IsFinite(input.SpeedRatio) ? input.SpeedRatio : 0f;
        float sneakTarget = float.IsFinite(input.SneakTarget) ? input.SneakTarget : 0f;
        float lenSq = planarX * planarX + planarY * planarY;
        float targetX = 0f;
        float targetY = 0f;
        if (lenSq > PlanarVelocityEpsilonSq)
        {
            float scale = speedRatio / MathF.Sqrt(lenSq);
            targetX = planarX * scale;
            targetY = planarY * scale;
        }
        BlendX += (targetX - BlendX) * weight;
        BlendY += (targetY - BlendY) * weight;

        bool shouldLand = false;
        if (input.Grounded)
        {
            shouldLand = _airTime >= landAfterAirTime;
            _airTime = 0f;
        }
        else
        {
            _airTime += dt;
        }

        float gaitTarget = input.IsWalking ? 0f : 1f;
        float sprintTarget = input.IsSprinting ? 1f : 0f;
        float airTarget = _airTime > airDelay ? 1f : 0f;
        Gait += (gaitTarget - Gait) * weight;
        Sprint += (sprintTarget - Sprint) * weight;
        Sneak += (sneakTarget - Sneak) * weight;
        Air += (airTarget - Air) * weight;
        return shouldLand;
    }
}

public enum PlayerFacingAction
{
    Hold,
    FadeOutAndLerp,
    MoveToward,
    StartTurn,
}

public readonly record struct PlayerFacingInput(
    double BodyYaw,
    float Dt,
    bool Grounded,
    float PlanarSpeed,
    string CameraName,
    bool Turning);

public readonly record struct PlayerFacingConfig(double TurnThreshold, float MoveFaceSharpness);

public readonly record struct PlayerFacingStep(PlayerFacingAction Action, string? TurnClipName);

public sealed class PlayerFacingTracker
{
    public const float IdleFacingSpeedThreshold = 0.2f;
    public const float FallbackTurnClipLength = 0.5f;
    public const double Turn180Threshold = MathF.PI * 0.75f;
    public const double TurnBlendOutTrim = 0.15;
    public const double MinTurnDuration = 0.2;
    public const string FirstPersonCameraName = "FirstPerson";

    private double _lag;
    private double _lastYaw;
    private double _turnRate;

    public double Lag => _lag;

    public void Initialize(double initialYaw)
    {
        _lastYaw = double.IsFinite(initialYaw) ? initialYaw : 0.0;
    }

    public void Reset(double bodyYaw)
    {
        _lag = 0.0;
        _lastYaw = double.IsFinite(bodyYaw) ? bodyYaw : 0.0;
    }

    public void BeginTurn(float clipLength)
    {
        double safeLength = float.IsFinite(clipLength) ? clipLength : FallbackTurnClipLength;
        double duration = Math.Max(MinTurnDuration, safeLength - TurnBlendOutTrim);
        _turnRate = Math.Abs(_lag) / duration;
    }

    public PlayerFacingStep Step(PlayerFacingInput input, PlayerFacingConfig config)
    {
        if (!double.IsFinite(input.BodyYaw) || !float.IsFinite(input.Dt) || input.Dt < 0f)
            return new PlayerFacingStep(PlayerFacingAction.Hold, null);
        _lag = WrapAngle(_lag - AngleDifference(_lastYaw, input.BodyYaw));
        _lastYaw = input.BodyYaw;
        bool idle = input.Grounded
            && input.PlanarSpeed < IdleFacingSpeedThreshold
            && input.CameraName != FirstPersonCameraName;
        if (!idle)
        {
            float sharpness = float.IsFinite(config.MoveFaceSharpness) && config.MoveFaceSharpness > 0f ? config.MoveFaceSharpness : 0f;
            float alpha = sharpness > 0f ? 1f - MathF.Exp(-sharpness * input.Dt) : 0f;
            _lag += (0.0 - _lag) * alpha;
            return new PlayerFacingStep(PlayerFacingAction.FadeOutAndLerp, null);
        }
        if (input.Turning)
        {
            double step = _turnRate * input.Dt;
            _lag = Math.Abs(_lag) <= step ? 0.0 : _lag + Math.Sign(-_lag) * step;
            return new PlayerFacingStep(PlayerFacingAction.MoveToward, null);
        }
        if (Math.Abs(_lag) > config.TurnThreshold)
        {
            string side = _lag < 0.0 ? "Left" : "Right";
            string angle = Math.Abs(_lag) > Turn180Threshold ? "180" : "90";
            return new PlayerFacingStep(PlayerFacingAction.StartTurn, $"RelaxedTurnInPlace{side}{angle}_NonLooping");
        }
        return new PlayerFacingStep(PlayerFacingAction.Hold, null);
    }

    private static double WrapAngle(double value)
    {
        const double min = -MathF.PI;
        const double range = MathF.PI * 2.0;
        return value - range * Math.Floor((value - min) / range);
    }

    private static double AngleDifference(double from, double to)
    {
        const double tau = MathF.PI * 2.0;
        double difference = (to - from) % tau;
        return 2.0 * difference % tau - difference;
    }
}

public static class PlayerAnimationCadence
{
    public const double ActiveInterval = 1.0 / 120.0;
    public const double IdleArmsInterval = 1.0 / 60.0;
    public const double HiddenBodyInterval = 1.0 / 30.0;

    public static double ArmsInterval(bool active) => active ? ActiveInterval : IdleArmsInterval;

    public static double BodyInterval(bool firstPerson, bool charGen) =>
        firstPerson && !charGen ? HiddenBodyInterval : ActiveInterval;

    public static bool TryConsume(ref double accum, double delta, double interval, bool force, out double step)
    {
        if (double.IsFinite(delta) && delta > 0.0)
            accum += delta;
        if (!force && accum + 1e-9 < interval)
        {
            step = 0.0;
            return false;
        }
        if (force || interval <= 0.0)
        {
            step = accum;
            accum = 0.0;
            return true;
        }
        double ticks = Math.Floor(accum / interval + 1e-9);
        if (ticks < 1.0)
        {
            step = 0.0;
            return false;
        }
        step = ticks * interval;
        accum -= step;
        if (accum < 0.0) accum = 0.0;
        return true;
    }
}
