using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Hkx;

/// <summary>
/// Request parameters for per-subsegment biped skin part culling.
/// </summary>
public sealed record BipedSkinCullingRequest(
    int BipedObject,
    bool FirstPerson,
    uint FirstPersonSlotsMask,
    int PipboySlot,
    bool HasPipboy,
    IReadOnlyDictionary<int, string>? EquippedModelsBySlot = null,
    bool IsDismembered = false,
    Func<int, bool>? IsSegmentDismembered = null)
{
    public const int BipedNone = -1;
    public const int SlotIndexOffset = 30;
    public const int MaxBipedSlot = 31;
    public const int MeatcapMinUserIndex = 100;
    public const int MeatcapMaxUserIndex = 102;
    public const int PipboySubSegmentOffset = 130;

    public static bool FillsSlot(uint mask, int slot) =>
        (uint)slot <= MaxBipedSlot && (mask & (1u << slot)) != 0;
}

/// <summary>
/// Pure per-subsegment visibility rules for body/armor slots 30..61, meatcap slots 100..102,
/// Pip-Boy arm partitions (pipboy + 30 hidden when Pip-Boy equipped; pipboy + 130 shown when Pip-Boy equipped),
/// first-person race slot masks, same-model-part matching, and dismemberment masks.
/// </summary>
public static class BipedSkinSegmentCulling
{
    private const int HeaderInts = 2;
    private const int SegmentInts = 3;

    public static bool IsSubSegmentVisible(int segmentIndex, int userIndex, BipedSkinCullingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.PipboySlot >= 0 && userIndex == request.PipboySlot + BipedSkinCullingRequest.PipboySubSegmentOffset)
            return request.HasPipboy;

        if (userIndex >= BipedSkinCullingRequest.MeatcapMinUserIndex && userIndex <= BipedSkinCullingRequest.MeatcapMaxUserIndex)
            return false;

        int slot = userIndex - BipedSkinCullingRequest.SlotIndexOffset;
        if ((uint)slot > BipedSkinCullingRequest.MaxBipedSlot)
            return true;

        bool visible = false;
        if (request.PipboySlot >= 0 && userIndex == request.PipboySlot + BipedSkinCullingRequest.SlotIndexOffset)
        {
            visible = !request.HasPipboy;
        }
        else if (request.FirstPerson && !BipedSkinCullingRequest.FillsSlot(request.FirstPersonSlotsMask, slot))
        {
            visible = false;
        }
        else if (userIndex == request.BipedObject + BipedSkinCullingRequest.SlotIndexOffset)
        {
            visible = true;
        }
        else if (request.EquippedModelsBySlot is not null
            && request.EquippedModelsBySlot.TryGetValue(slot, out var slotModel)
            && request.EquippedModelsBySlot.TryGetValue(request.BipedObject, out var equippedModel)
            && !string.IsNullOrEmpty(slotModel)
            && string.Equals(slotModel, equippedModel, StringComparison.OrdinalIgnoreCase))
        {
            visible = true;
        }

        if (visible && request.IsDismembered && request.IsSegmentDismembered?.Invoke(segmentIndex) == true)
            visible = false;

