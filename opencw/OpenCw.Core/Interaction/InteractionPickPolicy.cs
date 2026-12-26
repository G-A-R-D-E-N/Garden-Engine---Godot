using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Interaction;

public enum PickTier
{
    Ignore = 0,
    Carryable = 1,
    Interactable = 2,
}

public sealed record PickCandidateInfo(
    IReadOnlyCollection<string> Groups,
    string? BaseType,
    string? BaseName,
    string? ActivateText,
    bool IsTriggerVolume,
    bool IsDisabled,
    bool IsParentActivateOnly,
    bool CanCarry);

public readonly record struct PickHit<T>(T Target, PickTier Tier, bool IsCenterRay, double Distance) where T : class;

public static class InteractionPickPolicy
{
    public static bool IsSilentUnnamed(
        IReadOnlyCollection<string> groups,
        string? baseType,
        string? baseName,
        string? activateText)
    {
        if (!string.IsNullOrWhiteSpace(baseName) || !string.IsNullOrWhiteSpace(activateText))
            return false;

        bool isActivator = string.Equals(baseType, "Activator", StringComparison.Ordinal)
            || string.Equals(baseType, "TalkingActivator", StringComparison.Ordinal)
            || groups.Contains("activators");
        if (isActivator)
            return true;

        bool isContainer = string.Equals(baseType, "Container", StringComparison.Ordinal)
            || groups.Contains("containers");
        if (isContainer)
            return true;

        return string.Equals(baseType, "Furniture", StringComparison.Ordinal)
            || groups.Contains("furniture");
    }

    public static bool IsPickableArea(PickCandidateInfo candidate) =>
        !candidate.IsDisabled
        && !candidate.IsParentActivateOnly
        && candidate.IsTriggerVolume
        && candidate.Groups.Contains("activators")
        && !IsSilentUnnamed(candidate.Groups, candidate.BaseType, candidate.BaseName, candidate.ActivateText);

    public static PickTier Classify(
        PickCandidateInfo candidate,
        Func<IReadOnlyCollection<string>, string?, bool> offersPrompt)
    {
        if (candidate.IsDisabled || candidate.IsParentActivateOnly)
            return PickTier.Ignore;

        if (candidate.IsTriggerVolume)
            return IsPickableArea(candidate) ? PickTier.Interactable : PickTier.Ignore;

        if (offersPrompt(candidate.Groups, candidate.BaseType)
            && !IsSilentUnnamed(candidate.Groups, candidate.BaseType, candidate.BaseName, candidate.ActivateText))
            return PickTier.Interactable;

        return candidate.CanCarry ? PickTier.Carryable : PickTier.Ignore;
    }

    public const double MaxStaticOcclusionDepth = 0.25;
    public const double MaxWallOcclusionDepth = 0.02;

    public static bool ShouldRunAimPick(bool urgent, bool moved, int tick) =>
        urgent || (moved ? (tick & 1) == 0 : (tick % 6) == 0);

    public static bool RecordSkippedArea<T>(T areaId, T playerId, IList<T> excludeList, ref bool usingAreaExclude)
    {
        if (!usingAreaExclude)
        {
            excludeList.Clear();
            excludeList.Add(playerId);
            usingAreaExclude = true;
        }
        excludeList.Add(areaId);
        return true;
    }

    public static bool PreferAreaOverBody(double areaDistance, double? bodyDistance, PickTier bodyTier, bool sameTarget = true)
    {
        if (bodyDistance is null)
            return true;

        if (bodyTier != PickTier.Interactable)
            return areaDistance <= bodyDistance.Value + (sameTarget ? MaxStaticOcclusionDepth : MaxWallOcclusionDepth);

        return areaDistance <= bodyDistance.Value;
    }

    public static T? SelectBest<T>(IEnumerable<PickHit<T>> hits) where T : class
    {
        T? bestCenterInteractable = null;
        double bestCenterInteractableDistance = double.PositiveInfinity;
        T? bestConeInteractable = null;
        double bestConeDistance = double.PositiveInfinity;
        T? bestCenterCarryable = null;
        double bestCenterCarryableDistance = double.PositiveInfinity;

        foreach (var hit in hits)
        {
            if (!double.IsFinite(hit.Distance) || hit.Distance < 0.0)
                continue;

            if (hit.Tier == PickTier.Interactable)
            {
                if (hit.IsCenterRay)
                {
                    if (hit.Distance < bestCenterInteractableDistance)
                    {
                        bestCenterInteractableDistance = hit.Distance;
                        bestCenterInteractable = hit.Target;
                    }
                }
                else if (hit.Distance < bestConeDistance)
                {
                    bestConeDistance = hit.Distance;
                    bestConeInteractable = hit.Target;
                }
            }
            else if (hit.Tier == PickTier.Carryable && hit.IsCenterRay && hit.Distance < bestCenterCarryableDistance)
            {
                bestCenterCarryableDistance = hit.Distance;
                bestCenterCarryable = hit.Target;
            }
        }

        return bestCenterInteractable ?? bestConeInteractable ?? bestCenterCarryable;
    }
}
