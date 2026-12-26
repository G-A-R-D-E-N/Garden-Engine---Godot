using System;
using System.Numerics;

namespace OpenCommonwealth.Services.Physics;

public enum ClothScheduleLod : byte
{
    High,
    Low,
    Off,
}

[Flags]
public enum ClothActorStateFlags : byte
{
    None = 0,
    Dead = 1 << 0,
    KnockedOut = 1 << 1,
    Seated = 1 << 2,
    Swimming = 1 << 3,
}

public readonly record struct ClothInstanceQuery(
    int Id,
    Vector3 Position,
    Vector3 Forward,
    float DistanceSquared,
    ClothActorStateFlags ActorState,
    bool HasPreviousPose,
    Vector3 PreviousPosition,
    Vector3 PreviousForward);

public readonly record struct ClothScheduleDecision(
    int Id,
    ClothScheduleLod Lod,
    bool ShouldStep,
    bool ShouldReset,
    bool PausedByActorState,
    bool BudgetExhausted,
    Vector3 WindVelocity);

public sealed class ClothWorldScheduler
{
    public const int WindBucketCount = 10;
    public const float DefaultHighDistanceMeters = 15.0f;
    public const float DefaultLowDistanceMeters = 35.0f;
    public const int DefaultMaxInstancesPerFrame = 24;
    public const double DefaultCpuBudgetMs = 2.0;
    public const float DefaultTeleportDistanceMeters = 2.0f;
    public const float DefaultTeleportAngleRadians = MathF.PI * 0.5f;

    private readonly Vector3[] _windBuckets = new Vector3[WindBucketCount];

    public float HighDistanceMeters { get; }
    public float LowDistanceMeters { get; }
    public float TeleportDistanceMeters { get; }
    public float TeleportAngleRadians { get; }
    public int MaxInstancesPerFrame { get; private set; }
    public double CpuBudgetMs { get; private set; }
    public int SteppedThisFrame { get; private set; }

    public ClothWorldScheduler(
        float highDistanceMeters = DefaultHighDistanceMeters,
        float lowDistanceMeters = DefaultLowDistanceMeters,
        float teleportDistanceMeters = DefaultTeleportDistanceMeters,
        float teleportAngleRadians = DefaultTeleportAngleRadians)
    {
        HighDistanceMeters = float.IsFinite(highDistanceMeters) && highDistanceMeters >= 0f
            ? highDistanceMeters : DefaultHighDistanceMeters;
        LowDistanceMeters = float.IsFinite(lowDistanceMeters) && lowDistanceMeters >= HighDistanceMeters
            ? lowDistanceMeters : MathF.Max(HighDistanceMeters, DefaultLowDistanceMeters);
        TeleportDistanceMeters = float.IsFinite(teleportDistanceMeters) && teleportDistanceMeters > 0f
            ? teleportDistanceMeters : DefaultTeleportDistanceMeters;
        TeleportAngleRadians = float.IsFinite(teleportAngleRadians) && teleportAngleRadians > 0f
            ? MathF.Min(teleportAngleRadians, MathF.PI) : DefaultTeleportAngleRadians;
        MaxInstancesPerFrame = DefaultMaxInstancesPerFrame;
        CpuBudgetMs = DefaultCpuBudgetMs;
    }

    public void UpdateWindTable(
        float timeSeconds,
        Vector3 baseDirection,
        float baseSpeedMps,
        float gustAmplitudeMps = 1.5f)
    {
        float safeTime = float.IsFinite(timeSeconds) ? timeSeconds : 0f;
        float safeBase = float.IsFinite(baseSpeedMps) && baseSpeedMps >= 0f ? baseSpeedMps : 0f;
        float safeGust = float.IsFinite(gustAmplitudeMps) && gustAmplitudeMps >= 0f ? gustAmplitudeMps : 0f;
        Vector3 dir = baseDirection.LengthSquared() > 1e-8f && IsFinite(baseDirection)
            ? Vector3.Normalize(baseDirection)
            : Vector3.UnitX;

        for (int i = 0; i < WindBucketCount; i++)
        {
            float phase = i * (MathF.PI * 2f / WindBucketCount);
            float harmonic = 0.6f * MathF.Sin(safeTime * 1.1f + phase)
                + 0.4f * MathF.Cos(safeTime * 2.3f + phase * 1.7f);
            float speed = MathF.Max(0f, safeBase + safeGust * harmonic);
            _windBuckets[i] = dir * speed;
        }
    }

