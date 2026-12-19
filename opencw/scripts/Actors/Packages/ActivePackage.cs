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

public sealed record ActivePackage(string Id, PackageProcedureKind Kind, PackageAnchor? Anchor = null, float RadiusMeters = 0f, string Procedure = "")
{
    public PackageAnchor? Escortee { get; init; }
    public float WaitMeters { get; init; }
    public bool Run { get; init; }
    public bool StaysPut { get; init; }
    public bool Greets { get; init; }
    public bool OnSelf { get; init; }
    public ActivePackage? Then { get; init; }
    public PackageAnchor? Aim { get; init; }
    public PackageWeaponUse? Weapon { get; init; }
    public PackageFlight? Flight { get; init; }
    public PackageGuard? Guard { get; init; }
    public PackageFlee? Flee { get; init; }
    public PackageSandboxData? Sandbox { get; init; }
    public PackagePatrolData? Patrol { get; init; }
    public PackageFollowData? Follow { get; init; }
    public PackageSitData? Sit { get; init; }
    public Radicle.Interop.PackageTopic? GreetTopic { get; init; }
    public bool IgnoreCombat { get; init; }
    public bool Hellos { get; init; } = true;
    public bool IdleChatter { get; init; } = true;
}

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
