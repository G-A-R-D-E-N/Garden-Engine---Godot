namespace OpenCommonwealth.Services.Navigation
{
using global::Godot;
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public static class NavmeshBuilder
{
    public const string RootName = "Navmesh";
    public const string DoorMeta = "fo4_door_form_key";
    public const string NavmeshMeta = "fo4_navmesh_form_key";
    public const string LinkTargetMeta = "fo4_link_target";
    public const string VersionMeta = "fo4_nav_version";
    public const string PluginsMeta = "fo4_nav_plugins";
    public const int Version = 4;
    public const float LinkReach = 0.3f;
    public const uint BothLayers = NavProfile.AllTriangles | NavProfile.LargeAllowed;

    public readonly record struct Stats(int Regions, int DoorRegions, int Links, int SkippedTriangles);

    public static Node3D Build(IEnumerable<NavmeshData> meshes, float originX, float originY, out Stats stats, uint largeForbiddenClass = 0)
    {
        var root = new Node3D { Name = RootName };
        root.SetMeta(VersionMeta, Version);
        int regions = 0, doorRegions = 0, links = 0, skipped = 0;
        var shift = new Vector3(originX, 0, -originY) * WorldScale.Fo4ToGodot;
        foreach (var mesh in meshes)
        {
            var verts = new Vector3[mesh.Vertices.Length / 3];
            for (var i = 0; i < verts.Length; i++)
                verts[i] = new Vector3(mesh.Vertices[i * 3], mesh.Vertices[i * 3 + 1], mesh.Vertices[i * 3 + 2]) - shift;

            var valid = new List<int>();
            for (var t = 0; t < mesh.Triangles.Length / 3; t++)
            {
                var a = mesh.Triangles[t * 3];
                var b = mesh.Triangles[t * 3 + 1];
                var c = mesh.Triangles[t * 3 + 2];
                if (a < 0 || b < 0 || c < 0 || a >= verts.Length || b >= verts.Length || c >= verts.Length || a == b || b == c || a == c) skipped++;
                else valid.Add(t);
            }
            var validSet = valid.ToHashSet();
            bool Restricted(int t) => largeForbiddenClass != 0 && mesh.TriangleClass is { } cls && t < cls.Length && (cls[t] & largeForbiddenClass) != 0;
            uint LayersOf(IEnumerable<int> triangles) => triangles.Any(Restricted) ? NavProfile.AllTriangles : BothLayers;

            var byDoor = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
            foreach (var door in mesh.Doors)
            {
                if (!validSet.Contains(door.Triangle)) continue;
                if (!byDoor.TryGetValue(door.Door, out var set)) byDoor[door.Door] = set = new SortedSet<int>();
                set.Add(door.Triangle);
            }
            var doorTriangles = byDoor.Values.SelectMany(s => s).ToHashSet();

            var ground = valid.Where(t => !doorTriangles.Contains(t)).ToList();
            var restricted = ground.Where(Restricted).ToList();
            var open = restricted.Count == 0 ? ground : ground.Where(t => !Restricted(t)).ToList();
            if (open.Count > 0)
            {
                Add(root, Region($"Nav_{Sanitize(mesh.FormKey)}", verts, mesh.Triangles, open, mesh.FormKey, null, BothLayers));
                regions++;
            }
            if (restricted.Count > 0)
            {
                Add(root, Region($"NavRestricted_{Sanitize(mesh.FormKey)}", verts, mesh.Triangles, restricted, mesh.FormKey, null, NavProfile.AllTriangles));
                regions++;
            }
            foreach (var (door, triangles) in byDoor)
            {
                Add(root, Region($"Door_{Sanitize(door)}", verts, mesh.Triangles, triangles, mesh.FormKey, door, LayersOf(triangles)));
                doorRegions++;
            }

            foreach (var link in mesh.Links ?? Array.Empty<PlainNavLink>())
            {
                if (!validSet.Contains(link.Triangle)) continue;
                var node = LinkNode(Plain(link.Start, shift), Plain(link.End, shift), $"{link.Target}:{link.TargetTriangle}:{link.TargetEdge}");
                node.NavigationLayers = LayersOf([link.Triangle]);
                Add(root, node);
                links++;
            }
        }
        stats = new Stats(regions, doorRegions, links, skipped);
        return root;
    }

    public static string? PluginsOf(Node root) => root.HasMeta(PluginsMeta) ? root.GetMeta(PluginsMeta).AsString() : null;

    public static int VersionOf(Node root) => root.HasMeta(VersionMeta) ? root.GetMeta(VersionMeta).AsInt32() : 1;

    public static PackedScene? Pack(Node3D root)
    {
        Own(root, root);
        var scene = new PackedScene();
        return scene.Pack(root) == Error.Ok ? scene : null;
    }

    private static NavigationRegion3D Region(string name, Vector3[] verts, int[] triangles, IEnumerable<int> chosen, string navmeshKey, string? door, uint layers)
    {
        var remap = new Dictionary<int, int>();
        var used = new List<Vector3>();
        var polygons = new List<int[]>();
        foreach (var t in chosen)
        {
            var polygon = new int[3];
            for (var k = 0; k < 3; k++)
            {
                var vertex = triangles[t * 3 + k];
                if (!remap.TryGetValue(vertex, out var index))
                {
                    index = used.Count;
                    remap[vertex] = index;
                    used.Add(verts[vertex]);
                }
                polygon[k] = index;
            }
            polygons.Add(polygon);
        }
        var navigation = new NavigationMesh { Vertices = used.ToArray() };
        foreach (var polygon in polygons) navigation.AddPolygon(polygon);
        var region = new NavigationRegion3D { Name = name, NavigationMesh = navigation, NavigationLayers = layers };
        region.SetMeta(NavmeshMeta, navmeshKey);
        if (door != null) region.SetMeta(DoorMeta, door);
        return region;
    }

    private static NavigationLink3D LinkNode(Vector3 start, Vector3 end, string target)
    {
        var node = new NavigationLink3D { Name = "Link", Bidirectional = true, StartPosition = start, EndPosition = end };
        node.SetMeta(LinkTargetMeta, target);
        return node;
    }

    private static Vector3 Plain(float[] metres, Vector3 shift) => new Vector3(metres[0], metres[1], metres[2]) - shift;

    private static void Add(Node parent, Node child) => parent.AddChild(child, true);

    private static void Own(Node root, Node node)
    {
        foreach (var child in node.GetChildren())
        {
            child.Owner = root;
            Own(root, child);
        }
    }

    private static string Sanitize(string key) => new(key.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
}
}

namespace OpenCommonwealth.Services.Navigation
{
using global::Godot;
using global::System;
using global::System.IO;
using RadicleEnvironment = global::Radicle.Interop.RadicleEnvironment;

public static class NavmeshCache
{
    public static readonly string Extension = $".nav{NavmeshBuilder.Version}.scn";

    public static void RemoveLegacy(string absPath)
    {
        if (!absPath.EndsWith(Extension, StringComparison.Ordinal)) return;
        var stem = Path.GetFileName(absPath[..^Extension.Length]);
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(absPath)!, stem + ".nav*.scn"))
            {
                var version = Path.GetFileName(file)[(stem.Length + 4)..^4];
                if (version.Length == 0 || int.TryParse(version, out var v) && v < NavmeshBuilder.Version) File.Delete(file);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string SidecarPath(string cellScenePath) =>
        cellScenePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) ? cellScenePath[..^5] + Extension : cellScenePath + Extension;

    public static bool SidecarCurrent(bool readable, string? recorded, string? current) => readable && !PluginStamp.Mismatch(recorded, current);

    public static bool TryReadPlugins(string resPath, out string? plugins)
    {
        plugins = null;
        try
        {
            if (ResourceLoader.Load<PackedScene>(resPath, null, ResourceLoader.CacheMode.Ignore)?.Instantiate<Node3D>() is not { } root) return false;
            try { plugins = NavmeshBuilder.PluginsOf(root); }
            finally { root.Free(); }
            return true;
        }
        catch (Exception) { return false; }
    }

    public static bool Bake(RadicleEnvironment radicle, string cellFormKey, float originX, float originY, string resPath, string absPath, Action<string>? log = null)
    {
        if (!GameLoader.TryParseKey(cellFormKey, out var key)) return false;
        RemoveLegacy(absPath);
        if (!LoadSession.TryRead(radicle, () => (Walk: RadicleNavWalk.Read(radicle, key), Large: RadicleNavWalk.LargeForbiddenClass(radicle)), out var got)) return false;
        var (read, largeForbidden) = got;

        foreach (var skipped in read.Skipped) log?.Invoke($"  navmesh skipped {skipped}");
        if (read.Skipped.Count > 0) return false;
        if (read.Meshes.Count == 0)
        {
            if (File.Exists(absPath)) File.Delete(absPath);
            return false;
        }
        return Save(read.Meshes, originX, originY, resPath, absPath, log, largeForbidden, RecordFingerprint.PluginsHashOrNull(radicle));
    }

    public static bool Save(System.Collections.Generic.IReadOnlyList<NavmeshData> meshes, float originX, float originY, string resPath, string absPath, Action<string>? log = null, uint largeForbiddenClass = 0, string? pluginsFingerprint = null)
    {
        var root = NavmeshBuilder.Build(meshes, originX, originY, out var stats, largeForbiddenClass);
        if (pluginsFingerprint != null) root.SetMeta(NavmeshBuilder.PluginsMeta, pluginsFingerprint);
        try
        {
            if (NavmeshBuilder.Pack(root) is not { } scene) { log?.Invoke("  navmesh: pack failed"); return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(absPath)!);
            TerrainService.SaveAtomic(scene, resPath, absPath);
            log?.Invoke($"  navmesh: {stats.Regions} regions, {stats.DoorRegions} door regions, {stats.Links} edge links, {stats.SkippedTriangles} bad triangles skipped");
            return true;
        }
        finally { root.Free(); }
    }
}
}