    public Vector3 SampleWindBucket(int bucketKey)
    {
        int index = ((bucketKey % WindBucketCount) + WindBucketCount) % WindBucketCount;
        return _windBuckets[index];
    }

    public void BeginFrame(
        int maxInstancesPerFrame = DefaultMaxInstancesPerFrame,
        double cpuBudgetMs = DefaultCpuBudgetMs)
    {
        MaxInstancesPerFrame = Math.Max(0, maxInstancesPerFrame);
        CpuBudgetMs = double.IsFinite(cpuBudgetMs) && cpuBudgetMs >= 0.0 ? cpuBudgetMs : 0.0;
        SteppedThisFrame = 0;
    }

    public ClothScheduleDecision Evaluate(in ClothInstanceQuery query, double elapsedFrameCpuMs)
    {
        bool paused = IsActorStatePaused(query.ActorState);
        var lod = ClassifyLod(query.DistanceSquared, HighDistanceMeters, LowDistanceMeters);
        bool reset = query.HasPreviousPose && ShouldResetForTeleport(
            query.PreviousPosition,
            query.Position,
            query.PreviousForward,
            query.Forward,
            TeleportDistanceMeters,
            TeleportAngleRadians);
        Vector3 wind = SampleWindBucket(query.Id);

        if (paused || lod == ClothScheduleLod.Off)
            return new ClothScheduleDecision(query.Id, lod, ShouldStep: false, ShouldReset: reset, PausedByActorState: paused, BudgetExhausted: false, wind);

        bool budgetHit = SteppedThisFrame >= MaxInstancesPerFrame
            || (double.IsFinite(elapsedFrameCpuMs) && elapsedFrameCpuMs >= CpuBudgetMs);
        if (budgetHit)
            return new ClothScheduleDecision(query.Id, lod, ShouldStep: false, ShouldReset: reset, PausedByActorState: false, BudgetExhausted: true, wind);

        SteppedThisFrame++;
        return new ClothScheduleDecision(query.Id, lod, ShouldStep: true, ShouldReset: reset, PausedByActorState: false, BudgetExhausted: false, wind);
    }

    public static ClothScheduleLod ClassifyLod(
        float distanceSquared,
        float highDistanceMeters = DefaultHighDistanceMeters,
        float lowDistanceMeters = DefaultLowDistanceMeters)
    {
        if (!float.IsFinite(distanceSquared) || distanceSquared < 0f)
            return ClothScheduleLod.Off;
        float high = float.IsFinite(highDistanceMeters) && highDistanceMeters >= 0f ? highDistanceMeters : 0f;
        float low = float.IsFinite(lowDistanceMeters) && lowDistanceMeters >= high ? lowDistanceMeters : high;
        if (distanceSquared <= high * high)
            return ClothScheduleLod.High;
        if (distanceSquared <= low * low)
            return ClothScheduleLod.Low;
        return ClothScheduleLod.Off;
    }

    public static bool IsActorStatePaused(ClothActorStateFlags state) =>
        (state & (ClothActorStateFlags.Dead | ClothActorStateFlags.KnockedOut | ClothActorStateFlags.Seated | ClothActorStateFlags.Swimming)) != 0;

    public static bool ShouldResetForTeleport(
        Vector3 previousPosition,
        Vector3 currentPosition,
        Vector3 previousForward,
        Vector3 currentForward,
        float maxDistanceMeters = DefaultTeleportDistanceMeters,
        float maxAngleRadians = DefaultTeleportAngleRadians)
    {
        if (!IsFinite(previousPosition) || !IsFinite(currentPosition))
            return true;
        if (float.IsFinite(maxDistanceMeters) && maxDistanceMeters >= 0f)
        {
            if (Vector3.DistanceSquared(previousPosition, currentPosition) > maxDistanceMeters * maxDistanceMeters)
                return true;
        }
        if (IsFinite(previousForward) && IsFinite(currentForward)
            && previousForward.LengthSquared() > 1e-6f && currentForward.LengthSquared() > 1e-6f
            && float.IsFinite(maxAngleRadians) && maxAngleRadians >= 0f)
        {
            Vector3 pf = Vector3.Normalize(previousForward);
            Vector3 cf = Vector3.Normalize(currentForward);
            float dot = Math.Clamp(Vector3.Dot(pf, cf), -1f, 1f);
            if (MathF.Acos(dot) > maxAngleRadians)
                return true;
        }
        return false;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
