using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using OpenCommonwealth.Services.Materials.OpenPbr;

namespace OpenCommonwealth.Services.Navigation;

internal static class NavmeshNativeBridge
{
    private const string BuildMethod = "build_navmesh_scene";

    private static readonly Lazy<bool> HasBuild = new(() => GardenBakerConverterBridge.ProbeBakerMethod(BuildMethod));

    private static volatile bool _disabled;

    public static bool IsAvailable() => HasBuild.Value && !_disabled;

    private static bool Disable(string reason)
    {
        _disabled = true;
        Console.Error.WriteLine($"[Nav] native navmesh build {reason}; using the C# builder for the rest of this run");
        return false;
    }

    public static bool TryBuild(IReadOnlyList<NavmeshData> meshes, float originX, float originY, uint largeForbiddenClass, string? plugins, out PackedScene? scene, out NavmeshBuilder.Stats stats)
    {
        scene = null;
        stats = default;
        if (!IsAvailable()) return false;
        try
        {
            var baker = Engine.GetSingleton(GardenBakerConverterBridge.BakerSingletonName);
            using var result = baker.Call(BuildMethod, GardenBakerConverterBridge.ToGodotDict(BuildSpec(meshes, originX, originY, largeForbiddenClass, plugins))).AsGodotDictionary();
            if (!result["ok"].AsBool())
                return Disable($"failed: {(result.TryGetValue("error", out var error) ? error.AsString() : "no error")}");
            var built = result["scene"].As<PackedScene>();
            if (built is null) return Disable("returned no scene");
            var skippedByMesh = result["skipped_links_by_mesh"].AsInt32Array();
            for (var i = 0; i < skippedByMesh.Length && i < meshes.Count; i++)
            {
                if (skippedByMesh[i] > 0)
                    GD.PushWarning($"[Nav] {meshes[i].FormKey} skipped {skippedByMesh[i]} excessive-drop or non-finite nav link(s)");
            }
            scene = built;
            stats = new NavmeshBuilder.Stats(result["regions"].AsInt32(), result["door_regions"].AsInt32(), result["links"].AsInt32(), result["skipped_triangles"].AsInt32(), result["skipped_links"].AsInt32());
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Disable($"threw: {ex.Message}");
        }
    }

    internal static Dictionary<string, object> BuildSpec(IReadOnlyList<NavmeshData> meshes, float originX, float originY, uint largeForbiddenClass, string? plugins)
    {
        var shift = NavmeshBuilder.ShiftOf(originX, originY);
        var meshSpecs = new List<Dictionary<string, object>>(meshes.Count);
        foreach (var mesh in meshes) meshSpecs.Add(MeshSpec(mesh, shift));
        var spec = new Dictionary<string, object>(32, StringComparer.Ordinal)
        {
            ["root_name"] = NavmeshBuilder.RootName,
            ["cover_root_name"] = NavmeshBuilder.CoverRootName,
            ["version_meta"] = NavmeshBuilder.VersionMeta,
            ["plugins_meta"] = NavmeshBuilder.PluginsMeta,
            ["navmesh_meta"] = NavmeshBuilder.NavmeshMeta,
            ["door_meta"] = NavmeshBuilder.DoorMeta,
            ["link_target_meta"] = NavmeshBuilder.LinkTargetMeta,
            ["cover_meta"] = NavmeshBuilder.CoverMeta,
            ["version"] = NavmeshBuilder.Version,
            ["layers_all"] = NavProfile.AllTriangles,
            ["layers_both"] = NavmeshBuilder.BothLayers,
            ["flag_preferred"] = NavTriangleRules.PreferredFlagMask,
            ["flag_water"] = NavTriangleRules.WaterFlagMask,
            ["cost_standard"] = NavTriangleRules.StandardTravelCost,
            ["cost_preferred"] = NavTriangleRules.PreferredTravelCost,
            ["cost_water"] = NavTriangleRules.WaterTravelCost,
            ["cost_water_crossing"] = NavTriangleRules.WaterCrossingCost,
            ["max_climb"] = NavLinkRules.MaxBidirectionalStepMeters,
            ["max_drop"] = NavLinkRules.MaxDropDownMeters,
            ["origin_x"] = originX,
            ["origin_y"] = originY,
            ["scale"] = WorldScale.Fo4ToGodot,
            ["large_forbidden_class"] = largeForbiddenClass,
            ["meshes"] = meshSpecs,
        };
        if (plugins != null) spec["plugins"] = plugins;
        return spec;
    }

