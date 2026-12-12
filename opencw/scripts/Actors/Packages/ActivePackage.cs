using Godot;

namespace OpenCommonwealth;

public enum PackageProcedureKind
{
    Travel,
    Sandbox,
    Sleep,
    Eat,
    Sit,
    Wander,
    Stay,
    Patrol,
    UseIdleMarker,
    Follow,
    Escort,
    Unsupported,
    Activate,
    UseWeapon,
    Hover,
    Orbit,
    Flee,
}

public sealed record PackageAnchor(
    string? RefKey = null,
    Vector3? Position = null,
    bool EditorLocation = false,
    bool LinkedRef = false,
    string? LinkedKeyword = null,
    int? AliasId = null);

public sealed record ActivePackage(string Id, PackageProcedureKind Kind, PackageAnchor? Anchor = null, float RadiusMeters = 0f, string Procedure = "",
    PackageAnchor? Escortee = null, float WaitMeters = 0f, bool Run = false, bool StaysPut = false, bool Greets = false,
    bool OnSelf = false, ActivePackage? Then = null, PackageAnchor? Aim = null, PackageWeaponUse? Weapon = null,
    PackageFlight? Flight = null, PackageGuard? Guard = null, PackageFlee? Flee = null,
    PackageSandboxData? Sandbox = null, PackagePatrolData? Patrol = null, PackageFollowData? Follow = null,
    PackageSitData? Sit = null);

public sealed record PackageGuard(PackageAnchor? Area, float RadiusMeters, string Suspect);

public static class PackageBeginRule
{
    public static bool EndsOnBegin(ActivePackage? package) =>
        package is { Greets: true } && package.Kind is PackageProcedureKind.Stay or PackageProcedureKind.Unsupported;
}

public sealed record PackageFlee(PackageAnchor? Threat, PackageAnchor? Area, float RadiusMeters);

public static class EscortRule
{
    public const float ResumeFraction = 0.75f;

    public static bool MustWait(bool waiting, double leaderToEscortee, double escorteeToDestination, double leaderToDestination, double waitMeters) =>
        waitMeters > 0f
        && escorteeToDestination > leaderToDestination
        && leaderToEscortee > (waiting ? waitMeters * ResumeFraction : waitMeters);
}

public static class FinishedPatrolPolicy
{
    public static bool IsFinishedNonRepeatable(PackageProcedureKind kind, PackagePatrolData? patrol) =>
        kind == PackageProcedureKind.Patrol && patrol is { Repeatable: false };

    public static bool ShouldBlock(string? completedId, long completedMinute, ActivePackage? candidate, long currentMinute) =>
        ExcludedId(completedId, completedMinute, currentMinute) is { } excluded
        && candidate is not null
        && string.Equals(excluded, candidate.Id, StringComparison.Ordinal)
        && IsFinishedNonRepeatable(candidate.Kind, candidate.Patrol);

    public static string? ExcludedId(string? completedId, long completedMinute, long currentMinute) =>
        !string.IsNullOrEmpty(completedId) && completedMinute == currentMinute ? completedId : null;
}
