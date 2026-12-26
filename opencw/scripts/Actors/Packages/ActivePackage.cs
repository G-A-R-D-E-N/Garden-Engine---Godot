using Godot;
using OpenCommonwealth.Services.Offscreen;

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
    HoldPosition,
    Wait,
    Headtrack,
    ForceGreet,
    GuardArea,
    UseItemAt,
    Accompany,
    Find,
    Acquire,
    KeepAnEyeOn,
    Dialogue,
    Say,
    Range,
    LockDoors,
    UnlockDoors,
    UseMagic,
}

public sealed record PackageAnchor(
    string? RefKey = null,
    Vector3? Position = null,
    bool EditorLocation = false,
    bool LinkedRef = false,
    string? LinkedKeyword = null,
    int? AliasId = null,
    bool Self = false,
    string? ObjectKey = null,
    int? ObjectTypeCode = null,
    string? KeywordKey = null,
    string? CellKey = null,
    string? LocationKey = null);

public sealed record PackageWaitData(float Seconds, bool GameHours = false);

public sealed record PackageHoldData(float RadiusMeters, PackageAnchor? FaceTarget = null);

public sealed record PackageHeadtrackData(PackageAnchor? Target);

public sealed record PackageItemActionData(
    PackageAnchor? Location,
    PackageAnchor? Target,
    string? FormKey = null,
    int Count = 1,
    bool Consume = false);

public sealed record PackageSpeechData(Radicle.Interop.PackageTopic? Topic, PackageAnchor? Target = null);

public sealed record PackageDoorActionData(PackageAnchor? Target, bool Lock);

public sealed record ActivePackage(string Id, PackageProcedureKind Kind, PackageAnchor? Anchor = null, float RadiusMeters = 0f, string Procedure = "")
{
    public PackageAnchor? Escortee { get; init; }
    public PackageAnchor? Led => Kind == PackageProcedureKind.Follow || Kind == PackageProcedureKind.Accompany ? Anchor
        : Kind == PackageProcedureKind.Escort ? Escortee : null;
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
    public PackageWaitData? Wait { get; init; }
    public PackageHoldData? Hold { get; init; }
    public PackageHeadtrackData? Headtrack { get; init; }
    public PackageItemActionData? ItemAction { get; init; }
    public PackageSpeechData? Speech { get; init; }
    public PackageDoorActionData? DoorAction { get; init; }
    public Radicle.Interop.PackageTopic? GreetTopic { get; init; }
    public Radicle.Interop.PackageLocation? GreetWait { get; init; }
    public Radicle.Interop.PackageLocation? GreetPlayer { get; init; }
    public bool IgnoreCombat { get; init; }
    public bool Hellos { get; init; } = true;
    public bool IdleChatter { get; init; } = true;
    public PackageKeeping? Keeping { get; init; }
    public byte PackType { get; init; }
    public bool Sneak { get; init; }
    public Radicle.Interop.PackageProcedureTree? ProcedureTree { get; init; }
    public int ActiveNodeIndex { get; init; } = -1;
    public IReadOnlyList<ActivePackage>? ConcurrentSteps { get; init; }
}

public sealed record PackageGuard(PackageAnchor? Area, float RadiusMeters, string Suspect, float WarnSeconds = 4f);

public static class PackageBeginRule
{
    public static bool EndsOnBegin(ActivePackage? package) =>
        package is { Greets: true } && package.Kind is PackageProcedureKind.Stay or PackageProcedureKind.ForceGreet or PackageProcedureKind.Unsupported;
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
