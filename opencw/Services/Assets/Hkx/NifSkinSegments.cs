namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Materials;
using Radicle.Interop;

public static class NifSkinSegments
{
    /* Constraint: NifFile.ReadSegments re-parses the NIF per call, so only skinned parts are asked and a failure drops that part's table, never the mesh. */
    public static Dictionary<int, BodySegmentTable> Read(byte[] nifBytes, IEnumerable<PlainNifPart> parts, string label)
    {
        var tables = new Dictionary<int, BodySegmentTable>();
        var skinned = parts.Where(part => part.Skin is not null && part.Block >= 0 && part.Indices.Length >= 3).ToArray();
        if (skinned.Length == 0) return tables;
        NifFile file;
        try { file = NifFile.FromBytes(nifBytes); }
        catch (Exception e) when (e is RadicleException or ArgumentException or OverflowException)
        {
            GD.PrintErr($"NifSkinSegments: Radicle could not read the shapes of {label}: {e.Message}");
            return tables;
        }
        foreach (var part in skinned)
        {
            var shape = file.Shapes.FirstOrDefault(candidate => candidate.Block == part.Block);
            if (shape is null || shape.Triangles.Length != part.Indices.Length)
            {
                GD.PushWarning($"NifSkinSegments: shape '{part.Name}' in {label} does not match Radicle's shape list; segments skipped.");
                continue;
            }
            try
            {
                if (file.ReadSegments(part.Block) is { } set && BodySegmentTable.Build(set, part.Indices.Length / 3) is { } table)
                    tables[part.Block] = table;
            }
            catch (Exception e) when (e is RadicleException or OverflowException)
            {
                GD.PrintErr($"NifSkinSegments: segments of shape '{part.Name}' in {label} unread: {e.Message}");
            }
        }
        return tables;
    }

    public static void Attach(MeshInstance3D mesh, BodySegmentTable table) =>
        mesh.SetMeta(BodySegmentTable.MetaKey, Variant.CreateFrom(table.ToFlat()));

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
        if (node is MeshInstance3D { Mesh: ArrayMesh source } instance && instance.HasMeta(BodySegmentTable.MetaKey))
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
        arrays[(int)Mesh.ArrayType.Index] = BodySegmentTable.HideTriangles(indices, first, count);
        return Replace(instance, source, arrays, segment);
    }

    private const string CapSourceMeta = "cap_source";
    private const string CapCutsMeta = "cap_cuts";

    /* Constraint: the untouched cap mesh is kept so a second cut can show its stump as well as the first. */
    private static void ShowCap(MeshInstance3D instance, ArrayMesh current, int segment)
    {
        if (!instance.HasMeta(CapSourceMeta)) instance.SetMeta(CapSourceMeta, current);
        using var sourceMeta = instance.GetMeta(CapSourceMeta);
        var source = sourceMeta.As<ArrayMesh>();
        int[] flat, cuts;
        using (var flatMeta = instance.GetMeta(BodySegmentTable.MetaKey))
            flat = flatMeta.AsInt32Array();
        using (var cutsMeta = instance.GetMeta(CapCutsMeta, Array.Empty<int>()))
            cuts = [.. cutsMeta.AsInt32Array(), segment];
        instance.SetMeta(CapCutsMeta, cuts);
        if (source.GetSurfaceCount() != 1) return;
        using var arrays = source.SurfaceGetArrays(0);
        int[] indices;
        using (var indexVar = arrays[(int)Mesh.ArrayType.Index])
            indices = indexVar.AsInt32Array();
        if (BodySegmentTable.CapIndices(flat, indices, cuts) is not { } shown) return;
        arrays[(int)Mesh.ArrayType.Index] = shown;
        if (Replace(instance, source, arrays, segment)) instance.Visible = true;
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