        return visible;
    }

    /// <summary>
    /// Computes the culled triangle index buffer from a flat BodySegmentTable and original triangle indices.
    /// Hidden triangles collapse to degenerate (v0, v0, v0) preserving triangle count and order.
    /// Returns null if the flat segment table is malformed or does not match the index count.
    /// </summary>
    public static int[]? ComputeVisibleIndices(int[] flatSegments, int[] originalIndices, BipedSkinCullingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (flatSegments is null || originalIndices is null) return null;
        if (flatSegments.Length < HeaderInts || originalIndices.Length != flatSegments[0] * 3) return null;

        int triangleCount = flatSegments[0];
        int segmentCount = flatSegments[1];
        var result = (int[])originalIndices.Clone();

        int at = HeaderInts;
        for (int seg = 0; seg < segmentCount && at + SegmentInts <= flatSegments.Length; seg++)
        {
            int subCount = flatSegments[at + 2];
            at += SegmentInts;

            for (int j = 0; j < subCount && at + SegmentInts <= flatSegments.Length; j++, at += SegmentInts)
            {
                int subFirst = flatSegments[at];
                int subTris = flatSegments[at + 1];
                int userIndex = flatSegments[at + 2];
                if (userIndex < 0 || subFirst < 0 || subTris <= 0 || (long)subFirst + subTris > triangleCount)
                    continue;

                if (!IsSubSegmentVisible(seg, userIndex, request))
                    CollapseRange(result, subFirst, subTris);
            }
        }
        return result;
    }

    /// <summary>
    /// Resolves a per-mesh <see cref="BipedSkinCullingRequest"/> when sweeping a multi-mesh rig with
    /// <see cref="BipedSkinCullingRequest.BipedNone"/>: every non-Pip-Boy body/limb/armor slot present in
    /// <paramref name="flatSegments"/> that is not masked by <paramref name="coveredByOtherSlotsMask"/>
    /// is treated as belonging to this mesh's own model part so non-covered head/hand/limb/armor
    /// sub-segments are preserved instead of collapsed.
    /// </summary>
    public static BipedSkinCullingRequest BuildRequestForMesh(
        int[] flatSegments,
        BipedSkinCullingRequest template,
        uint coveredByOtherSlotsMask = 0u)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.BipedObject != BipedSkinCullingRequest.BipedNone || flatSegments is null || flatSegments.Length < HeaderInts)
            return template;

        int segmentCount = flatSegments[1];
        Dictionary<int, string>? ownedSlots = null;
        int primarySlot = BipedSkinCullingRequest.BipedNone;
        const string meshModelToken = "__mesh__";

        int at = HeaderInts;
        for (int seg = 0; seg < segmentCount && at + SegmentInts <= flatSegments.Length; seg++)
        {
            int subCount = flatSegments[at + 2];
            at += SegmentInts;

            for (int j = 0; j < subCount && at + SegmentInts <= flatSegments.Length; j++, at += SegmentInts)
            {
                int userIndex = flatSegments[at + 2];
                int slot = userIndex - BipedSkinCullingRequest.SlotIndexOffset;
                if ((uint)slot > BipedSkinCullingRequest.MaxBipedSlot) continue;
                if (slot == template.PipboySlot) continue;
                if (BipedSkinCullingRequest.FillsSlot(coveredByOtherSlotsMask, slot)) continue;

                ownedSlots ??= new Dictionary<int, string>();
                if (primarySlot == BipedSkinCullingRequest.BipedNone)
                    primarySlot = slot;
                ownedSlots[slot] = meshModelToken;
            }
        }

        if (ownedSlots is null)
            return template;

        return template with
        {
            BipedObject = primarySlot,
            EquippedModelsBySlot = ownedSlots,
        };
    }

    /// <summary>
    /// Resolves the equipment-covered biped slot mask that may cull sub-segments on a mesh.
    /// Head-part meshes (face, head-rear, hair, beard, eyes, mouth) carry a lower-neck sub-segment
    /// tagged with body slot 33 for dismemberment partitioning; wearing torso clothing or armor
    /// must never cull those neck-seam triangles.
    /// </summary>
    public static uint ResolveCoveredSlotsMaskForMesh(
        string? meshName,
        uint coveredByOtherSlotsMask,
        bool isBodySkinTarget = true)
    {
        if (coveredByOtherSlotsMask == 0u || !isBodySkinTarget)
            return 0u;
        if (HeadPartVisibilityRules.ClassifyHeadPartMesh(meshName) != HeadPartSlotKind.Other)
            return 0u;
        return coveredByOtherSlotsMask;
    }

    /// <summary>
    /// Returns the biped slot indices whose extra head geometry should be hidden when hair or beard is equipped.
    /// </summary>
    public static IReadOnlyList<int> HeadExtraSlotsToHide(
        int raceHairObject,
        int raceBeardObject,
        int bipedObject,
        IReadOnlyDictionary<int, string?>? armorAddonBySlot)
    {
        if (armorAddonBySlot is null || (bipedObject != raceHairObject && bipedObject != raceBeardObject))
            return Array.Empty<int>();
        if (!armorAddonBySlot.TryGetValue(bipedObject, out var activeAddon) || string.IsNullOrEmpty(activeAddon))
            return Array.Empty<int>();

        var hidden = new List<int>();
        for (int i = 0; i <= BipedSkinCullingRequest.MaxBipedSlot; i++)
        {
            if (i == bipedObject) continue;
            if (armorAddonBySlot.TryGetValue(i, out var otherAddon)
                && string.Equals(otherAddon, activeAddon, StringComparison.OrdinalIgnoreCase))
            {
                hidden.Add(i);
            }
        }
        return hidden;
    }

    private static void CollapseRange(int[] indices, int firstTriangle, int triangleCount)
    {
        int start = firstTriangle * 3;
        int end = (firstTriangle + triangleCount) * 3;
        for (int i = start; i < end; i += 3)
            indices[i + 1] = indices[i + 2] = indices[i];
    }
}
