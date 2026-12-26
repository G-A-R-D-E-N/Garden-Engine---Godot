using System;

namespace OpenCommonwealth.Services.Combat;

public enum CombatTacticKind
{
    Hold,
    Advance,
    FlankLeft,
    FlankRight,
    StrafeLeft,
    StrafeRight,
    Fallback,
    RetreatCover,
    CoverCrouch,
    CoverPeek,
    BlindFire,
    CircleMelee,
    ChargeMelee,
    Dodge,
    Cower,
}

public readonly record struct CombatTacticInput(
    bool Ranged,
    float DistanceMeters,
    float AttackRangeMeters,
    bool InCover,
    bool CoverAvailable,
    bool Suppressed,
    bool FriendlyBlockingLane,
    float LaneStrafeX,
    float LaneStrafeZ,
    bool IncomingExplosive,
    bool CorneredFlee,
    bool LegCrippled,
    float ClockSeconds,
    int ActorSeed,
    float FlankProbability = 0.35f,
    float StrafeProbability = 0.5f,
    float CircleProbability = 0.55f,
    float FallbackDistanceMeters = 4f);

public readonly record struct CombatTacticDecision(
    CombatTacticKind Kind,
    float MoveX,
    float MoveZ,
    bool Crouch,
    bool HoldFire,
    bool BlindFire,
    float SpeedScale = 1f);

/// <summary>Accumulates incoming fire suppression pressure for an NPC and decays it over time.</summary>
public sealed class CombatSuppression
{
    public const float PinThreshold = 0.65f;
    public const float DecayPerSecond = 0.28f;
    public const float HitPressure = 0.45f;
    public const float NearMissPressure = 0.22f;

    public float Level { get; private set; }
    public bool IsSuppressed => Level >= PinThreshold;

    public void AddHit(float amount = HitPressure)
    {
        if (float.IsFinite(amount) && amount > 0f)
            Level = Math.Min(1.5f, Level + amount);
    }

    public void AddNearMiss(float amount = NearMissPressure)
    {
        if (float.IsFinite(amount) && amount > 0f)
            Level = Math.Min(1.5f, Level + amount);
    }

    public void Tick(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f) return;
        Level = Math.Max(0f, Level - DecayPerSecond * dt);
    }

    public void Reset() => Level = 0f;
}

/// <summary>Translates crippled limb masks into combat AI penalties and behavioral flags.</summary>
public readonly record struct LimbCrippleEffects(
    bool LeftLegCrippled,
    bool RightLegCrippled,
    bool LeftArmCrippled,
    bool RightArmCrippled,
    bool HeadCrippled,
    bool RobotSelfDestruct)
{
    public bool AnyLegCrippled => LeftLegCrippled || RightLegCrippled;
    public bool AnyArmCrippled => LeftArmCrippled || RightArmCrippled;
    public float MoveSpeedScale => LeftLegCrippled && RightLegCrippled ? 0.5f : AnyLegCrippled ? 0.72f : 1f;

    public static LimbCrippleEffects FromMask(int limbMask, bool headCrippled, bool isRobot)
    {
        bool leftLeg = (limbMask & (1 << 0)) != 0;
        bool rightLeg = (limbMask & (1 << 1)) != 0;
        bool leftArm = (limbMask & (1 << 2)) != 0;
        bool rightArm = (limbMask & (1 << 3)) != 0;
        return new LimbCrippleEffects(
            leftLeg,
            rightLeg,
            leftArm,
            rightArm,
            headCrippled,
            RobotSelfDestruct: isRobot && leftArm && rightArm);
    }
}

/// <summary>Pure tactical combat movement selector (flank, strafe, fallback, cover peek, blind-fire, circle, cower).</summary>
public static class CombatTactics
{
    public const float PeekCycleSeconds = 3.2f;
    public const float PeekWindowSeconds = 1.15f;
    public const float StrafeSwitchSeconds = 2.1f;

    public static CombatTacticDecision Select(
        in CombatTacticInput input,
        float toTargetX,
        float toTargetZ)
    {
        if (input.CorneredFlee)
            return new CombatTacticDecision(CombatTacticKind.Cower, 0f, 0f, Crouch: true, HoldFire: true, BlindFire: false, SpeedScale: 0f);

        float len = MathF.Sqrt(toTargetX * toTargetX + toTargetZ * toTargetZ);
        float fx = len > 1e-4f ? toTargetX / len : 0f;
        float fz = len > 1e-4f ? toTargetZ / len : -1f;
        float rx = -fz;
        float rz = fx;
        float phaseSeed = Math.Abs(input.ActorSeed % 97) * 0.13f;
        float side = ((int)MathF.Floor((input.ClockSeconds + phaseSeed) / StrafeSwitchSeconds) & 1) == 0 ? 1f : -1f;

        if (input.IncomingExplosive)
            return new CombatTacticDecision(CombatTacticKind.Dodge, -fx, -fz, Crouch: false, HoldFire: true, BlindFire: false, SpeedScale: 1.35f);

        if (input.FriendlyBlockingLane)
        {
            float sx = float.IsFinite(input.LaneStrafeX) ? input.LaneStrafeX : rx * side;
            float sz = float.IsFinite(input.LaneStrafeZ) ? input.LaneStrafeZ : rz * side;
            return new CombatTacticDecision(
                sx * rx + sz * rz >= 0f ? CombatTacticKind.StrafeRight : CombatTacticKind.StrafeLeft,
                sx, sz, Crouch: false, HoldFire: true, BlindFire: false, SpeedScale: 0.9f);
        }

        if (input.InCover)
            return SelectInCover(in input);

        if (input.Ranged)
            return SelectRanged(in input, fx, fz, rx, rz, side);

        return SelectMelee(in input, fx, fz, rx, rz, side);
    }

