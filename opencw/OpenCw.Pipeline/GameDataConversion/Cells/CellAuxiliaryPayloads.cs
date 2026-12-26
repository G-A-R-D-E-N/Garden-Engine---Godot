using System.Text.Json.Serialization;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Visibility;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion.Cells;

public static class NavmeshDefaults
{
    public const string RootName = "Navmesh";
    public const string CoverRootName = "CoverNodes";
    public const string VersionMeta = "fo4_nav_version";
    public const string PluginsMeta = "fo4_nav_plugins";
    public const string CellPluginsMeta = "fo4_nav_cell_plugins";
    public const string NavmeshMeta = "fo4_navmesh_form_key";
    public const string DoorMeta = "fo4_door_form_key";
    public const string LinkTargetMeta = "fo4_link_target";
    public const string CoverMeta = "fo4_cover";
    public const int Version = 7;
    public const uint LayersAll = 1;
    public const uint LayersBoth = 3;
    public const float CostStandard = 1.0f;
    public const float CostPreferred = 0.65f;
    public const float CostWater = 4.0f;
    public const float CostWaterCrossing = 5.0f;
    public const float MaxClimbMeters = 0.75f;
    public const float MaxDropMeters = 4.0f;
    public static readonly string Extension = $".nav{Version}.tscn";
}

public sealed class NavmeshMeshPayload
{
    [JsonPropertyName("form_key")] public string FormKey { get; init; } = ""; [JsonPropertyName("node_key")] public string NodeKey { get; init; } = "";
    [JsonPropertyName("vertices")] public float[] Vertices { get; init; } = []; [JsonPropertyName("triangles")] public int[] Triangles { get; init; } = [];
    [JsonPropertyName("triangle_class")] public int[]? TriangleClass { get; init; } [JsonPropertyName("triangle_flags")] public int[]? TriangleFlags { get; init; }
    [JsonPropertyName("door_tris")] public int[] DoorTriangles { get; init; } = []; [JsonPropertyName("door_ids")] public int[] DoorIds { get; init; } = [];
    [JsonPropertyName("door_names")] public string[] DoorNames { get; init; } = []; [JsonPropertyName("door_node_names")] public string[] DoorNodeNames { get; init; } = [];
    [JsonPropertyName("link_tris")] public int[]? LinkTriangles { get; init; } [JsonPropertyName("link_coords")] public float[]? LinkCoords { get; init; }
    [JsonPropertyName("link_targets")] public string[]? LinkTargets { get; init; } [JsonPropertyName("link_target_tris")] public int[]? LinkTargetTriangles { get; init; }
    [JsonPropertyName("link_target_edges")] public int[]? LinkTargetEdges { get; init; } [JsonPropertyName("cover_tris")] public int[]? CoverTriangles { get; init; }
    [JsonPropertyName("cover_coords")] public float[]? CoverCoords { get; init; } [JsonPropertyName("cover_meta")] public string[]? CoverMeta { get; init; }
}

