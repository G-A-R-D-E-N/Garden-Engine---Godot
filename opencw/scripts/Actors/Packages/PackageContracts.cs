using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth;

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