    private static CombatTacticDecision SelectInCover(in CombatTacticInput input)
    {
        float cycle = (input.ClockSeconds + Math.Abs(input.ActorSeed % 31) * 0.17f) % PeekCycleSeconds;
        if (input.Suppressed)
        {
            bool blindFireWindow = input.Ranged && cycle < 0.75f;
            return new CombatTacticDecision(
                blindFireWindow ? CombatTacticKind.BlindFire : CombatTacticKind.CoverCrouch,
                0f, 0f,
                Crouch: true,
                HoldFire: !blindFireWindow,
                BlindFire: blindFireWindow,
                SpeedScale: 0f);
        }
        bool peeking = cycle < PeekWindowSeconds;
        return new CombatTacticDecision(
            peeking ? CombatTacticKind.CoverPeek : CombatTacticKind.CoverCrouch,
            0f, 0f,
            Crouch: !peeking,
            HoldFire: !peeking,
            BlindFire: false,
            SpeedScale: 0f);
    }

    private static CombatTacticDecision SelectRanged(in CombatTacticInput input, float fx, float fz, float rx, float rz, float side)
    {
        if (input.Suppressed && input.CoverAvailable)
            return new CombatTacticDecision(CombatTacticKind.RetreatCover, -fx * 0.8f + rx * side * 0.4f, -fz * 0.8f + rz * side * 0.4f, Crouch: false, HoldFire: true, BlindFire: false, SpeedScale: 1.15f);

        float fallbackDist = Math.Max(1.5f, input.FallbackDistanceMeters);
        if (input.DistanceMeters < fallbackDist)
            return new CombatTacticDecision(CombatTacticKind.Fallback, -fx + rx * side * 0.35f, -fz + rz * side * 0.35f, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: input.LegCrippled ? 0.65f : 0.9f);

        if (input.LegCrippled && input.CoverAvailable)
            return new CombatTacticDecision(CombatTacticKind.RetreatCover, -fx * 0.6f + rx * side * 0.5f, -fz * 0.6f + rz * side * 0.5f, Crouch: true, HoldFire: false, BlindFire: false, SpeedScale: 0.7f);

        float rangeRatio = input.AttackRangeMeters > 0.1f ? input.DistanceMeters / input.AttackRangeMeters : 1f;
        if (rangeRatio > 0.75f && input.FlankProbability > 0f)
        {
            float mx = fx * 0.6f + rx * side * 0.8f;
            float mz = fz * 0.6f + rz * side * 0.8f;
            return new CombatTacticDecision(side > 0f ? CombatTacticKind.FlankRight : CombatTacticKind.FlankLeft, mx, mz, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: 0.95f);
        }

        if (input.StrafeProbability > 0f)
            return new CombatTacticDecision(side > 0f ? CombatTacticKind.StrafeRight : CombatTacticKind.StrafeLeft, rx * side, rz * side, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: 0.75f);

        return new CombatTacticDecision(CombatTacticKind.Hold, 0f, 0f, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: 0f);
    }

    private static CombatTacticDecision SelectMelee(in CombatTacticInput input, float fx, float fz, float rx, float rz, float side)
    {
        if (input.LegCrippled && input.CoverAvailable && input.DistanceMeters > input.AttackRangeMeters * 1.5f)
            return new CombatTacticDecision(CombatTacticKind.RetreatCover, -fx, -fz, Crouch: true, HoldFire: true, BlindFire: false, SpeedScale: 0.65f);

        if (input.DistanceMeters > input.AttackRangeMeters * 1.8f)
            return new CombatTacticDecision(CombatTacticKind.ChargeMelee, fx + rx * side * 0.25f, fz + rz * side * 0.25f, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: 1.1f);

        if (input.CircleProbability > 0f)
            return new CombatTacticDecision(CombatTacticKind.CircleMelee, rx * side * 0.9f + fx * 0.25f, rz * side * 0.9f + fz * 0.25f, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: 0.85f);

        return new CombatTacticDecision(CombatTacticKind.Advance, fx, fz, Crouch: false, HoldFire: false, BlindFire: false, SpeedScale: 1f);
    }
}
