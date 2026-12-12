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
    public const int Version = 5;
    public const float LinkReach = NavWalkImport.LinkReach;
    public const uint BothLayers = NavProfile.AllTriangles | NavProfile.LargeAllowed;

    public readonly record struct Stats(int Regions, int DoorRegions, int Links, int SkippedTriangles, int SkippedLinks = 0);

    public static Node3D Build(IEnumerable<NavmeshData> meshes, float originX, float originY, out Stats stats, uint largeForbiddenClass = 0)
    {
        var root = new Node3D { Name = RootName };
        root.SetMeta(VersionMeta, Version);
        int regions = 0, doorRegions = 0, links = 0, skipped = 0, skippedLinks = 0;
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
                if (a < 0 || b < 0 || c < 0 || a >= verts.Length || b >= verts.Length || c >= verts.Length || a == b || b == c || a == c)
                {
                    skipped++;
                    continue;
                }
                var va = verts[a];
                var vb = verts[b];
                var vc = verts[c];
                if (!NavTriangleRules.HasValidArea(
                    (float)va.X, (float)va.Y, (float)va.Z,
                    (float)vb.X, (float)vb.Y, (float)vb.Z,
                    (float)vc.X, (float)vc.Y, (float)vc.Z))
                {
                    skipped++;
                    continue;
                }
                valid.Add(t);
            }
            var validSet = valid.ToHashSet();
            bool Restricted(int t) => largeForbiddenClass != 0 && mesh.TriangleClass is { } cls && t < cls.Length && (cls[t] & largeForbiddenClass) != 0;
            uint LayersOf(IEnumerable<int> triangles) => triangles.Any(Restricted) ? NavProfile.AllTriangles : BothLayers;
            NavTriangleCostKind CostOf(int t) => mesh.TriangleFlags is { } tf && t < tf.Length
                ? NavTriangleRules.ClassifyCost(tf[t])
                : NavTriangleCostKind.Standard;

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
            regions += EmitCostRegions(root, $"Nav_{Sanitize(mesh.FormKey)}", verts, mesh.Triangles, open, mesh.FormKey, BothLayers, CostOf);
            regions += EmitCostRegions(root, $"NavRestricted_{Sanitize(mesh.FormKey)}", verts, mesh.Triangles, restricted, mesh.FormKey, NavProfile.AllTriangles, CostOf);
            foreach (var (door, triangles) in byDoor)
            {
                Add(root, Region($"Door_{Sanitize(door)}", verts, mesh.Triangles, triangles, mesh.FormKey, door, LayersOf(triangles), NavTriangleRules.StandardTravelCost));
                doorRegions++;
            }

            int meshSkippedLinks = 0;
            foreach (var link in mesh.Links ?? Array.Empty<PlainNavLink>())
            {
                if (!validSet.Contains(link.Triangle)) continue;
                var start = Plain(link.Start, shift);
                var end = Plain(link.End, shift);
                var direction = NavLinkRules.Classify((float)start.Y, (float)end.Y);
                if (direction == NavLinkDirection.TooHighDrop)
                {
                    meshSkippedLinks++;
                    skippedLinks++;
                    continue;
                }
                var linkStart = direction == NavLinkDirection.OneWayReverseDropDown ? end : start;
                var linkEnd = direction == NavLinkDirection.OneWayReverseDropDown ? start : end;
                var node = LinkNode(linkStart, linkEnd, $"{link.Target}:{link.TargetTriangle}:{link.TargetEdge}", direction == NavLinkDirection.Bidirectional);
                node.NavigationLayers = LayersOf([link.Triangle]);
                Add(root, node);
                links++;
            }
            if (meshSkippedLinks > 0)
                GD.PushWarning($"[Nav] {mesh.FormKey}: skipped {meshSkippedLinks} excessive-drop or non-finite nav link(s).");
        }
        stats = new Stats(regions, doorRegions, links, skipped, skippedLinks);
        return root;
    }

    public static string? PluginsOf(Node root) => root.HasMeta(PluginsMeta) ? root.GetMeta(PluginsMeta).AsString() : null;

    public static int VersionOf(Node root) => root.HasMeta(VersionMeta) ? root.GetMeta(VersionMeta).AsInt32() : 1;

    public static PackedScene? Pack(Node3D root)
    {
        Own(root, root);
        var scene = new PackedScene();
        if (scene.Pack(root) == Error.Ok) return scene;
        scene.Dispose();
        return null;
    }

    private static int EmitCostRegions(
        Node3D root,
        string baseName,
        Vector3[] verts,
        int[] triangles,
        List<int> bucket,
        string navmeshKey,
        uint layers,
        Func<int, NavTriangleCostKind> costOf)
    {
        if (bucket.Count == 0) return 0;
        List<int>? standard = null;
        List<int>? preferred = null;
        List<int>? water = null;
        for (int i = 0; i < bucket.Count; i++)
        {
            int t = bucket[i];
            var kind = costOf(t);
            if (kind == NavTriangleCostKind.Preferred) (preferred ??= []).Add(t);
            else if (kind == NavTriangleCostKind.Water) (water ??= []).Add(t);
            else (standard ??= []).Add(t);
        }
        int added = 0;
        if (standard is { Count: > 0 })
        {
            Add(root, Region(baseName, verts, triangles, standard, navmeshKey, null, layers, NavTriangleRules.StandardTravelCost));
            added++;
        }
        if (preferred is { Count: > 0 })
        {
            Add(root, Region($"{baseName}_Preferred", verts, triangles, preferred, navmeshKey, null, layers, NavTriangleRules.PreferredTravelCost));
            added++;
        }
        if (water is { Count: > 0 })
        {
            Add(root, Region($"{baseName}_Water", verts, triangles, water, navmeshKey, null, layers, NavTriangleRules.WaterTravelCost));
            added++;
        }
        return added;
    }

    private static NavigationRegion3D Region(string name, Vector3[] verts, int[] triangles, IEnumerable<int> chosen, string navmeshKey, string? door, uint layers, float travelCost)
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
        var region = new NavigationRegion3D { Name = name, NavigationMesh = navigation, NavigationLayers = layers, TravelCost = travelCost };
        region.SetMeta(NavmeshMeta, navmeshKey);
        if (door != null) region.SetMeta(DoorMeta, door);
        return region;
    }

    private static NavigationLink3D LinkNode(Vector3 start, Vector3 end, string target, bool bidirectional)
    {
        var node = new NavigationLink3D { Name = "Link", Bidirectional = bidirectional, StartPosition = start, EndPosition = end };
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
