namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Materials;
using Radicle.Interop;

public static class NifSkinSegments
{
    public static Dictionary<int, BodySegmentTable> Read(byte[] nifBytes, IEnumerable<PlainNifPart> parts, string label) =>
        BodySegmentTable.Read(nifBytes, parts, label, message => GD.PrintErr($"NifSkinSegments: {message}"));

    public static void Attach(MeshInstance3D mesh, BodySegmentTable table) =>
        mesh.SetMeta(BodySegmentTable.MetaKey, Variant.CreateFrom(table.ToFlat()));

    public static void AttachSurface(MeshInstance3D mesh, int surfaceCount, int surfaceIndex, BodySegmentTable table)
    {
        mesh.SetMeta(BodySegmentTable.SurfaceCountMetaKey, surfaceCount);
        mesh.SetMeta(BodySegmentTable.SurfaceMetaKey(surfaceIndex), Variant.CreateFrom(table.ToFlat()));
    }

    public static bool HasSegmentMetadata(MeshInstance3D mesh) =>
        mesh.HasMeta(BodySegmentTable.MetaKey) || mesh.HasMeta(BodySegmentTable.SurfaceCountMetaKey);

    private const Mesh.ArrayFormat PresenceMask = (Mesh.ArrayFormat)((1 << (int)Mesh.ArrayType.Max) - 1);

    /* Constraint: scene meshes are shared between actors, so each cut mesh is a per-instance copy and the shared one is never edited. */
    public static void Sever(Node root, int segment)
    {
        if (!GodotObject.IsInstanceValid(root)) return;
        for (int i = 0, count = root.GetChildCount(); i < count; i++)
            SeverRecursive(root.GetChild(i), segment);
    }

