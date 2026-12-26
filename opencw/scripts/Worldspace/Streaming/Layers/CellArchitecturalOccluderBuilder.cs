using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr.Fo4;

namespace OpenCommonwealth;

public readonly record struct OccluderBoxSpec(Vector3 Size, Vector3 Center);

public static class CellArchitecturalOccluderBuilder
{
    public const float MinMajorExtentMetres = 6.0f;
    public const float MinThicknessMetres = 0.35f;
    public const float MaxSlabThicknessMetres = 2.2f;
    public const float MinVolumeCubicMetres = 18.0f;
    public const float ConservativeInsetScale = 0.85f;
    public const int MaxOccludersPerCell = 64;
    private const string OccluderNodeName = "__ArchOccluder_Cell";

    private static readonly int[] BoxTriangleIndices =
    {
        0, 2, 1, 0, 3, 2,
        4, 5, 6, 4, 6, 7,
        0, 1, 5, 0, 5, 4,
        2, 3, 7, 2, 7, 6,
        0, 4, 7, 0, 7, 3,
        1, 2, 6, 1, 6, 5,
    };

    private static readonly string[] NonOpaqueTokens =
    {
        "glass", "window", "fence", "grate", "wire", "chainlink", "mesh",
        "foliage", "tree", "bush", "shrub", "hedge", "vine", "ivy", "leaf",
        "decal", "water", "door", "scaffold", "ladder", "railing", "bar",
    };

    private const int MaxOpaqueNameCacheEntries = 4096;
    private static readonly Dictionary<string, bool> OpaqueNameCache = new(StringComparer.Ordinal);
    private static bool? _enabledOverride;

    public static bool Enabled
    {
        get => _enabledOverride ?? !string.Equals(System.Environment.GetEnvironmentVariable("OPENCW_ARCH_OCCLUDERS"), "0", StringComparison.Ordinal);
        set => _enabledOverride = value;
    }

    public static bool TryComputeConservativeBox(Vector3 size, Vector3 center, out OccluderBoxSpec spec)
    {
        spec = default;
        if (!IsFinitePositive(size)) return false;
        double ax = size.X, ay = size.Y, az = size.Z;
        int majorAxes = (ax >= MinMajorExtentMetres ? 1 : 0) + (ay >= MinMajorExtentMetres ? 1 : 0) + (az >= MinMajorExtentMetres ? 1 : 0);
        double minAxis = Math.Min(ax, Math.Min(ay, az));
        double volume = ax * ay * az;
        if (majorAxes < 2 || minAxis < MinThicknessMetres || minAxis > MaxSlabThicknessMetres || volume < MinVolumeCubicMetres)
            return false;
        spec = new OccluderBoxSpec(size * ConservativeInsetScale, center);
        return true;
    }

