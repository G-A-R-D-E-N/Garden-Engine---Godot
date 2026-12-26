using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Lighting;
using BehaviorCondition = Radicle.Interop.BehaviorCondition;
using FormKey = Radicle.Interop.FormKey;
using Package = Radicle.Interop.Package;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using PackageData = Radicle.Interop.PackageData;
using PackageLocation = Radicle.Interop.PackageLocation;
using PackageLocationType = Radicle.Interop.PackageLocationType;
using PackageProcedure = Radicle.Interop.PackageProcedure;
using PackageProcedureInput = Radicle.Interop.PackageProcedureInput;
using PackageProcedureNode = Radicle.Interop.PackageProcedureNode;
using PackageProcedureTree = Radicle.Interop.PackageProcedureTree;
using PackageTarget = Radicle.Interop.PackageTarget;
using PackageTargetType = Radicle.Interop.PackageTargetType;
using RuleVerdict = Radicle.Interop.RuleVerdict;
using ScheduleClockTime = Radicle.Interop.ScheduleClockTime;

namespace OpenCommonwealth;

public static class PackageRecordMap
{
    private const int MaxTreeDepth = 64;

    private static readonly Dictionary<PackageProcedure, PackageProcedureKind> ProcedureKinds = new()
    {
        [PackageProcedure.Travel] = PackageProcedureKind.Travel,
        [PackageProcedure.Sandbox] = PackageProcedureKind.Sandbox,
        [PackageProcedure.Sleep] = PackageProcedureKind.Sleep,
        [PackageProcedure.Eat] = PackageProcedureKind.Eat,
        [PackageProcedure.Sit] = PackageProcedureKind.Sit,
        [PackageProcedure.Wander] = PackageProcedureKind.Wander,
        [PackageProcedure.Patrol] = PackageProcedureKind.Patrol,
        [PackageProcedure.UseIdleMarker] = PackageProcedureKind.UseIdleMarker,
        [PackageProcedure.Follow] = PackageProcedureKind.Follow,
        [PackageProcedure.FollowTo] = PackageProcedureKind.Accompany,
        [PackageProcedure.Escort] = PackageProcedureKind.Escort,
        [PackageProcedure.Activate] = PackageProcedureKind.Activate,
        [PackageProcedure.UseWeapon] = PackageProcedureKind.UseWeapon,
        [PackageProcedure.Hover] = PackageProcedureKind.Hover,
        [PackageProcedure.Orbit] = PackageProcedureKind.Orbit,
        [PackageProcedure.Flee] = PackageProcedureKind.Flee,
        [PackageProcedure.Wait] = PackageProcedureKind.Wait,
        [PackageProcedure.HoldPosition] = PackageProcedureKind.HoldPosition,
        [PackageProcedure.Headtrack] = PackageProcedureKind.Headtrack,
        [PackageProcedure.ForceGreet] = PackageProcedureKind.ForceGreet,
        [PackageProcedure.Guard] = PackageProcedureKind.GuardArea,
        [PackageProcedure.GuardArea] = PackageProcedureKind.GuardArea,
        [PackageProcedure.UseItemAt] = PackageProcedureKind.UseItemAt,
        [PackageProcedure.Find] = PackageProcedureKind.Find,
        [PackageProcedure.Acquire] = PackageProcedureKind.Acquire,
        [PackageProcedure.KeepAnEyeOn] = PackageProcedureKind.KeepAnEyeOn,
        [PackageProcedure.Dialogue] = PackageProcedureKind.Dialogue,
        [PackageProcedure.Say] = PackageProcedureKind.Say,
        [PackageProcedure.Range] = PackageProcedureKind.Range,
        [PackageProcedure.LockDoors] = PackageProcedureKind.LockDoors,
        [PackageProcedure.UnlockDoors] = PackageProcedureKind.UnlockDoors,
        [PackageProcedure.UseMagic] = PackageProcedureKind.UseMagic,
    };