    private static void SeverRecursive(Node node, int segment)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D { Mesh: ArrayMesh source } instance && HasSegmentMetadata(instance))
        {
            try
            {
                if (instance.HasMeta(NifSkinConverter.DismemberCapMeta)) ShowCap(instance, source, segment);
                else CutSegment(instance, source, segment);
            }
            catch (Exception e)
            {
                GD.PrintErr($"NifSkinSegments: segment {segment} of '{instance.Name}' not cut: {e.Message}");
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            SeverRecursive(node.GetChild(i), segment);
    }

    private static bool CutSegment(MeshInstance3D instance, ArrayMesh source, int segment)
    {
        if (instance.HasMeta(BodySegmentTable.SurfaceCountMetaKey))
            return CutSegmentMultiSurface(instance, source, segment);
        int[] flat;
        using (var metaVar = instance.GetMeta(BodySegmentTable.MetaKey))
            flat = metaVar.AsInt32Array();
        if (source.GetSurfaceCount() != 1 || !BodySegmentTable.TrySegmentSpan(flat, segment, out var first, out var count)) return false;
        using var arrays = source.SurfaceGetArrays(0);
        int[] indices;
        using (var indexVar = arrays[(int)Mesh.ArrayType.Index])
            indices = indexVar.AsInt32Array();
        if (indices.Length != flat[0] * 3)
        {
            GD.PushWarning($"NifSkinSegments: '{instance.Name}' has {indices.Length / 3} triangles, its body segments describe {flat[0]}; segment {segment} not cut.");
            return false;
        }
        if (!instance.HasMeta(CutSourceMeta)) instance.SetMeta(CutSourceMeta, source);
        arrays[(int)Mesh.ArrayType.Index] = BodySegmentTable.HideTriangles(indices, first, count);
        return Replace(instance, source, arrays, segment);
    }

    private static bool CutSegmentMultiSurface(MeshInstance3D instance, ArrayMesh source, int segment)
    {
        int surfaceCount = source.GetSurfaceCount();
        bool anyCut = false;
        var updatedArrays = new Godot.Collections.Array[surfaceCount];
        for (int s = 0; s < surfaceCount; s++)
        {
            var arrays = source.SurfaceGetArrays(s);
            updatedArrays[s] = arrays;
            var key = BodySegmentTable.SurfaceMetaKey(s);
            if (!instance.HasMeta(key)) continue;
            int[] flat;
            using (var metaVar = instance.GetMeta(key))
                flat = metaVar.AsInt32Array();
            if (!BodySegmentTable.TrySegmentSpan(flat, segment, out var first, out var count) || count <= 0) continue;
            int[] indices;
            using (var indexVar = arrays[(int)Mesh.ArrayType.Index])
                indices = indexVar.AsInt32Array();
            if (indices.Length != flat[0] * 3) continue;
            arrays[(int)Mesh.ArrayType.Index] = BodySegmentTable.HideTriangles(indices, first, count);
            anyCut = true;
        }
        if (!anyCut)
        {
            foreach (var arr in updatedArrays) arr.Dispose();
            return false;
        }
        if (!instance.HasMeta(CutSourceMeta)) instance.SetMeta(CutSourceMeta, source);
        bool replaced = ReplaceMultiSurface(instance, source, updatedArrays, segment);
        foreach (var arr in updatedArrays) arr.Dispose();
        return replaced;
    }

    public const string DecapitationHiddenMeta = "decapitation_hidden";
    public const string WeaponAttachmentMeta = "weapon_attachment";

    public static bool IsWeaponAttachment(Node node)
    {
        for (Node? current = node; current != null; current = current.GetParent())
        {
            if (current.HasMeta(WeaponAttachmentMeta)) return true;
            var name = current.Name.ToString();
            if (name.Contains("WeaponAttach", StringComparison.OrdinalIgnoreCase)
                || name.Contains("EquippedWeapon", StringComparison.OrdinalIgnoreCase)
                || name.Equals("WEAPON", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsDecapitationHeadPart(MeshInstance3D mesh)
    {
        if (!GodotObject.IsInstanceValid(mesh)) return false;
        if (HasSegmentMetadata(mesh) || mesh.HasMeta(NifSkinConverter.DismemberCapMeta)) return false;
        if (IsWeaponAttachment(mesh)) return false;
        string? slot = null;
        if (mesh.HasMeta(OpenCommonwealth.PlayerAppearanceApplier.DynamicSlotMeta))
        {
            using var slotVar = mesh.GetMeta(OpenCommonwealth.PlayerAppearanceApplier.DynamicSlotMeta);
            slot = slotVar.AsString();
        }
        return HeadPartVisibilityRules.IsDecapitationHeadPart(mesh.Name.ToString(), slot);
    }

    public static List<MeshInstance3D> CollectSeparateHeadParts(Node root)
    {
        var list = new List<MeshInstance3D>();
        if (!GodotObject.IsInstanceValid(root)) return list;
        CollectSeparateHeadPartsRecursive(root, list);
        return list;
    }

    private static void CollectSeparateHeadPartsRecursive(Node node, List<MeshInstance3D> list)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D mesh && mesh.Visible && IsDecapitationHeadPart(mesh))
            list.Add(mesh);
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            CollectSeparateHeadPartsRecursive(node.GetChild(i), list);
    }

    public static int HideSeparateHeadParts(Node root)
    {
        if (!GodotObject.IsInstanceValid(root)) return 0;
        int hidden = 0;
        HideSeparateHeadPartsRecursive(root, ref hidden);
        return hidden;
    }

    private static void HideSeparateHeadPartsRecursive(Node node, ref int hidden)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D mesh && IsDecapitationHeadPart(mesh) && mesh.Visible)
        {
            mesh.Visible = false;
            mesh.SetMeta(DecapitationHiddenMeta, true);
            hidden++;
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            HideSeparateHeadPartsRecursive(node.GetChild(i), ref hidden);
    }

    public static int RestoreDecapitationHeadParts(Node root)
    {
        if (!GodotObject.IsInstanceValid(root)) return 0;
        int restored = 0;
        RestoreDecapitationHeadPartsRecursive(root, ref restored);
        return restored;
    }

    private static void RestoreDecapitationHeadPartsRecursive(Node node, ref int restored)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D mesh && mesh.HasMeta(DecapitationHiddenMeta))
        {
            mesh.RemoveMeta(DecapitationHiddenMeta);
            if (!mesh.HasMeta(AppearanceHiddenMeta) && !mesh.HasMeta(EquipmentCulledMeta))
            {
                mesh.Visible = true;
                restored++;
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            RestoreDecapitationHeadPartsRecursive(node.GetChild(i), ref restored);
    }

    private const string CapSourceMeta = "cap_source";
    private const string CapCutsMeta = "cap_cuts";
    private const string CutSourceMeta = "body_segments_cut_source";
    private const string SegmentSourceMeta = "body_segments_source";
    public const string AppearanceHiddenMeta = "chargen_appearance_hidden";
    internal const string EquipmentCulledMeta = "equipment_headpart_culled";
    internal const string GoreMaterialOverrideMeta = "gore_material_override";

    public static void RestoreAllSegments(Node root)
    {
        if (!GodotObject.IsInstanceValid(root)) return;
        RestoreAllSegmentsRecursive(root);
        RestoreDecapitationHeadParts(root);
    }

    private static void RestoreAllSegmentsRecursive(Node node)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D mesh)
        {
            if (mesh.HasMeta(CutSourceMeta))
            {
                using (var sourceMeta = mesh.GetMeta(CutSourceMeta))
                    if (sourceMeta.As<ArrayMesh>() is { } source)
                        mesh.Mesh = source;
                mesh.RemoveMeta(CutSourceMeta);
            }
            if (mesh.HasMeta(NifSkinConverter.DismemberCapMeta))
            {
                if (mesh.HasMeta(CapSourceMeta))
                {
                    using (var sourceMeta = mesh.GetMeta(CapSourceMeta))
                        if (sourceMeta.As<ArrayMesh>() is { } source)
                            mesh.Mesh = source;
                    mesh.RemoveMeta(CapSourceMeta);
                }
                if (mesh.HasMeta(CapCutsMeta)) mesh.RemoveMeta(CapCutsMeta);
                mesh.Visible = false;
            }
            if (mesh.HasMeta(GoreMaterialOverrideMeta))
            {
                int count = mesh.Mesh?.GetSurfaceCount() ?? 0;
                for (int s = 0; s < count; s++)
                {
                    if (mesh.GetSurfaceOverrideMaterial(s) is { } ov && ov.HasMeta(GoreMaterialOverrideMeta))
                        mesh.SetSurfaceOverrideMaterial(s, null);
                }
                mesh.RemoveMeta(GoreMaterialOverrideMeta);
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            RestoreAllSegmentsRecursive(node.GetChild(i));
    }

    /// <summary>
    /// Updates per-subsegment skin visibility across all skinned meshes under <paramref name="root"/>
    /// that carry a <see cref="BodySegmentTable.MetaKey"/> table. Original indices are preserved on
    /// <see cref="SegmentSourceMeta"/> so equipping/unequipping armor or toggling Pip-Boy restores hidden partitions cleanly.
    /// When <see cref="BipedSkinCullingRequest.BipedObject"/> is <see cref="BipedSkinCullingRequest.BipedNone"/>,
    /// each mesh resolves its own non-covered sub-segment slots via <see cref="BipedSkinSegmentCulling.BuildRequestForMesh"/>.
    /// </summary>
    public static int ApplyBipedSkinParts(
        Node root,
        BipedSkinCullingRequest request,
        uint coveredByOtherSlotsMask = 0u,
        Func<MeshInstance3D, bool>? maskCoveredSlots = null)
    {
        if (!GodotObject.IsInstanceValid(root) || request is null) return 0;
        int updated = 0;
        ApplyBipedSkinPartsRecursive(root, request, coveredByOtherSlotsMask, maskCoveredSlots, ref updated);
        return updated;
    }

    private static void ApplyBipedSkinPartsRecursive(
        Node node,
        BipedSkinCullingRequest request,
        uint coveredByOtherSlotsMask,
        Func<MeshInstance3D, bool>? maskCoveredSlots,
        ref int updated)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D { Mesh: ArrayMesh current } instance
            && instance.HasMeta(BodySegmentTable.MetaKey)
            && !instance.HasMeta(NifSkinConverter.DismemberCapMeta))
        {
            bool isBodySkinTarget = ClassifyHeadPart(instance) == HeadPartSlotKind.Other
                && (maskCoveredSlots is null || maskCoveredSlots(instance));
            uint meshCoveredMask = BipedSkinSegmentCulling.ResolveCoveredSlotsMaskForMesh(
                instance.Name.ToString(),
                coveredByOtherSlotsMask,
                isBodySkinTarget);
            if (ApplyBipedSkinPartsMesh(instance, current, request, meshCoveredMask))
                updated++;
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            ApplyBipedSkinPartsRecursive(node.GetChild(i), request, coveredByOtherSlotsMask, maskCoveredSlots, ref updated);
    }

    private static bool ApplyBipedSkinPartsMesh(MeshInstance3D instance, ArrayMesh current, BipedSkinCullingRequest request, uint coveredByOtherSlotsMask)
    {
        if (!instance.HasMeta(SegmentSourceMeta))
            instance.SetMeta(SegmentSourceMeta, current);
        using var sourceMeta = instance.GetMeta(SegmentSourceMeta);
        if (sourceMeta.As<ArrayMesh>() is not { } source || source.GetSurfaceCount() != 1)
            return false;

        int[] flat;
        using (var flatMeta = instance.GetMeta(BodySegmentTable.MetaKey))
            flat = flatMeta.AsInt32Array();
        using var arrays = source.SurfaceGetArrays(0);
        int[] originalIndices;
        using (var indexVar = arrays[(int)Mesh.ArrayType.Index])
            originalIndices = indexVar.AsInt32Array();

        var meshRequest = BipedSkinSegmentCulling.BuildRequestForMesh(flat, request, coveredByOtherSlotsMask);
        var culled = BipedSkinSegmentCulling.ComputeVisibleIndices(flat, originalIndices, meshRequest);
        if (culled is null) return false;
        arrays[(int)Mesh.ArrayType.Index] = culled;
        return Replace(instance, source, arrays, meshRequest.BipedObject);
    }

    /// <summary>
    /// Updates head-part visibility across meshes under <paramref name="root"/>,
    /// hiding face geometry when the head slot is filled, or hiding hair, hair-sides, beard, and extra parts
    /// when covered by hats/helmets/masks, without un-hiding baked head parts hidden by LooksMenu or other systems.
    /// </summary>
    public static HeadPartVisibilityDecision FixDisplayedHeadParts(
        Node root,
        uint filledSlotsMask,
        RaceHeadBipedSlots? raceSlots = null,
        bool headEaten = false,
        bool allowDismembered = false,
        bool enableAllSegments = false)
    {
        var decision = HeadPartVisibilityRules.Evaluate(
            filledSlotsMask,
            raceSlots ?? RaceHeadBipedSlots.HumanDefault,
            headEaten,
            allowDismembered,
            enableAllSegments);
        if (!GodotObject.IsInstanceValid(root) || decision.SkipBecauseHeadEaten)
            return decision;
        ApplyHeadPartVisibilityRecursive(root, decision);
        return decision;
    }

    private static void ApplyHeadPartVisibilityRecursive(Node node, HeadPartVisibilityDecision decision)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is MeshInstance3D mesh)
        {
            var kind = ClassifyHeadPart(mesh);
            if (kind != HeadPartSlotKind.Other)
            {
                bool hiddenByAppearance = mesh.HasMeta(AppearanceHiddenMeta);
                bool previouslyCulled = mesh.HasMeta(EquipmentCulledMeta);
                bool nextVisible = HeadPartVisibilityRules.ResolveMeshVisibility(
                    mesh.Visible,
                    hiddenByAppearance,
                    previouslyCulled,
                    decision.ShouldHidePart(kind),
                    out bool nextCulled);
                mesh.Visible = nextVisible;
                if (nextCulled)
                    mesh.SetMeta(EquipmentCulledMeta, true);
                else if (previouslyCulled)
                    mesh.RemoveMeta(EquipmentCulledMeta);
            }
        }
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
            ApplyHeadPartVisibilityRecursive(node.GetChild(i), decision);
    }

    private static HeadPartSlotKind ClassifyHeadPart(MeshInstance3D mesh)
    {
        if (mesh.HasMeta(OpenCommonwealth.PlayerAppearanceApplier.DynamicSlotMeta))
        {
            using var slotVar = mesh.GetMeta(OpenCommonwealth.PlayerAppearanceApplier.DynamicSlotMeta);
            var slot = slotVar.AsString();
            if (string.Equals(slot, "hair", StringComparison.OrdinalIgnoreCase))
            {
                var name = mesh.Name.ToString();
                return name.Contains("HairSides", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("HairLong", StringComparison.OrdinalIgnoreCase)
                    ? HeadPartSlotKind.HairSides
                    : HeadPartSlotKind.Hair;
            }
            if (string.Equals(slot, "beard", StringComparison.OrdinalIgnoreCase))
                return HeadPartSlotKind.Beard;
            if (string.Equals(slot, "brow", StringComparison.OrdinalIgnoreCase)
                || string.Equals(slot, "eyes", StringComparison.OrdinalIgnoreCase))
                return HeadPartSlotKind.Face;
        }
        return HeadPartVisibilityRules.ClassifyHeadPartMesh(mesh.Name.ToString());
    }

    /* Constraint: the untouched cap mesh is kept so a second cut can show its stump as well as the first. */
    private static void ShowCap(MeshInstance3D instance, ArrayMesh current, int segment)
    {
        if (!instance.HasMeta(CapSourceMeta)) instance.SetMeta(CapSourceMeta, current);
        using var sourceMeta = instance.GetMeta(CapSourceMeta);
        var source = sourceMeta.As<ArrayMesh>();
        int[] cuts;
        using (var cutsMeta = instance.GetMeta(CapCutsMeta, Array.Empty<int>()))
            cuts = [.. cutsMeta.AsInt32Array(), segment];
        instance.SetMeta(CapCutsMeta, cuts);
        if (instance.HasMeta(BodySegmentTable.SurfaceCountMetaKey))
        {
            int surfaceCount = source.GetSurfaceCount();
            bool anyShown = false;
            var updatedArrays = new Godot.Collections.Array[surfaceCount];
            for (int s = 0; s < surfaceCount; s++)
            {
                var arrays = source.SurfaceGetArrays(s);
                updatedArrays[s] = arrays;
                int[] indices;
                using (var indexVar = arrays[(int)Mesh.ArrayType.Index])
                    indices = indexVar.AsInt32Array();
                int[] collapsed = BodySegmentTable.HideTriangles(indices, 0, indices.Length / 3);
                var key = BodySegmentTable.SurfaceMetaKey(s);
                if (!instance.HasMeta(key))
                {
                    arrays[(int)Mesh.ArrayType.Index] = collapsed;
                    continue;
                }
                int[] flat;
                using (var flatMeta = instance.GetMeta(key))
                    flat = flatMeta.AsInt32Array();
                if (BodySegmentTable.CapIndices(flat, indices, cuts) is { } shown)
                {
                    arrays[(int)Mesh.ArrayType.Index] = shown;
                    anyShown = true;
                }
                else
                {
                    arrays[(int)Mesh.ArrayType.Index] = collapsed;
                }
            }
            if (anyShown && ReplaceMultiSurface(instance, source, updatedArrays, segment))
                instance.Visible = true;
            foreach (var arr in updatedArrays) arr.Dispose();
            return;
        }
        int[] singleFlat;
        using (var flatMeta = instance.GetMeta(BodySegmentTable.MetaKey))
            singleFlat = flatMeta.AsInt32Array();
        if (source.GetSurfaceCount() != 1) return;
        using var singleArrays = source.SurfaceGetArrays(0);
        int[] singleIndices;
        using (var indexVar = singleArrays[(int)Mesh.ArrayType.Index])
            singleIndices = indexVar.AsInt32Array();
        if (BodySegmentTable.CapIndices(singleFlat, singleIndices, cuts) is not { } singleShown) return;
        singleArrays[(int)Mesh.ArrayType.Index] = singleShown;
        if (Replace(instance, source, singleArrays, segment)) instance.Visible = true;
    }

    private static bool ReplaceMultiSurface(MeshInstance3D instance, ArrayMesh source, Godot.Collections.Array[] surfaceArrays, int segment)
    {
        var result = new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
        for (var i = 0; i < source.GetBlendShapeCount(); i++) result.AddBlendShape(source.GetBlendShapeName(i));
        for (var s = 0; s < surfaceArrays.Length; s++)
        {
            result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(s), surfaceArrays[s], source.SurfaceGetBlendShapeArrays(s), null, source.SurfaceGetFormat(s) & ~PresenceMask);
            if (result.GetSurfaceCount() <= s)
            {
                result.Dispose();
                GD.PushWarning($"NifSkinSegments: '{instance.Name}' surface {s} rebuilt empty; segment {segment} not cut.");
                return false;
            }
            result.SurfaceSetMaterial(s, source.SurfaceGetMaterial(s));
            result.SurfaceSetName(s, source.SurfaceGetName(s));
        }
        if (source.HasMeta(ShadowCasting.MeshMetaKey))
        {
            using var shadowMeta = source.GetMeta(ShadowCasting.MeshMetaKey);
            result.SetMeta(ShadowCasting.MeshMetaKey, shadowMeta);
        }
        instance.Mesh = result;
        return true;
    }

    private static bool Replace(MeshInstance3D instance, ArrayMesh source, Godot.Collections.Array arrays, int segment)
    {
        var result = new ArrayMesh { BlendShapeMode = source.BlendShapeMode };
        for (var i = 0; i < source.GetBlendShapeCount(); i++) result.AddBlendShape(source.GetBlendShapeName(i));
        result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(0), arrays, source.SurfaceGetBlendShapeArrays(0), null, source.SurfaceGetFormat(0) & ~PresenceMask);
        if (result.GetSurfaceCount() != 1)
        {
            result.Dispose();
            GD.PushWarning($"NifSkinSegments: '{instance.Name}' rebuilt without a surface; segment {segment} not cut.");
            return false;
        }
        result.SurfaceSetMaterial(0, source.SurfaceGetMaterial(0));
        result.SurfaceSetName(0, source.SurfaceGetName(0));
        if (source.HasMeta(ShadowCasting.MeshMetaKey))
        {
            using var shadowMeta = source.GetMeta(ShadowCasting.MeshMetaKey);
            result.SetMeta(ShadowCasting.MeshMetaKey, shadowMeta);
        }
        instance.Mesh = result;
        return true;
    }
}
