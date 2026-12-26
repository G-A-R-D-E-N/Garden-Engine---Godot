using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth;

public readonly record struct PackageEvalContext(
    bool IsDead,
    bool IsInDialogue,
    bool IsAlarmed,
    bool IsTransitionalSitSleep,
    bool IsWaitingForPlayer,
    byte ActivePackageType,
    bool ResetAi = false);

public static class PackageEvalGuard
{
    public const byte AlarmPackageType = 0x15;
    public const byte PreservedPackageType = 0x27;

    public static bool IsAlarmPackageType(byte packType) => packType == AlarmPackageType;

    public static bool ShouldQuickExitForPackage(PackageProcedureKind kind, byte packType) =>
        kind is PackageProcedureKind.Flee or PackageProcedureKind.UseWeapon || IsAlarmPackageType(packType);

    public static bool IsInterruptPackageType(byte packType) =>
        packType is (>= 20 and <= 25) or (>= 27 and <= 29) or (>= 31 and <= 38);

    public static bool IsPreservedPackageType(byte packType) =>
        packType == PreservedPackageType || IsInterruptPackageType(packType);

    public static bool IsTransitionalFurnitureState(FurnitureState state, bool exitPending) =>
        exitPending || state is FurnitureState.Entering or FurnitureState.Exiting;

    public static bool CanCheckNewPackage(PackageEvalContext ctx)
    {
        if (ctx.IsDead) return false;
        if (ctx.ResetAi) return true;
        if (ctx.IsInDialogue || ctx.IsAlarmed) return false;
        if (ctx.IsTransitionalSitSleep) return false;
        return true;
    }

    public static bool CanEvaluatePackage(PackageEvalContext ctx, bool allowWaiting = false)
    {
        if (ctx.IsDead) return false;
        if (!ctx.ResetAi)
        {
            if (!allowWaiting && ctx.IsWaitingForPlayer) return false;
            if (ctx.IsTransitionalSitSleep) return false;
            if (IsPreservedPackageType(ctx.ActivePackageType)) return false;
        }
        return true;
    }
}

public enum PackagePhase
{
    None,
    ToAnchor,
    Holding,
    Dwell,
    Roam,
    Blocked,
    Unreachable,
    Waiting,
}

public enum AiOffStep
{
    Run,
    Hold,
    StopWalk,
}

public static class AiOffPolicy
{
    public static AiOffStep For(bool aiDisabled, PackagePhase phase) =>
        !aiDisabled ? AiOffStep.Run
        : phase is PackagePhase.ToAnchor or PackagePhase.Roam ? AiOffStep.StopWalk
        : AiOffStep.Hold;
}

public static class PackagePlacementPolicy
{
    public static bool Keeps(ActivePackage? running, ActivePackage? next) => next != null && (running == null || running == next);
}

public static class PackageRecheckPolicy
{
    public static bool Due(ref float timer, float delta, float intervalSeconds)
    {
        timer -= delta;
        if (timer > 0f) return false;
        timer = intervalSeconds;
        return true;
    }
}

public interface IPackageSource
{
    ActivePackage? Active(ActorIdentity actor, GameClock clock);

    ActivePackage? Active(ActorIdentity actor, GameClock clock, string? excludedPackageId) => Active(actor, clock);
}

internal static class PackageSnapDefaults
{
    internal const float MaxMeters = 3f;
    internal const float MaxIndoorMeters = 6f;
    internal const float NearbyAnchorMeters = 40f;
}