public sealed class NavmeshTscnRequest
{
    [JsonPropertyName("root_name")] public string RootName { get; init; } = NavmeshDefaults.RootName; [JsonPropertyName("cover_root_name")] public string CoverRootName { get; init; } = NavmeshDefaults.CoverRootName;
    [JsonPropertyName("version_meta")] public string VersionMeta { get; init; } = NavmeshDefaults.VersionMeta; [JsonPropertyName("plugins_meta")] public string PluginsMeta { get; init; } = NavmeshDefaults.PluginsMeta;
    [JsonPropertyName("navmesh_meta")] public string NavmeshMeta { get; init; } = NavmeshDefaults.NavmeshMeta; [JsonPropertyName("door_meta")] public string DoorMeta { get; init; } = NavmeshDefaults.DoorMeta;
    [JsonPropertyName("link_target_meta")] public string LinkTargetMeta { get; init; } = NavmeshDefaults.LinkTargetMeta; [JsonPropertyName("cover_meta")] public string CoverMeta { get; init; } = NavmeshDefaults.CoverMeta;
    [JsonPropertyName("version")] public int Version { get; init; } = NavmeshDefaults.Version; [JsonPropertyName("layers_all")] public uint LayersAll { get; init; } = NavmeshDefaults.LayersAll;
    [JsonPropertyName("layers_both")] public uint LayersBoth { get; init; } = NavmeshDefaults.LayersBoth; [JsonPropertyName("flag_preferred")] public uint FlagPreferred { get; init; } = NavmeshTriangleFlags.Preferred;
    [JsonPropertyName("flag_water")] public uint FlagWater { get; init; } = NavmeshTriangleFlags.Water; [JsonPropertyName("cost_standard")] public float CostStandard { get; init; } = NavmeshDefaults.CostStandard;
    [JsonPropertyName("cost_preferred")] public float CostPreferred { get; init; } = NavmeshDefaults.CostPreferred; [JsonPropertyName("cost_water")] public float CostWater { get; init; } = NavmeshDefaults.CostWater;
    [JsonPropertyName("cost_water_crossing")] public float CostWaterCrossing { get; init; } = NavmeshDefaults.CostWaterCrossing;
    [JsonPropertyName("max_climb")] public float MaxClimb { get; init; } = NavmeshDefaults.MaxClimbMeters; [JsonPropertyName("max_drop")] public float MaxDrop { get; init; } = NavmeshDefaults.MaxDropMeters;
    [JsonPropertyName("origin_x")] public float OriginX { get; init; } [JsonPropertyName("origin_y")] public float OriginY { get; init; }
    [JsonPropertyName("scale")] public float Scale { get; init; } = WorldScale.Fo4ToGodot; [JsonPropertyName("large_forbidden_class")] public uint LargeForbiddenClass { get; init; }
    [JsonPropertyName("plugins")] public string? Plugins { get; init; } [JsonPropertyName("meshes")] public NavmeshMeshPayload[] Meshes { get; init; } = [];
}

public sealed class ExteriorStaticPlacement
{
    [JsonPropertyName("name")] public string Name { get; init; } = ""; [JsonPropertyName("parent")] public string Parent { get; init; } = ".";
    [JsonPropertyName("scene_path")] public string ScenePath { get; init; } = ""; [JsonPropertyName("transform")] public string Transform { get; init; } = CellBatchPayloadBuilder.IdentityTransform;
    [JsonPropertyName("visible")] public bool Visible { get; init; } = true; [JsonPropertyName("groups")] public string[]? Groups { get; init; }
    [JsonPropertyName("metadata")] public Dictionary<string, object?>? Metadata { get; init; }
}

public sealed class ExteriorStaticTscnRequest
{
    [JsonPropertyName("root_name")] public string RootName { get; init; } = "Cell"; [JsonPropertyName("cell_form_key")] public string CellFormKey { get; init; } = "";
    [JsonPropertyName("placements")] public ExteriorStaticPlacement[] Placements { get; init; } = [];
}

public sealed class ExteriorCellRefsRequest
{
    [JsonPropertyName("radicle_lib_path")] public string RadicleLibPath { get; init; } = ""; [JsonPropertyName("env_handle")] public long EnvHandle { get; init; }
    [JsonPropertyName("worldspace_plugin")] public string WorldspacePlugin { get; init; } = ""; [JsonPropertyName("worldspace_local_id")] public long WorldspaceLocalId { get; init; }
    [JsonPropertyName("grid_x")] public int GridX { get; init; } [JsonPropertyName("grid_y")] public int GridY { get; init; }
}

public sealed class GroundOcclusionRequest
{
    [JsonPropertyName("op")] public string Op { get; init; } = "ground_occlusion"; [JsonPropertyName("grid_x")] public int GridX { get; init; } [JsonPropertyName("grid_y")] public int GridY { get; init; }
    [JsonPropertyName("cell_i")] public long CellI { get; init; } [JsonPropertyName("cell_j")] public long CellJ { get; init; } [JsonPropertyName("quads")] public int Quads { get; init; } = GroundOcclusion.Quads;
    [JsonPropertyName("samples_per_quad")] public int SamplesPerQuad { get; init; } = GroundOcclusion.SamplesPerQuad; [JsonPropertyName("resolution")] public int Resolution { get; init; } = GroundOcclusion.Resolution;
    [JsonPropertyName("height_size")] public int HeightSize { get; init; } = GroundOcclusion.Quads + 2; [JsonPropertyName("quad_size")] public double QuadSize { get; init; }
    [JsonPropertyName("radius")] public double Radius { get; init; } = GroundOcclusion.Radius; [JsonPropertyName("max_threads")] public int MaxThreads { get; init; }
    [JsonPropertyName("heights")] public float[] Heights { get; init; } = []; [JsonPropertyName("occluder_corners")] public float[] OccluderCorners { get; init; } = [];
    [JsonPropertyName("occluder_flags")] public byte[]? OccluderFlags { get; init; } [JsonPropertyName("occluder_opacity")] public byte[]? OccluderOpacity { get; init; }
}