    public static PackageProcedureKind KindOf(PackageProcedure? procedure) =>
        procedure is { } value && ProcedureKinds.TryGetValue(value, out var kind)
            ? kind
            : PackageProcedureKind.Unsupported;

    public static PackageProcedureNode? ActiveLeafOf(
        PackageProcedureTree? tree,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate = null)
    {
        if (tree is not { Decoded: true, Nodes.Count: > 0 }) return null;
        PackageProcedureNode? passive = null;
        var active = WalkLeaf(tree, 0, 0, evaluate, ref passive);
        return active ?? passive ?? tree.Nodes.FirstOrDefault(n => n.IsLeaf && KindOf(PackageTreeConditions.ProcedureOf(n)) != PackageProcedureKind.Unsupported)
            ?? tree.Nodes.FirstOrDefault(n => n.IsLeaf);
    }

    private static PackageProcedureNode? WalkLeaf(
        PackageProcedureTree tree,
        int index,
        int depth,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        ref PackageProcedureNode? passive)
    {
        if (depth > MaxTreeDepth || index < 0 || index >= tree.Nodes.Count) return null;
        var node = tree.Nodes[index];
        if (evaluate is not null && node.Conditions.Count > 0 && evaluate(node.Conditions) == RuleVerdict.False)
            return null;
        if (evaluate is null && node.Conditions.Count > 0 && PackageTreeConditions.ProcedureOf(node) is PackageProcedure.Hover or PackageProcedure.Orbit or PackageProcedure.Flee) return null;
        if (node.IsLeaf)
        {
            var kind = KindOf(PackageTreeConditions.ProcedureOf(node));
            if (kind == PackageProcedureKind.Unsupported) return null;
            if (kind is PackageProcedureKind.Stay or PackageProcedureKind.Wait or PackageProcedureKind.HoldPosition or PackageProcedureKind.Headtrack or PackageProcedureKind.ForceGreet)
            {
                passive ??= node;
                return null;
            }
            return node;
        }
        var beside = node.BranchType == PackageBranchType.Simultaneous && node.Children.Count > 1;
        foreach (var child in node.Children)
        {
            if (beside && PackageTreeConditions.ProcedureOf(tree.Nodes.ElementAtOrDefault((int)child)) is PackageProcedure.GuardArea or PackageProcedure.Guard) continue;
            var found = WalkLeaf(tree, (int)child, depth + 1, evaluate, ref passive);
            if (found is not null) return found;
        }
        return null;
    }

    public static (PackageAnchor? Anchor, float RadiusMeters, bool IsOwnPosition) BoundAnchorOf(
        PackageProcedureTree? tree,
        PackageProcedureNode? leaf)
    {
        if (tree is null || leaf is null || tree.Inputs.Count == 0 || leaf.InputBindings.Count == 0)
            return (null, 0f, false);
        foreach (var binding in leaf.InputBindings)
        {
            if (binding == 0xFF) continue;
            var input = tree.Inputs.FirstOrDefault(candidate => candidate.Index == binding);
            if (input is null) continue;
            if (input.Location is { } loc)
            {
                var (anchor, radius) = LocationOf(loc);
                if (anchor is not null || IsOwnPosition(loc))
                    return (anchor, radius, IsOwnPosition(loc));
            }
            if (input.Target is { } target)
            {
                var anchor = TargetAnchorOf(target);
                if (anchor is not null)
                    return (anchor, 0f, false);
            }
        }
        return (null, 0f, false);
    }

    public static bool TargetsSelf(PackageProcedureTree tree, PackageProcedureNode leaf) =>
        leaf.InputBindings.Count > 0 && tree.Inputs.FirstOrDefault(input => input.Index == leaf.InputBindings[0])?.Target is { } target
        && (PackageTargetType)target.Type == PackageTargetType.Self;

