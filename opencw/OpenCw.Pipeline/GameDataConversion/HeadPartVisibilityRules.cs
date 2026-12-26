using System;

namespace OpenCommonwealth.Services.Hkx;

/// <summary>
/// Race biped object indices for head-part culling (head, hair, beard).
/// Standard HumanRace defaults (Biped Slot = 30 + object):
/// HairTop=0 (slot 30), HairLong/Sides=1 (slot 31), Head=2 (slot 32), Beard=18 (slot 48).
/// </summary>
public readonly record struct RaceHeadBipedSlots(
    int HeadObject = 2,
    int HairObject = 0,
    int BeardObject = 18)
{
    public static readonly RaceHeadBipedSlots HumanDefault = new(HeadObject: 2, HairObject: 0, BeardObject: 18);

    public int HairSidesObject => HairObject + 1;

    public static uint MaskFor(int bipedObject) =>
        (uint)bipedObject <= 31u ? 1u << bipedObject : 0u;
}

/// <summary>
/// Decision specifying which head-part slots should be hidden for the current equipped slots mask.
/// </summary>
public readonly record struct HeadPartVisibilityDecision(
    bool SkipBecauseHeadEaten,
    bool CullFaceGeometry,
    bool EnableAllFaceSegments,
    bool HideHair,
    bool HideHairSides,
    bool HideBeard,
    bool HideHeadRearMeatcap,
    int HairBipedObject,
    int HairSidesBipedObject,
    int BeardBipedObject)
{
    public bool ShouldHidePart(HeadPartSlotKind kind) => kind switch
    {
        HeadPartSlotKind.Face => CullFaceGeometry,
        HeadPartSlotKind.Hair => CullFaceGeometry || HideHair,
        HeadPartSlotKind.HairSides => CullFaceGeometry || HideHairSides,
        HeadPartSlotKind.Beard => CullFaceGeometry || HideBeard,
        HeadPartSlotKind.HeadRear => CullFaceGeometry,
        _ => false,
    };
}

public enum HeadPartSlotKind
{
    Other,
    Face,
    Hair,
    HairSides,
    Beard,
    HeadRear,
}

/// <summary>
/// Determines when hats, helmets, hoods, and masks hide the face, hair top, hair sides/long,
/// facial hair/beard (including extra parts), and head-rear meatcap.
/// </summary>
public static class HeadPartVisibilityRules
{
    public static HeadPartVisibilityDecision Evaluate(
        uint filledSlotsMask,
        RaceHeadBipedSlots raceSlots,
        bool headEaten = false,
        bool allowDismembered = false,
        bool enableAllSegments = false)
    {
        if (!allowDismembered && headEaten)
        {
            return new HeadPartVisibilityDecision(
                SkipBecauseHeadEaten: true,
                CullFaceGeometry: false,
                EnableAllFaceSegments: false,
                HideHair: false,
                HideHairSides: false,
                HideBeard: false,
                HideHeadRearMeatcap: false,
                HairBipedObject: raceSlots.HairObject,
                HairSidesBipedObject: raceSlots.HairSidesObject,
                BeardBipedObject: raceSlots.BeardObject);
        }

        bool cullFace = (filledSlotsMask & RaceHeadBipedSlots.MaskFor(raceSlots.HeadObject)) != 0;
        if (cullFace)
        {
            return new HeadPartVisibilityDecision(
                SkipBecauseHeadEaten: false,
                CullFaceGeometry: true,
                EnableAllFaceSegments: false,
                HideHair: true,
                HideHairSides: true,
                HideBeard: true,
                HideHeadRearMeatcap: false,
                HairBipedObject: raceSlots.HairObject,
                HairSidesBipedObject: raceSlots.HairSidesObject,
                BeardBipedObject: raceSlots.BeardObject);
        }

        bool hideHair = (filledSlotsMask & RaceHeadBipedSlots.MaskFor(raceSlots.HairObject)) != 0;
        bool hideHairSides = (filledSlotsMask & RaceHeadBipedSlots.MaskFor(raceSlots.HairSidesObject)) != 0;
        bool hideBeard = (filledSlotsMask & RaceHeadBipedSlots.MaskFor(raceSlots.BeardObject)) != 0;

        return new HeadPartVisibilityDecision(
            SkipBecauseHeadEaten: false,
            CullFaceGeometry: false,
            EnableAllFaceSegments: enableAllSegments,
            HideHair: hideHair,
            HideHairSides: hideHairSides,
            HideBeard: hideBeard,
            HideHeadRearMeatcap: true,
            HairBipedObject: raceSlots.HairObject,
            HairSidesBipedObject: raceSlots.HairSidesObject,
            BeardBipedObject: raceSlots.BeardObject);
    }

