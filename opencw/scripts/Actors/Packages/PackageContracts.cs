using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Lighting;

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
    Unsupported,
}

public sealed record PackageAnchor(
    string? RefKey = null,
    Vector3? Position = null,
    bool EditorLocation = false,
    bool LinkedRef = false,
    string? LinkedKeyword = null,
    int? AliasId = null);

public sealed record ActivePackage(string Id, PackageProcedureKind Kind, PackageAnchor? Anchor = null, float RadiusMeters = 0f, string Procedure = "");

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