    public static (PackageAnchor? Escortee, PackageAnchor? Destination, float RadiusMeters, float WaitMeters) EscortOf(
        PackageProcedureTree tree,
        PackageProcedureNode leaf)
    {
        PackageProcedureInput? Slot(int slot) => PackageTreeConditions.InputAt(tree, leaf, slot);
        var (destination, radius) = Slot(2)?.Location is { } location ? LocationOf(location) : (null, 0f);
        var escortee = Slot(0)?.Target is { } target ? TargetAnchorOf(target) : null;
        return (escortee, destination, radius, (Slot(3)?.Real ?? 0f) / WorldScale.Fo4UnitsPerMeter);
    }

    public static ActivePackage WeaponPackageOf(string id, string procedure, PackageProcedureTree tree, PackageProcedureNode? leaf)
    {
        if (leaf is null) return new ActivePackage(id, PackageProcedureKind.Unsupported, Procedure: procedure);
        var (stand, radius) = PackageTreeConditions.InputAt(tree, leaf, 0)?.Location is { } location ? LocationOf(location) : (null, 0f);
        var aim = PackageTreeConditions.InputAt(tree, leaf, 2)?.Target is { } target ? TargetAnchorOf(target) : null;
        return new ActivePackage(id, PackageProcedureKind.UseWeapon, stand, radius, procedure)
        {
            Aim = aim,
            Weapon = PackageTreeConditions.WeaponUseOf(tree, leaf),
        };
    }

    public static PackageGuard? GuardOf(PackageProcedureTree tree, PackageProcedureNode guard)
    {
        if (PackageTreeConditions.InputAt(tree, guard, 0)?.Location is not { } area) return null;
        var suspectInput = PackageTreeConditions.InputAt(tree, guard, 1)?.Target;
        if (suspectInput is { Type: (int)PackageTargetType.ObjectType }) return null;
        string suspect = suspectInput?.Form is { } faction
            ? $"{faction.LocalId:X8}:{faction.Plugin}"
            : suspectInput is not null ? "any" : "";
        var (anchor, radius) = LocationOf(area);
        return radius > 0f && (anchor is not null || IsOwnPosition(area))
            ? new PackageGuard(anchor, radius, suspect)
            : null;
    }