public sealed class VertexOcclusionShapePayload
{
    [JsonPropertyName("positions")] public float[] Positions { get; init; } = []; [JsonPropertyName("normals")] public float[] Normals { get; init; } = [];
    [JsonPropertyName("indices")] public int[] Indices { get; init; } = []; [JsonPropertyName("is_occluder")] public bool IsOccluder { get; init; }
    [JsonPropertyName("flags")] public int Flags { get; init; }
}

public sealed class VertexOcclusionRequest
{
    [JsonPropertyName("op")] public string Op { get; init; } = "vertex_occlusion"; [JsonPropertyName("bbox_min")] public float[] BboxMin { get; init; } = [];
    [JsonPropertyName("bbox_max")] public float[] BboxMax { get; init; } = []; [JsonPropertyName("output_rgba8")] public bool OutputRgba8 { get; init; } = true;
    [JsonPropertyName("rays")] public int Rays { get; init; } = Obscurance.DefaultRays; [JsonPropertyName("surface_area_splits")] public bool SurfaceAreaSplits { get; init; }
    [JsonPropertyName("parallel")] public bool Parallel { get; init; } = true; [JsonPropertyName("shapes")] public VertexOcclusionShapePayload[] Shapes { get; init; } = [];
}

public sealed class FarShadowTestsPayload
{
    [JsonPropertyName("uvs")] public float[] Uvs { get; init; } = []; [JsonPropertyName("alphas")] public float[] Alphas { get; init; } = [];
    [JsonPropertyName("tri_test")] public int[] TriTest { get; init; } = []; [JsonPropertyName("test_mask")] public int[] TestMask { get; init; } = [];
    [JsonPropertyName("test_channel")] public int[] TestChannel { get; init; } = []; [JsonPropertyName("test_threshold")] public float[] TestThreshold { get; init; } = [];
    [JsonPropertyName("test_dither")] public int[] TestDither { get; init; } = []; [JsonPropertyName("masks")] public string[] MasksBase64 { get; init; } = [];
    [JsonPropertyName("mask_size")] public int[] MaskSize { get; init; } = []; [JsonPropertyName("mask_channels")] public int[] MaskChannels { get; init; } = [];
}

public sealed class FarShadowRasterRequest
{
    [JsonPropertyName("positions")] public float[] Positions { get; init; } = []; [JsonPropertyName("mesh_triangle_counts")] public int[] MeshTriangleCounts { get; init; } = [];
    [JsonPropertyName("placement_meshes")] public int[] PlacementMeshes { get; init; } = []; [JsonPropertyName("matrices")] public float[] Matrices { get; init; } = [];
    [JsonPropertyName("min_cell_x")] public int MinCellX { get; init; } [JsonPropertyName("min_cell_y")] public int MinCellY { get; init; }
    [JsonPropertyName("max_cell_x")] public int MaxCellX { get; init; } [JsonPropertyName("max_cell_y")] public int MaxCellY { get; init; }
    [JsonPropertyName("cell_metres")] public double CellMetres { get; init; } [JsonPropertyName("texel_metres")] public double TexelMetres { get; init; }
    [JsonPropertyName("texels_per_cell")] public int TexelsPerCell { get; init; } [JsonPropertyName("sub_samples")] public int SubSamples { get; init; }
    [JsonPropertyName("spacing")] public double Spacing { get; init; } [JsonPropertyName("tests")] public FarShadowTestsPayload? Tests { get; init; }
}

public sealed record RoomLeakGeometry(float[] Corners, int[] TriangleSurfaces, LeakSurface[] Surfaces);