    public static bool IsOpaqueArchitecturalName(string nameOrPath)
    {
        if (string.IsNullOrEmpty(nameOrPath)) return true;
        for (int i = 0; i < NonOpaqueTokens.Length; i++)
            if (nameOrPath.Contains(NonOpaqueTokens[i], StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    private static bool IsOpaqueArchitecturalNameCached(string nameOrPath)
    {
        if (string.IsNullOrEmpty(nameOrPath)) return true;
        if (OpaqueNameCache.TryGetValue(nameOrPath, out bool opaque)) return opaque;
        opaque = IsOpaqueArchitecturalName(nameOrPath);
        if (OpaqueNameCache.Count >= MaxOpaqueNameCacheEntries) OpaqueNameCache.Clear();
        OpaqueNameCache[nameOrPath] = opaque;
        return opaque;
    }

    public static (Vector3[] Vertices, int[] Indices) BuildMergedBoxGeometry(IReadOnlyList<(Transform3D LocalTransform, OccluderBoxSpec Box)> boxes)
    {
        int count = boxes.Count;
        if (count == 0) return (Array.Empty<Vector3>(), Array.Empty<int>());
        var verts = new Vector3[count * 8];
        var indices = new int[count * 36];
        for (int b = 0; b < count; b++)
        {
            var (xform, box) = boxes[b];
            var h = box.Size * 0.5f;
            var c = box.Center;
            int vBase = b * 8;
            verts[vBase + 0] = xform * new Vector3(c.X - h.X, c.Y - h.Y, c.Z - h.Z);
            verts[vBase + 1] = xform * new Vector3(c.X + h.X, c.Y - h.Y, c.Z - h.Z);
            verts[vBase + 2] = xform * new Vector3(c.X + h.X, c.Y + h.Y, c.Z - h.Z);
            verts[vBase + 3] = xform * new Vector3(c.X - h.X, c.Y + h.Y, c.Z - h.Z);
            verts[vBase + 4] = xform * new Vector3(c.X - h.X, c.Y - h.Y, c.Z + h.Z);
            verts[vBase + 5] = xform * new Vector3(c.X + h.X, c.Y - h.Y, c.Z + h.Z);
            verts[vBase + 6] = xform * new Vector3(c.X + h.X, c.Y + h.Y, c.Z + h.Z);
            verts[vBase + 7] = xform * new Vector3(c.X - h.X, c.Y + h.Y, c.Z + h.Z);

            int iBase = b * 36;
            for (int k = 0; k < 36; k++)
                indices[iBase + k] = vBase + BoxTriangleIndices[k];
        }
        return (verts, indices);
    }

    public static int BuildForCell(Node3D cellRoot)
    {
        if (!Enabled || !GodotObject.IsInstanceValid(cellRoot)) return 0;
        if (cellRoot.GetNodeOrNull<OccluderInstance3D>(OccluderNodeName) != null
            || cellRoot.GetNodeOrNull<OccluderInstance3D>("ExteriorOccluder") != null)
            return 0;

        var candidates = new List<(double Volume, Transform3D LocalTransform, OccluderBoxSpec Box)>(64);
        var aabbCache = new Dictionary<Rid, Aabb>(128);
        CollectCandidates(cellRoot, cellRoot, Transform3D.Identity, aabbCache, candidates);
        if (candidates.Count == 0) return 0;

        candidates.Sort((a, b) => b.Volume.CompareTo(a.Volume));
        int limit = Math.Min(candidates.Count, MaxOccludersPerCell);
        var selected = new List<(Transform3D LocalTransform, OccluderBoxSpec Box)>(limit);
        for (int i = 0; i < limit; i++)
            selected.Add((candidates[i].LocalTransform, candidates[i].Box));

        var (verts, indices) = BuildMergedBoxGeometry(selected);
        var occluder = new ArrayOccluder3D();
        occluder.SetArrays(verts, indices);
        var inst = new OccluderInstance3D
        {
            Name = OccluderNodeName,
            Occluder = occluder,
        };
        cellRoot.AddChild(inst);
        return limit;
    }

    private static void CollectCandidates(
        Node3D cellRoot,
        Node node,
        Transform3D localToCell,
        Dictionary<Rid, Aabb> aabbCache,
        List<(double Volume, Transform3D LocalTransform, OccluderBoxSpec Box)> outList)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        if (node is StaticBody3D or CollisionShape3D or NavigationRegion3D or Light3D or ReflectionProbe or Marker3D or MultiMeshInstance3D)
            return;
        if (node != cellRoot)
        {
            if (node is RigidBody3D or CharacterBody3D or AnimatableBody3D or OccluderInstance3D)
                return;
            using (var script = node.GetScript())
                if (script.VariantType != Variant.Type.Nil) return;
        }

        string scene = node.SceneFilePath;
        if (!string.IsNullOrEmpty(scene) && !IsOpaqueArchitecturalNameCached(scene)) return;

        Transform3D curTransform = node == cellRoot
            ? localToCell
            : node is Node3D n3d ? localToCell * n3d.Transform : localToCell;

        if (node is MeshInstance3D mi && IsEligibleOpaqueArch(mi))
        {
            var mesh = mi.Mesh!;
            var rid = mesh.GetRid();
            if (!aabbCache.TryGetValue(rid, out var aabb))
            {
                aabb = mesh.GetAabb();
                aabbCache[rid] = aabb;
            }
            var scale = curTransform.Basis.Scale;
            var scaledSize = new Vector3(Mathf.Abs(aabb.Size.X * scale.X), Mathf.Abs(aabb.Size.Y * scale.Y), Mathf.Abs(aabb.Size.Z * scale.Z));
            if (TryComputeConservativeBox(scaledSize, aabb.GetCenter(), out var box))
            {
                var unscaledXform = new Transform3D(curTransform.Basis.Orthonormalized(), curTransform.Origin);
                var scaledCenter = new Vector3(aabb.GetCenter().X * scale.X, aabb.GetCenter().Y * scale.Y, aabb.GetCenter().Z * scale.Z);
                outList.Add((scaledSize.X * scaledSize.Y * scaledSize.Z, unscaledXform, box with { Center = scaledCenter }));
            }
        }

        for (int i = 0, n = node.GetChildCount(); i < n; i++)
            CollectCandidates(cellRoot, node.GetChild(i), curTransform, aabbCache, outList);
    }

    private static bool IsEligibleOpaqueArch(MeshInstance3D mi)
    {
        if (mi.Mesh == null || mi.Transparency > 0.01f) return false;
        var cast = mi.CastShadow;
        if (cast == GeometryInstance3D.ShadowCastingSetting.Off || cast == GeometryInstance3D.ShadowCastingSetting.ShadowsOnly) return false;
        if (!mi.Skeleton.IsEmpty || mi.HasMeta(SolidGlassTable.ShadowTwinMeta)) return false;
        return IsOpaqueArchitecturalNameCached(mi.Name.ToString());
    }

    private static bool IsFinitePositive(Vector3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z) && v.X > 0.0 && v.Y > 0.0 && v.Z > 0.0;
}
