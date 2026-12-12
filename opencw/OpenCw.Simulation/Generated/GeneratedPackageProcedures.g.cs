#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Packages;

public enum CanonicalPackageBehavior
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
}

public enum PackageLocomotionMode
{
    MoveToAnchor,
    FollowTarget,
    PatrolRoute,
    RoamRadius,
    HoldAnchor,
    InteractAtAnchor,
    FleeFromThreat,
}

public enum PackageAnchorPolicy
{
    TargetOrLocation,
    SelfPosition,
    LinkedOrFurniture,
    GuardPost,
    AreaRadius,
}

public sealed record PackageProcedureMapping(
    string Name,
    PackageProcedure? RadicleProcedure,
    CanonicalPackageBehavior CanonicalBehavior,
    PackageLocomotionMode Locomotion,
    PackageAnchorPolicy AnchorPolicy,
    string FallbackIdle,
    bool RequiresAnchor,
    bool IsPassive,
    bool WasPreviouslyUnsupported);

public static class GeneratedPackageProcedures
{
    public const int RadicleProcedureCount = 32;
    public const int PreviouslyUnsupportedCount = 20;

    private static readonly PackageProcedureMapping DefaultFallback = new(
        "Wait",
        PackageProcedure.Wait,
        CanonicalPackageBehavior.Stay,
        PackageLocomotionMode.HoldAnchor,
        PackageAnchorPolicy.SelfPosition,
        "IdleStop",
        false,
        true,
        false);