public sealed class RoomLeakBatchRequest
{
    [JsonPropertyName("op")] public string Op { get; init; } = "room_leaks"; [JsonPropertyName("room_boxes")] public float[] RoomBoxes { get; init; } = [];
    [JsonPropertyName("portal_boxes")] public float[] PortalBoxes { get; init; } = []; [JsonPropertyName("portal_gate_rooms")] public int[] PortalGateRooms { get; init; } = [];
    [JsonPropertyName("triangle_vertices")] public float[] TriangleVertices { get; init; } = []; [JsonPropertyName("triangle_surfaces")] public int[] TriangleSurfaces { get; init; } = [];
    [JsonPropertyName("surface_objects")] public int[] SurfaceObjects { get; init; } = []; [JsonPropertyName("surface_flags")] public int[] SurfaceFlags { get; init; } = [];
    [JsonPropertyName("object_room_offsets")] public int[] ObjectRoomOffsets { get; init; } = []; [JsonPropertyName("object_rooms")] public int[] ObjectRooms { get; init; } = [];
    [JsonPropertyName("spacing")] public float Spacing { get; init; } = 1.25f; [JsonPropertyName("sample_budget")] public int SampleBudget { get; init; } = 256;
    [JsonPropertyName("directions")] public int Directions { get; init; } = 256; [JsonPropertyName("shell_limit")] public int ShellLimit { get; init; } = 13;
    [JsonPropertyName("max_threads")] public int MaxThreads { get; init; } [JsonPropertyName("filter_inside")] public bool FilterInside { get; init; } = true;
}

public static class CellAuxiliaryPayloads
{
    private const int FlagFront = 1;
    private const int FlagBack = 2;
    private const int FlagBlocks = 4;

    public static string BuildNavmeshRequestJson(NavmeshTscnRequest request) => CellBakerJson.Serialize(request ?? throw new ArgumentNullException(nameof(request)));
    public static string BuildExteriorStaticRequestJson(ExteriorStaticTscnRequest request) => CellBakerJson.Serialize(request ?? throw new ArgumentNullException(nameof(request)));
    public static string BuildExteriorCellRefsRequestJson(ExteriorCellRefsRequest request) => CellBakerJson.Serialize(request ?? throw new ArgumentNullException(nameof(request)));
    public static string BuildGroundOcclusionRequestJson(GroundOcclusionRequest request) => CellBakerJson.Serialize(request ?? throw new ArgumentNullException(nameof(request)));
    public static string BuildVertexOcclusionRequestJson(VertexOcclusionRequest request) => CellBakerJson.Serialize(request ?? throw new ArgumentNullException(nameof(request)));
    public static string BuildFarShadowRequestJson(FarShadowRasterRequest request) => CellBakerJson.Serialize(request ?? throw new ArgumentNullException(nameof(request)));