    /// <summary>
    /// Classifies a head-part mesh name for FixDisplayedHeadParts visibility updates.
    /// </summary>
    public static HeadPartSlotKind ClassifyHeadPartMesh(string? meshName)
    {
        if (string.IsNullOrWhiteSpace(meshName)) return HeadPartSlotKind.Other;
        if (meshName.Contains("HeadRear", StringComparison.OrdinalIgnoreCase))
            return HeadPartSlotKind.HeadRear;
        if (meshName.Contains("Beard", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Mustache", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Moustache", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("FacialHair", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Goatee", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Sideburn", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Stubble", StringComparison.OrdinalIgnoreCase))
            return HeadPartSlotKind.Beard;
        if (meshName.Contains("HairSides", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("HairLong", StringComparison.OrdinalIgnoreCase))
            return HeadPartSlotKind.HairSides;
        if (meshName.Contains("Hair", StringComparison.OrdinalIgnoreCase)
            && !meshName.Contains("Brow", StringComparison.OrdinalIgnoreCase)
            && !meshName.Contains("Lash", StringComparison.OrdinalIgnoreCase))
            return HeadPartSlotKind.Hair;
        if (meshName.Contains("Head", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Mouth", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Teeth", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Eye", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Brow", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Lash", StringComparison.OrdinalIgnoreCase))
            return HeadPartSlotKind.Face;
        return HeadPartSlotKind.Other;
    }

    private static readonly string[] HeadgearKeywords =
    [
        "Helmet", "Hat", "Hood", "Mask", "Beret", "Visor", "Cowl",
        "Headband", "Eyepatch", "Bandana", "Goggles", "Glasses", "Circlet", "Headgear",
    ];

    /// <summary>
    /// Returns true if the mesh name matches common headgear attachments that should hide or detach on decapitation.
    /// </summary>
    public static bool IsHeadgearMesh(string? meshName)
    {
        if (string.IsNullOrWhiteSpace(meshName)) return false;
        if (meshName.Contains("MeatCap", StringComparison.OrdinalIgnoreCase)
            || meshName.Contains("Stump", StringComparison.OrdinalIgnoreCase))
            return false;
        for (int i = 0; i < HeadgearKeywords.Length; i++)
            if (meshName.Contains(HeadgearKeywords[i], StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// Returns true if a separate mesh (without body segment tables) belongs to the head assembly
    /// and should be hidden/detached when the actor is decapitated.
    /// </summary>
    public static bool IsDecapitationHeadPart(string? meshName, string? dynamicSlot = null)
    {
        if (!string.IsNullOrWhiteSpace(dynamicSlot))
        {
            if (string.Equals(dynamicSlot, "hair", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dynamicSlot, "beard", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dynamicSlot, "brow", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dynamicSlot, "eyes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dynamicSlot, "head", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dynamicSlot, "face", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dynamicSlot, "headgear", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var kind = ClassifyHeadPartMesh(meshName);
        if (kind is HeadPartSlotKind.Face or HeadPartSlotKind.Hair or HeadPartSlotKind.HairSides or HeadPartSlotKind.Beard)
            return true;
        return IsHeadgearMesh(meshName);
    }

    /// <summary>
    /// Resolves the next visibility state of a head-part mesh during FixDisplayedHeadParts without
    /// un-hiding meshes that were hidden by LooksMenu (dynamic replacement or explicitly cleared)
    /// or another non-equipment system (such as path-tracing hair strip hiding).
    /// </summary>
    public static bool ResolveMeshVisibility(
        bool currentVisible,
        bool hiddenByAppearance,
        bool previouslyCulledByEquipment,
        bool shouldHideByEquipment,
        out bool nextCulledByEquipment)
    {
        if (hiddenByAppearance)
        {
            nextCulledByEquipment = false;
            return false;
        }

        if (shouldHideByEquipment)
        {
            nextCulledByEquipment = currentVisible || previouslyCulledByEquipment;
            return false;
        }

        nextCulledByEquipment = false;
        return previouslyCulledByEquipment ? true : currentVisible;
    }
}
