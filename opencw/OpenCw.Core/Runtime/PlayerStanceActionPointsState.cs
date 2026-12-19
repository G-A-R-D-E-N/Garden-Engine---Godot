using System;

namespace OpenCommonwealth.Core;

public readonly record struct PlayerCrouchHeights(
    float CrouchHeight,
    float StandHeight,
    float CrouchEyeHeight,
    float StandEyeHeight,
    float Speed);

public sealed class PlayerStanceActionPointsState
{
    public float CurrentEye { get; set; } = 1.6f;

    public bool WasGrounded { get; set; } = true;

    public bool WasCrouching { get; set; }

    public float ActionPoints { get; set; }

    public float RecoveryDelay { get; set; }

    public bool SprintExhausted { get; set; }

    public bool CanSprint => !SprintExhausted && ActionPoints > 0f;

    public void Initialize(float standEyeHeight, float maxActionPoints)
    {
        CurrentEye = standEyeHeight;
        ActionPoints = MathF.Max(0f, maxActionPoints);
    }

    public static (float X, float Y) ResolveWish(float moveX, float moveY, bool allowsMovement, bool autoMove)
    {
        if (!allowsMovement)
        {
            return (0f, 0f);
        }
        float cleanX = float.IsFinite(moveX) ? moveX : 0f;
        float cleanY = float.IsFinite(moveY) ? moveY : 0f;
        double x = cleanX;
        double y = cleanY;
        double lenSq = x * x + y * y;
        if (lenSq < 0.0001 && autoMove)
        {
            return (0f, 1f);
        }
        if (lenSq > 1.0)
        {
            double inv = 1.0 / Math.Sqrt(lenSq);
            return ((float)(x * inv), (float)(y * inv));
        }
        return (cleanX, cleanY);
    }

    public float StepCrouch(float dt, bool crouched, float currentHeight, PlayerCrouchHeights heights)
    {
        if (!float.IsFinite(dt) || dt <= 0f || !float.IsFinite(heights.Speed) || heights.Speed <= 0f)
        {
            return currentHeight;
        }
        float step = heights.Speed * dt;
        float targetHeight = crouched ? heights.CrouchHeight : heights.StandHeight;
        float targetEye = crouched ? heights.CrouchEyeHeight : heights.StandEyeHeight;
        CurrentEye = MoveToward(CurrentEye, targetEye, step);
        return MoveToward(currentHeight, targetHeight, step);
    }

    public bool UpdateActionPoints(
        float dt,
        bool sprintingAndMoving,
        float maxActionPoints,
        float sprintCost,
        float recovery,
        float recoveryDelay)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
        {
            return false;
        }
        float cleanMax = NonNegative(maxActionPoints);
        if (sprintingAndMoving)
        {
            ActionPoints = MathF.Max(0f, ActionPoints - NonNegative(sprintCost) * dt);
            RecoveryDelay = NonNegative(recoveryDelay);
            if (ActionPoints <= 0f)
            {
                SprintExhausted = true;
                return true;
            }
            return false;
        }
        if (RecoveryDelay > 0f)
        {
            RecoveryDelay = MathF.Max(0f, RecoveryDelay - dt);
        }
        else
        {
            ActionPoints = MathF.Min(cleanMax, ActionPoints + NonNegative(recovery) * dt);
        }
        return false;
    }

    public void SpendActionPoints(float cost, float recoveryDelay)
    {
        if (!float.IsFinite(cost) || cost <= 0f)
        {
            return;
        }
        ActionPoints = MathF.Max(0f, ActionPoints - cost);
        RecoveryDelay = MathF.Max(0f, recoveryDelay);
    }

    public void ReportState(bool isOnFloor, bool isSwimming, bool isSneaking, out bool landed, out bool? crouchChanged)
    {
        bool grounded = isOnFloor && !isSwimming;
        landed = grounded && !WasGrounded;
        WasGrounded = grounded;

        if (isSneaking != WasCrouching)
        {
            WasCrouching = isSneaking;
            crouchChanged = isSneaking;
        }
        else
        {
            crouchChanged = null;
        }
    }

    private static float MoveToward(float from, float to, float delta) =>
        MathF.Abs(to - from) <= delta ? to : from + MathF.Sign(to - from) * delta;

    private static float NonNegative(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0f;
}
