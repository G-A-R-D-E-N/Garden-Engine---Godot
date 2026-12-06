using System;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Lighting;
using Radicle.Interop;

namespace OpenCommonwealth;

public static class PackageRecordMap
{
    private const int MaxTreeDepth = 64;

    public static PackageProcedureKind KindOf(string? leaf) => leaf switch
    {
        "Travel" => PackageProcedureKind.Travel,
        "Sandbox" => PackageProcedureKind.Sandbox,
        "Sleep" => PackageProcedureKind.Sleep,
        "Eat" => PackageProcedureKind.Eat,
        "Sit" => PackageProcedureKind.Sit,
        "Wander" => PackageProcedureKind.Wander,
        "Wait" or "HoldPosition" => PackageProcedureKind.Stay,
        _ => PackageProcedureKind.Unsupported,
    };

    public static string? LeafNameOf(PackageProcedureTree? tree) =>
        tree is { Decoded: true } ? tree.Nodes.FirstOrDefault(n => n.IsLeaf)?.Name : null;

    public static string ProcedureOf(PackageProcedureTree? tree) =>
        tree is { Decoded: true, Nodes.Count: > 0 } ? NodeText(tree, 0, 0) : "";

    private static string NodeText(PackageProcedureTree tree, int index, int depth)
    {
        if (depth > MaxTreeDepth || index < 0 || index >= tree.Nodes.Count) return "?";
        var node = tree.Nodes[index];
        var name = node.ConditionCount > 0 ? $"{node.Name}[{node.ConditionCount} cond]" : node.Name;
        return node.IsLeaf ? name : $"{name}({string.Join(", ", node.Children.Select(c => NodeText(tree, (int)c, depth + 1)))})";
    }

    public static PackageAnchor? TargetAnchorOf(Package package)
    {
        if (package.Targets.Count == 0) return null;
        var target = package.Targets[0];
        return (PackageTargetType)target.Type switch
        {
            PackageTargetType.SpecificReference when target.Form is { } form =>
                new PackageAnchor(RefKey: $"{form.LocalId:X8}:{form.Plugin}"),
            PackageTargetType.LinkedReference =>
                new PackageAnchor(LinkedRef: true, LinkedKeyword: target.Form is { } kw ? $"{kw.LocalId:X8}:{kw.Plugin}" : null),
            PackageTargetType.QuestReferenceAlias when unchecked((int)target.Value) >= 0 =>
                new PackageAnchor(AliasId: unchecked((int)target.Value)),
            _ => null,
        };
    }

    public static (PackageAnchor? Anchor, float RadiusMeters) LocationOf(Package package)
    {
        if (package.Locations.Count == 0) return (TargetAnchorOf(package), 0f);
        return LocationOf(package.Locations[0]);
    }

    public static (PackageAnchor? Anchor, float RadiusMeters) LocationOf(PackageLocation location)
    {
        float radius = location.Radius is > 0 ? location.Radius.Value / WorldScale.Fo4UnitsPerMeter : 0f;
        PackageAnchor? anchor = (PackageLocationType)location.Type switch
        {
            PackageLocationType.NearReference when location.Form is { } form =>
                new PackageAnchor(RefKey: $"{form.LocalId:X8}:{form.Plugin}"),
            PackageLocationType.NearEditorLocation =>
                new PackageAnchor(EditorLocation: true),
            PackageLocationType.NearLinkedReference =>
                new PackageAnchor(LinkedRef: true, LinkedKeyword: location.Form is { } kw ? $"{kw.LocalId:X8}:{kw.Plugin}" : null),
            PackageLocationType.QuestAlias when unchecked((int)location.Value) >= 0 =>
                new PackageAnchor(AliasId: unchecked((int)location.Value)),
            _ => null,
        };
        return (anchor, radius);
    }

    public static bool IsOwnPosition(PackageLocation location) => (PackageLocationType)location.Type is PackageLocationType.NearPackageStart or PackageLocationType.NearSelf;

    public static ScheduleClockTime ClockOf(GameClock clock)
    {
        var date = clock.Date;
        var previous = date.AddDays(-1);
        int minute = Math.Clamp((int)(clock.HourOfDay * 60.0), 0, 1439);
        return new ScheduleClockTime(minute, (sbyte)date.Month, (sbyte)date.DayOfWeek, (sbyte)date.Day,
            (sbyte)previous.Month, (sbyte)previous.DayOfWeek, (sbyte)previous.Day);
    }
}