    private static readonly PackageProcedureMapping[] AllEntries =
    [
        new("Travel", PackageProcedure.Travel, CanonicalPackageBehavior.Travel, PackageLocomotionMode.MoveToAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleStop", true, false, false),
        new("Sandbox", PackageProcedure.Sandbox, CanonicalPackageBehavior.Sandbox, PackageLocomotionMode.RoamRadius, PackageAnchorPolicy.AreaRadius, "IdleStop", false, false, false),
        new("Sit", PackageProcedure.Sit, CanonicalPackageBehavior.Sit, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.LinkedOrFurniture, "IdleChairSitting", true, false, false),
        new("Sleep", PackageProcedure.Sleep, CanonicalPackageBehavior.Sleep, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.LinkedOrFurniture, "IdleBedLayDown", true, false, false),
        new("Follow", PackageProcedure.Follow, CanonicalPackageBehavior.Follow, PackageLocomotionMode.FollowTarget, PackageAnchorPolicy.TargetOrLocation, "IdleStop", true, false, false),
        new("FollowTo", PackageProcedure.FollowTo, CanonicalPackageBehavior.Follow, PackageLocomotionMode.FollowTarget, PackageAnchorPolicy.TargetOrLocation, "IdleStop", true, false, true),
        new("Patrol", PackageProcedure.Patrol, CanonicalPackageBehavior.Patrol, PackageLocomotionMode.PatrolRoute, PackageAnchorPolicy.LinkedOrFurniture, "IdleStop", true, false, false),
        new("UseWeapon", PackageProcedure.UseWeapon, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleCombatReady", false, false, true),
        new("Headtrack", PackageProcedure.Headtrack, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.SelfPosition, "IdleStop", false, true, false),
        new("ForceGreet", PackageProcedure.ForceGreet, CanonicalPackageBehavior.Travel, PackageLocomotionMode.MoveToAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleDialogue", true, false, true),
        new("Activate", PackageProcedure.Activate, CanonicalPackageBehavior.Travel, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleActivate", true, false, true),
        new("HoldPosition", PackageProcedure.HoldPosition, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.SelfPosition, "IdleStop", false, true, false),
        new("UnlockDoors", PackageProcedure.UnlockDoors, CanonicalPackageBehavior.Travel, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleActivate", true, false, true),
        new("LockDoors", PackageProcedure.LockDoors, CanonicalPackageBehavior.Travel, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleActivate", true, false, true),
        new("Range", PackageProcedure.Range, CanonicalPackageBehavior.Wander, PackageLocomotionMode.RoamRadius, PackageAnchorPolicy.AreaRadius, "IdleCombatReady", false, false, true),
        new("Escort", PackageProcedure.Escort, CanonicalPackageBehavior.Follow, PackageLocomotionMode.FollowTarget, PackageAnchorPolicy.TargetOrLocation, "IdleStop", true, false, true),
        new("Eat", PackageProcedure.Eat, CanonicalPackageBehavior.Eat, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.LinkedOrFurniture, "IdleEatingStanding", false, false, false),
        new("Find", PackageProcedure.Find, CanonicalPackageBehavior.Travel, PackageLocomotionMode.MoveToAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleStop", true, false, true),
        new("Flee", PackageProcedure.Flee, CanonicalPackageBehavior.Travel, PackageLocomotionMode.FleeFromThreat, PackageAnchorPolicy.AreaRadius, "IdleStop", false, false, true),
        new("Guard", PackageProcedure.Guard, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.GuardPost, "IdleGuardStand", true, false, true),
        new("GuardArea", PackageProcedure.GuardArea, CanonicalPackageBehavior.Patrol, PackageLocomotionMode.PatrolRoute, PackageAnchorPolicy.AreaRadius, "IdleGuardStand", false, false, true),
        new("Hover", PackageProcedure.Hover, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.AreaRadius, "IdleStop", false, true, true),
        new("Orbit", PackageProcedure.Orbit, CanonicalPackageBehavior.Wander, PackageLocomotionMode.RoamRadius, PackageAnchorPolicy.AreaRadius, "IdleStop", false, false, true),
        new("KeepAnEyeOn", PackageProcedure.KeepAnEyeOn, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleGuardStand", false, true, true),
        new("Acquire", PackageProcedure.Acquire, CanonicalPackageBehavior.Travel, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleActivate", true, false, true),
        new("UseIdleMarker", PackageProcedure.UseIdleMarker, CanonicalPackageBehavior.UseIdleMarker, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.LinkedOrFurniture, "IdleStop", true, false, false),
        new("UseMagic", PackageProcedure.UseMagic, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleStop", false, false, true),
        new("Wander", PackageProcedure.Wander, CanonicalPackageBehavior.Wander, PackageLocomotionMode.RoamRadius, PackageAnchorPolicy.AreaRadius, "IdleStop", false, false, false),
        new("Wait", PackageProcedure.Wait, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.SelfPosition, "IdleStop", false, true, false),
        new("Say", PackageProcedure.Say, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.SelfPosition, "IdleDialogue", false, true, true),
        new("UseItemAt", PackageProcedure.UseItemAt, CanonicalPackageBehavior.Travel, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleActivate", true, false, true),
        new("Dialogue", PackageProcedure.Dialogue, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleDialogue", false, true, true),
        new("Greet", PackageProcedure.ForceGreet, CanonicalPackageBehavior.Travel, PackageLocomotionMode.MoveToAnchor, PackageAnchorPolicy.TargetOrLocation, "IdleDialogue", true, false, true),
        new("Stand", PackageProcedure.HoldPosition, CanonicalPackageBehavior.Stay, PackageLocomotionMode.HoldAnchor, PackageAnchorPolicy.SelfPosition, "IdleStop", false, true, true),
        new("SleepInBed", PackageProcedure.Sleep, CanonicalPackageBehavior.Sleep, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.LinkedOrFurniture, "IdleBedLayDown", true, false, true),
        new("SitInChair", PackageProcedure.Sit, CanonicalPackageBehavior.Sit, PackageLocomotionMode.InteractAtAnchor, PackageAnchorPolicy.LinkedOrFurniture, "IdleChairSitting", true, false, true),
        new("SandboxArea", PackageProcedure.Sandbox, CanonicalPackageBehavior.Sandbox, PackageLocomotionMode.RoamRadius, PackageAnchorPolicy.AreaRadius, "IdleStop", false, false, true),
    ];

    private static readonly Dictionary<string, PackageProcedureMapping> Lookup = BuildLookup();
    private static readonly Dictionary<PackageProcedure, PackageProcedureMapping> EnumLookup = BuildEnumLookup();

    public static IReadOnlyList<PackageProcedureMapping> All => AllEntries;

    public static IReadOnlyDictionary<string, PackageProcedureMapping> ByName => Lookup;

    public static bool TryResolve(string? procedureName, [NotNullWhen(true)] out PackageProcedureMapping? mapping)
    {
        if (string.IsNullOrWhiteSpace(procedureName))
        {
            mapping = null;
            return false;
        }
        return Lookup.TryGetValue(procedureName, out mapping);
    }

    public static PackageProcedureMapping ResolveOrFallback(string? procedureName) =>
        TryResolve(procedureName, out var mapping) ? mapping : DefaultFallback;

    public static PackageProcedureMapping Resolve(PackageProcedure procedure) =>
        EnumLookup.TryGetValue(procedure, out var mapping) ? mapping : DefaultFallback;

    public static CanonicalPackageBehavior CanonicalBehaviorOf(string? procedureName) =>
        ResolveOrFallback(procedureName).CanonicalBehavior;

    public static string CanonicalKindNameOf(string? procedureName) =>
        CanonicalBehaviorOf(procedureName).ToString();

    private static Dictionary<string, PackageProcedureMapping> BuildLookup()
    {
        var map = new Dictionary<string, PackageProcedureMapping>(AllEntries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in AllEntries)
        {
            map[entry.Name] = entry;
        }
        return map;
    }

    private static Dictionary<PackageProcedure, PackageProcedureMapping> BuildEnumLookup()
    {
        var map = new Dictionary<PackageProcedure, PackageProcedureMapping>(RadicleProcedureCount);
        foreach (var entry in AllEntries)
        {
            if (entry.RadicleProcedure is { } proc && !map.ContainsKey(proc))
            {
                map[proc] = entry;
            }
        }
        return map;
    }
}