    private static Dictionary<string, object> MeshSpec(NavmeshData mesh, Vector3 shift)
    {
        var spec = new Dictionary<string, object>(20, StringComparer.Ordinal)
        {
            ["form_key"] = mesh.FormKey,
            ["node_key"] = NavmeshBuilder.Sanitize(mesh.FormKey),
            ["vertices"] = mesh.Vertices,
            ["triangles"] = mesh.Triangles,
        };
        AddDoors(spec, mesh.Doors);
        if (mesh.TriangleClass is { } triangleClass) spec["triangle_class"] = Reinterpret(triangleClass);
        if (mesh.TriangleFlags is { } triangleFlags) spec["triangle_flags"] = Reinterpret(triangleFlags);
        if (mesh.Links is { Length: > 0 } links) AddLinks(spec, links);
        if (mesh.CoverNodes is { Length: > 0 } covers) AddCovers(spec, covers, shift);
        return spec;
    }

    private static int[] Reinterpret(uint[] values) => MemoryMarshal.Cast<uint, int>(values).ToArray();

    private static void AddDoors(Dictionary<string, object> spec, NavDoor[] doors)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var names = new List<string>();
        var nodeNames = new List<string>();
        var triangles = new int[doors.Length];
        var doorIds = new int[doors.Length];
        for (var i = 0; i < doors.Length; i++)
        {
            if (!ids.TryGetValue(doors[i].Door, out var id))
            {
                id = names.Count;
                ids[doors[i].Door] = id;
                names.Add(doors[i].Door);
                nodeNames.Add(NavmeshBuilder.Sanitize(doors[i].Door));
            }
            triangles[i] = doors[i].Triangle;
            doorIds[i] = id;
        }
        spec["door_tris"] = triangles;
        spec["door_ids"] = doorIds;
        spec["door_names"] = names.ToArray();
        spec["door_node_names"] = nodeNames.ToArray();
    }

    private static void AddLinks(Dictionary<string, object> spec, PlainNavLink[] links)
    {
        var triangles = new int[links.Length];
        var coords = new float[links.Length * 6];
        var targets = new string[links.Length];
        var targetTriangles = new int[links.Length];
        var targetEdges = new int[links.Length];
        for (var i = 0; i < links.Length; i++)
        {
            var link = links[i];
            triangles[i] = link.Triangle;
            link.Start.AsSpan(0, 3).CopyTo(coords.AsSpan(i * 6, 3));
            link.End.AsSpan(0, 3).CopyTo(coords.AsSpan(i * 6 + 3, 3));
            targets[i] = link.Target;
            targetTriangles[i] = link.TargetTriangle;
            targetEdges[i] = link.TargetEdge;
        }
        spec["link_tris"] = triangles;
        spec["link_coords"] = coords;
        spec["link_targets"] = targets;
        spec["link_target_tris"] = targetTriangles;
        spec["link_target_edges"] = targetEdges;
    }

    private static void AddCovers(Dictionary<string, object> spec, NavCoverNode[] covers, Vector3 shift)
    {
        var triangles = new int[covers.Length];
        var coords = new float[covers.Length * 6];
        var meta = new string[covers.Length];
        for (var i = 0; i < covers.Length; i++)
        {
            var cover = covers[i];
            triangles[i] = cover.Triangle;
            coords[i * 6] = cover.Ax;
            coords[i * 6 + 1] = cover.Ay;
            coords[i * 6 + 2] = cover.Az;
            coords[i * 6 + 3] = cover.Bx;
            coords[i * 6 + 4] = cover.By;
            coords[i * 6 + 5] = cover.Bz;
            var a = new Vector3(cover.Ax, cover.Ay, cover.Az) - shift;
            var b = new Vector3(cover.Bx, cover.By, cover.Bz) - shift;
            meta[i] = NavmeshBuilder.CoverMetaText(cover, a, b);
        }
        spec["cover_tris"] = triangles;
        spec["cover_coords"] = coords;
        spec["cover_meta"] = meta;
    }
}