    public static string BuildRoomLeaksRequestJson(
        RoomGraph graph,
        IReadOnlyList<int[]?> membership,
        RoomLeakGeometry geometry,
        RoomLeakBake config)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(membership);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(config);
        var (surfObjects, surfFlags) = PackSurfaces(geometry.Surfaces);
        var (objOffsets, objRooms) = PackMembership(membership);
        var payload = new RoomLeakBatchRequest
        {
            RoomBoxes = PackRooms(graph), PortalBoxes = PackPortals(graph), PortalGateRooms = PackGatePairs(graph),
            TriangleVertices = geometry.Corners, TriangleSurfaces = geometry.TriangleSurfaces,
            SurfaceObjects = surfObjects, SurfaceFlags = surfFlags, ObjectRoomOffsets = objOffsets, ObjectRooms = objRooms,
            Spacing = config.Spacing, SampleBudget = config.SampleBudget, Directions = config.Directions,
            ShellLimit = config.ShellLimit, MaxThreads = Math.Max(0, config.Threads),
        };
        return CellBakerJson.Serialize(payload);
    }

    public static byte[] DecodeAmbientOcclusionFlags(AmbientOcclusionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return string.IsNullOrEmpty(result.Flags) ? [] : Convert.FromBase64String(result.Flags);
    }

    public static void RemoveLegacyNavmeshSidecars(string absPath)
    {
        if (!absPath.EndsWith(NavmeshDefaults.Extension, StringComparison.Ordinal))
            return;
        string? dir = Path.GetDirectoryName(absPath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return;
        string stem = Path.GetFileName(absPath[..^NavmeshDefaults.Extension.Length]);
        foreach (string file in Directory.EnumerateFiles(dir, stem + ".nav*.tscn"))
        {
            string version = Path.GetFileName(file)[(stem.Length + 4)..^5];
            if (version.Length == 0 || (int.TryParse(version, out int v) && v < NavmeshDefaults.Version))
                File.Delete(file);
        }
        foreach (string file in Directory.EnumerateFiles(dir, stem + ".nav*.scn"))
        {
            string version = Path.GetFileName(file)[(stem.Length + 4)..^4];
            if (version.Length == 0 || (int.TryParse(version, out int v) && v <= NavmeshDefaults.Version))
                File.Delete(file);
        }
    }

    public static bool WriteNavmeshSidecar(string absPath, NavmeshTscnResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absPath);
        ArgumentNullException.ThrowIfNull(result);
        if (!result.Ok || string.IsNullOrEmpty(result.Tscn)) return false;
        RemoveLegacyNavmeshSidecars(absPath);
        return WriteTscnAtomic(absPath, result.Tscn);
    }

    public static bool WriteExteriorStaticScene(string absPath, ExteriorStaticTscnResult result)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absPath);
        ArgumentNullException.ThrowIfNull(result);
        return result.Ok && !string.IsNullOrEmpty(result.Tscn) && WriteTscnAtomic(absPath, result.Tscn);
    }

    private static bool WriteTscnAtomic(string absPath, string tscn)
    {
        string? dir = Path.GetDirectoryName(absPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        ProcessTemp.WriteThenMove(absPath, tmp => File.WriteAllText(tmp, tscn));
        return true;
    }

    public static string StampRoomLeaksInFile(string sceneAbsPath, LeakResult result, double elapsedSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneAbsPath);
        ArgumentNullException.ThrowIfNull(result);
        string text = File.ReadAllText(sceneAbsPath);
        string stamped = RoomLeakPrep.InsertLeakMetadata(text, result.Leaks);
        ProcessTemp.WriteThenMove(sceneAbsPath, tmp => File.WriteAllText(tmp, stamped));
        return RoomLeakPrep.FormatBakeSummary(result, elapsedSeconds);
    }

    private static float[] PackRooms(RoomGraph graph)
    {
        var data = new float[graph.Rooms.Count * 10];
        for (int i = 0; i < graph.Rooms.Count; i++)
            WriteBox(data, i * 10, graph.Rooms[i]);
        return data;
    }

    private static float[] PackPortals(RoomGraph graph)
    {
        var data = new float[graph.Portals.Count * 10];
        for (int i = 0; i < graph.Portals.Count; i++)
            WriteBox(data, i * 10, graph.Portals[i].Box);
        return data;
    }

    private static void WriteBox(float[] dst, int o, in OrientedBox b)
    {
        dst[o] = b.Centre.X; dst[o + 1] = b.Centre.Y; dst[o + 2] = b.Centre.Z;
        dst[o + 3] = b.Rotation.X; dst[o + 4] = b.Rotation.Y; dst[o + 5] = b.Rotation.Z; dst[o + 6] = b.Rotation.W;
        dst[o + 7] = b.Half.X; dst[o + 8] = b.Half.Y; dst[o + 9] = b.Half.Z;
    }

    private static int[] PackGatePairs(RoomGraph graph)
    {
        var pairs = new List<int>();
        for (int r = 0; r < graph.Rooms.Count; r++)
            AppendRoomGates(graph, r, pairs);
        return pairs.ToArray();
    }

    private static void AppendRoomGates(RoomGraph graph, int room, List<int> pairs)
    {
        foreach (int p in graph.PortalsOf(room))
        {
            if (graph.Portal(p).Link) continue;
            pairs.Add(room);
            pairs.Add(p);
        }
    }

    private static (int[] Objects, int[] Flags) PackSurfaces(LeakSurface[] surfaces)
    {
        var objects = new int[surfaces.Length]; var flags = new int[surfaces.Length];
        for (int i = 0; i < surfaces.Length; i++) { var s = surfaces[i]; objects[i] = s.Object; flags[i] = (s.Front ? FlagFront : 0) | (s.Back ? FlagBack : 0) | (s.Blocks ? FlagBlocks : 0); }
        return (objects, flags);
    }

    private static (int[] Offsets, int[] Rooms) PackMembership(IReadOnlyList<int[]?> membership)
    {
        var offsets = new int[membership.Count + 1]; var rooms = new List<int>();
        for (int i = 0; i < membership.Count; i++) { offsets[i] = rooms.Count; if (membership[i] is { } m) rooms.AddRange(m); }
        offsets[membership.Count] = rooms.Count;
        return (offsets, rooms.ToArray());
    }
}