    public static PackageFlee? FleeOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        var threat = PackageTreeConditions.InputAt(tree, leaf, 0)?.Target is { } target ? TargetAnchorOf(target) : null;
        var (area, radius) = PackageTreeConditions.InputAt(tree, leaf, 1)?.Location is { } place ? LocationOf(place) : (null, 0f);
        return threat is null && area is null ? null : new PackageFlee(threat, area, radius);
    }

    public static bool PrefersRun(PackageData? data) =>
        data is { PreferredSpeed: 1 or 2 } && (data.Flags & 0x2000) != 0;

    public static bool AlwaysSneaks(PackageData? data) => data is not null && (data.Flags & 0x20000) != 0;

    public static bool IgnoresCombat(PackageData? data) => data is not null && (data.Flags & 0x100000) != 0;

    public static bool IsFlyingPackage(PackageProcedureTree? tree, PackageProcedureNode? leaf)
    {
        if (leaf is null) return false;
        var proc = PackageTreeConditions.ProcedureOf(leaf);
        if (proc is PackageProcedure.Hover or PackageProcedure.Orbit) return true;
        if (proc == PackageProcedure.Travel && tree is not null)
        {
            var height = PackageTreeConditions.InputAt(tree, leaf, 1)?.Real;
            if (height is > 0f) return true;
        }
        return false;
    }

    public static bool AllowsHellos(PackageData? data) => data is null || (data.InterruptFlags & 0x1) != 0;

    public static bool AllowsIdleChatter(PackageData? data) => data is null || (data.InterruptFlags & 0x80) != 0;

    public static string ProcedureOf(PackageProcedureTree? tree) =>
        tree is { Decoded: true, Nodes.Count: > 0 } ? NodeText(tree, 0, 0) : "";

    private static string NodeText(PackageProcedureTree tree, int index, int depth)
    {
        if (depth > MaxTreeDepth || index < 0 || index >= tree.Nodes.Count) return "?";
        var node = tree.Nodes[index];
        var name = node.ConditionCount > 0 ? $"{node.Name}[{node.ConditionCount} cond]" : node.Name;
        return node.IsLeaf ? name : $"{name}({string.Join(", ", node.Children.Select(c => NodeText(tree, (int)c, depth + 1)))})";
    }

    public static PackageAnchor? TargetAnchorOf(Package package) =>
        package.Targets.Count == 0 ? null : TargetAnchorOf(package.Targets[0]);

    public static PackageWaitData WaitOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        float seconds = PackageTreeConditions.RealAt(tree, leaf, 0);
        bool gameHours = PackageTreeConditions.BooleanAt(tree, leaf, 1);
        return new PackageWaitData(float.IsFinite(seconds) && seconds > 0f ? seconds : 0f, gameHours);
    }

    public static PackageHoldData HoldOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        var (_, radius) = PackageTreeConditions.InputAt(tree, leaf, 0)?.Location is { } location ? LocationOf(location) : (null, 0f);
        var face = PackageTreeConditions.InputAt(tree, leaf, 1)?.Target is { } target ? TargetAnchorOf(target) : null;
        return new PackageHoldData(radius, face);
    }

    public static PackageHeadtrackData HeadtrackOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        var target = PackageTreeConditions.InputAt(tree, leaf, 0)?.Target is { } t ? TargetAnchorOf(t) : null;
        return new PackageHeadtrackData(target);
    }

    public static PackageItemActionData ItemActionOf(PackageProcedureTree tree, PackageProcedureNode leaf, bool consume)
    {
        PackageProcedureInput? locInput = PackageTreeConditions.InputAt(tree, leaf, 1) ?? PackageTreeConditions.InputAt(tree, leaf, 0);
        PackageProcedureInput? targetInput = PackageTreeConditions.InputAt(tree, leaf, 0);
        var location = locInput?.Location is { } loc ? LocationOf(loc).Anchor : null;
        var target = targetInput?.Target is { } tgt ? TargetAnchorOf(tgt) : null;
        string? formKey = targetInput?.Form is { } f ? $"{f.LocalId:X8}:{f.Plugin}" : target?.ObjectKey ?? target?.RefKey;
        int count = targetInput?.Target is { CountOrDistance: > 0 } c ? c.CountOrDistance : 1;
        return new PackageItemActionData(location, target, formKey, count, consume);
    }

    public static PackageSpeechData SpeechOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        var topic = PackageTreeConditions.InputAt(tree, leaf, 0)?.Topic;
        var target = PackageTreeConditions.InputAt(tree, leaf, 1)?.Target is { } t ? TargetAnchorOf(t) : null;
        return new PackageSpeechData(topic, target);
    }

    public static PackageDoorActionData DoorActionOf(PackageProcedureTree tree, PackageProcedureNode leaf, bool isLock)
    {
        var anchor = PackageTreeConditions.InputAt(tree, leaf, 0)?.Target is { } t
            ? TargetAnchorOf(t)
            : PackageTreeConditions.InputAt(tree, leaf, 0)?.Location is { } l ? LocationOf(l).Anchor : null;
        return new PackageDoorActionData(anchor, isLock);
    }

    public static PackageAnchor? TargetAnchorOf(PackageTarget target)
    {
        var kind = (PackageTargetType)target.Type;
        if (kind == PackageTargetType.SpecificReference && target.Form is { } form)
            return new PackageAnchor(RefKey: $"{form.LocalId:X8}:{form.Plugin}");
        if (kind == PackageTargetType.LinkedReference)
            return new PackageAnchor(LinkedRef: true, LinkedKeyword: target.Form is { } kw ? $"{kw.LocalId:X8}:{kw.Plugin}" : null);
        if (kind == PackageTargetType.QuestReferenceAlias && unchecked((int)target.Value) >= 0)
            return new PackageAnchor(AliasId: unchecked((int)target.Value));
        if (kind == PackageTargetType.Self)
            return new PackageAnchor(Self: true);
        if (kind == PackageTargetType.ObjectId && target.Form is { } obj)
            return new PackageAnchor(ObjectKey: $"{obj.LocalId:X8}:{obj.Plugin}");
        if (kind == PackageTargetType.ObjectType)
            return new PackageAnchor(ObjectTypeCode: unchecked((int)target.Value));
        if (kind == PackageTargetType.Keyword && target.Form is { } kwForm)
            return new PackageAnchor(KeywordKey: $"{kwForm.LocalId:X8}:{kwForm.Plugin}");
        if (kind == PackageTargetType.SpecialReference && target.Form is { } spec)
            return new PackageAnchor(RefKey: $"{spec.LocalId:X8}:{spec.Plugin}");
        if (kind == PackageTargetType.AliasCollectionItem && unchecked((int)target.Value) >= 0)
            return new PackageAnchor(AliasId: unchecked((int)target.Value));
        return null;
    }

    public static (PackageAnchor? Anchor, float RadiusMeters) LocationOf(Package package)
    {
        if (package.Locations.Count == 0) return (TargetAnchorOf(package), 0f);
        return LocationOf(package.Locations[0]);
    }

    public static (PackageAnchor? Anchor, float RadiusMeters) LocationOf(PackageLocation location)
    {
        float radius = location.Radius is > 0 ? location.Radius.Value / WorldScale.Fo4UnitsPerMeter : 0f;
        var kind = (PackageLocationType)location.Type;
        if (kind == PackageLocationType.NearReference && location.Form is { } form)
            return (new PackageAnchor(RefKey: $"{form.LocalId:X8}:{form.Plugin}"), radius);
        if (kind == PackageLocationType.NearEditorLocation || kind == PackageLocationType.EditorLocationCell)
            return (new PackageAnchor(EditorLocation: true), radius);
        if (kind == PackageLocationType.NearLinkedReference)
            return (new PackageAnchor(LinkedRef: true, LinkedKeyword: location.Form is { } kw ? $"{kw.LocalId:X8}:{kw.Plugin}" : null), radius);
        if (kind == PackageLocationType.QuestAlias && unchecked((int)location.Value) >= 0)
            return (new PackageAnchor(AliasId: unchecked((int)location.Value)), radius);
        if (kind == PackageLocationType.InCell && location.Form is { } cell)
            return (new PackageAnchor(CellKey: $"{cell.LocalId:X8}:{cell.Plugin}"), radius);
        if (kind == PackageLocationType.LocationHandle && location.Form is { } loc)
            return (new PackageAnchor(LocationKey: $"{loc.LocalId:X8}:{loc.Plugin}"), radius);
        if (kind == PackageLocationType.NamedSpecialReference && location.Form is { } spec)
            return (new PackageAnchor(RefKey: $"{spec.LocalId:X8}:{spec.Plugin}"), radius);
        if (kind == PackageLocationType.AliasCollectionItem && unchecked((int)location.Value) >= 0)
            return (new PackageAnchor(AliasId: unchecked((int)location.Value)), radius);
        return (null, radius);
    }

    public static bool IsOwnPosition(PackageLocation location) => PackageTreeTravel.IsOwnPosition(location);

    public static ScheduleClockTime ClockOf(GameClock clock)
    {
        var date = clock.Date;
        var previous = date.AddDays(-1);
        int minute = Math.Clamp((int)(clock.HourOfDay * 60.0), 0, 1439);
        return new ScheduleClockTime(minute, (sbyte)date.Month, (sbyte)clock.Weekday, (sbyte)date.Day,
            (sbyte)previous.Month, (sbyte)clock.PreviousWeekday, (sbyte)previous.Day);
    }
}
