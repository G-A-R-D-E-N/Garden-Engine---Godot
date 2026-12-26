namespace OpenCommonwealth.Services.Navigation
{
using global::Godot;
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::System.Globalization;

public static class NavmeshBuilder
{
    public const string RootName = "Navmesh";
    public const string DoorMeta = "fo4_door_form_key";
    public const string NavmeshMeta = "fo4_navmesh_form_key";
    public const string LinkTargetMeta = "fo4_link_target";
    public const string CoverMeta = "fo4_cover";
    public const string CoverRootName = "CoverNodes";
    public const string VersionMeta = "fo4_nav_version";
    public const string PluginsMeta = "fo4_nav_plugins";
    public const string CellPluginsMeta = "fo4_nav_cell_plugins";
    public const int Version = 7;
    public const float LinkReach = NavWalkImport.LinkReach;
    public const uint BothLayers = NavProfile.AllTriangles | NavProfile.LargeAllowed;

    public readonly record struct Stats(int Regions, int DoorRegions, int Links, int SkippedTriangles, int SkippedLinks = 0);

    private sealed class MeshBuilderState
    {
        private readonly NavmeshData _mesh;
        private readonly uint _largeForbiddenClass;

        public MeshBuilderState(NavmeshData mesh, uint largeForbiddenClass)
        {
            _mesh = mesh;
            _largeForbiddenClass = largeForbiddenClass;
        }

        public int Regions { get; private set; }
        public int DoorRegions { get; private set; }
        public int Links { get; private set; }
        public int Skipped { get; private set; }
        public int SkippedLinks { get; private set; }

        public HashSet<int> ValidSet { get; private set; } = new();

        public void BuildInto(Node3D root, Vector3 shift)
        {
            var verts = ShiftedVerts(shift);
            var valid = ValidTriangles(verts.Length);
            ValidSet = valid.ToHashSet();
            var byDoor = GroupByDoor();
            AddGroundRegions(root, verts, valid, byDoor);
            AddDoorRegions(root, verts, byDoor);
            var (addedLinks, skippedLinks) = AddLinks(root, shift);
            Links += addedLinks;
            SkippedLinks += skippedLinks;
            AddCovers(root, shift, _mesh.CoverNodes);
        }

        private Vector3[] ShiftedVerts(Vector3 shift)
        {
            var verts = new Vector3[_mesh.Vertices.Length / 3];
            for (var i = 0; i < verts.Length; i++)
                verts[i] = new Vector3(_mesh.Vertices[i * 3], _mesh.Vertices[i * 3 + 1], _mesh.Vertices[i * 3 + 2]) - shift;
            return verts;
        }

        private List<int> ValidTriangles(int vertexCount)
        {
            var valid = new List<int>();
            for (var t = 0; t < _mesh.Triangles.Length / 3; t++)
            {
                if (IsValidTriangle(_mesh.Triangles, t, vertexCount)) valid.Add(t);
                else Skipped++;
            }
            return valid;
        }

        private static bool IsValidTriangle(int[] triangles, int t, int vertexCount)
        {
            var a = triangles[t * 3];
            var b = triangles[t * 3 + 1];
            var c = triangles[t * 3 + 2];
            bool inRange = a >= 0 && b >= 0 && c >= 0 && a < vertexCount && b < vertexCount && c < vertexCount;
            return inRange && a != b && b != c && a != c;
        }

        private Dictionary<string, SortedSet<int>> GroupByDoor()
        {
            var byDoor = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
            foreach (var door in _mesh.Doors)
            {
                if (!ValidSet.Contains(door.Triangle)) continue;
                if (!byDoor.TryGetValue(door.Door, out var set)) byDoor[door.Door] = set = new SortedSet<int>();
                set.Add(door.Triangle);
            }
            return byDoor;
        }

        private bool Restricted(int t) =>
            _largeForbiddenClass != 0 && _mesh.TriangleClass is { } cls && t < cls.Length && (cls[t] & _largeForbiddenClass) != 0;

        private uint LayersOf(IEnumerable<int> triangles) => triangles.Any(Restricted) ? NavProfile.AllTriangles : BothLayers;

        private void AddGroundRegions(Node3D root, Vector3[] verts, List<int> valid, Dictionary<string, SortedSet<int>> byDoor)
        {
            var doorTriangles = byDoor.Values.SelectMany(s => s).ToHashSet();
            var ground = valid.Where(t => !doorTriangles.Contains(t)).ToList();
            var restricted = ground.Where(Restricted).ToList();
            var open = restricted.Count == 0 ? ground : ground.Where(t => !Restricted(t)).ToList();
            NavTriangleCostKind CostOf(int t) => _mesh.TriangleFlags is { } tf && t < tf.Length
                ? NavTriangleRules.ClassifyCost(tf[t])
                : NavTriangleCostKind.Standard;
            float waterEnterCost = WaterEnterCostFor(_mesh.Triangles, open, restricted, CostOf);
            Regions += EmitCostRegions(root, $"Nav_{Sanitize(_mesh.FormKey)}", verts, _mesh.Triangles, open, _mesh.FormKey, BothLayers, CostOf, waterEnterCost);
            Regions += EmitCostRegions(root, $"NavRestricted_{Sanitize(_mesh.FormKey)}", verts, _mesh.Triangles, restricted, _mesh.FormKey, NavProfile.AllTriangles, CostOf, waterEnterCost);
        }

        private void AddDoorRegions(Node3D root, Vector3[] verts, Dictionary<string, SortedSet<int>> byDoor)
        {
            foreach (var (door, triangles) in byDoor)
            {
                Add(root, Region($"Door_{Sanitize(door)}", verts, _mesh.Triangles, triangles, _mesh.FormKey, door, LayersOf(triangles), NavTriangleRules.StandardTravelCost));
                DoorRegions++;
            }
        }

        private (int Added, int Skipped) AddLinks(Node3D root, Vector3 shift)
        {
            int count = 0, skipped = 0;
            foreach (var link in _mesh.Links ?? Array.Empty<PlainNavLink>())
            {
                if (!ValidSet.Contains(link.Triangle)) continue;
                var start = Plain(link.Start, shift);
                var end = Plain(link.End, shift);
                var direction = NavLinkRules.Classify((float)start.Y, (float)end.Y);
                if (direction == NavLinkDirection.TooHighDrop) { skipped++; continue; }
                var linkStart = direction == NavLinkDirection.OneWayReverseDropDown ? end : start;
                var linkEnd = direction == NavLinkDirection.OneWayReverseDropDown ? start : end;
                bool requiresJump = !NavLinkRules.CanTraverseLink((float)linkStart.Y, (float)linkEnd.Y, NavCapabilities.Robot)
                    && NavLinkRules.CanTraverseLink((float)linkStart.Y, (float)linkEnd.Y, NavCapabilities.Human);
                var node = LinkNode(linkStart, linkEnd, $"{link.Target}:{link.TargetTriangle}:{link.TargetEdge}", direction == NavLinkDirection.Bidirectional);
                var baseLayers = LayersOf([link.Triangle]);
                node.NavigationLayers = requiresJump
                    ? baseLayers | NavProfile.JumpAllowed
                    : NavTriangleRules.RegionLayers(NavTriangleCostKind.Standard, baseLayers);
                Add(root, node);
                count++;
            }
            if (skipped > 0)
                GD.PushWarning($"[Nav] {_mesh.FormKey} skipped {skipped} excessive-drop or non-finite nav link(s)");
            return (count, skipped);
        }

        private void AddCovers(Node3D root, Vector3 shift, NavCoverNode[]? covers)
        {
            if (covers is not { Length: > 0 }) return;
            if (root.GetNodeOrNull<Node3D>(CoverRootName) is not { } coverRoot)
            {
                coverRoot = new Node3D { Name = CoverRootName };
                Add(root, coverRoot);
            }
            foreach (var cover in covers)
            {
                if (!ValidSet.Contains(cover.Triangle)) continue;
                var a = new Vector3(cover.Ax, cover.Ay, cover.Az) - shift;
                var b = new Vector3(cover.Bx, cover.By, cover.Bz) - shift;
                var marker = new Marker3D { Name = "Cover", Position = (a + b) * 0.5f };
                marker.SetMeta(CoverMeta, CoverMetaText(cover, a, b));
                Add(coverRoot, marker);
            }
        }
    }

    // Godot charges EnterCost on every region boundary; omit it only when open and restricted water share an edge in one body.
    internal static float WaterEnterCostFor(int[] triangles, List<int> open, List<int> restricted, Func<int, NavTriangleCostKind> costOf) =>
        open.Count > 0 && restricted.Count > 0 && SharesWaterEdge(triangles, open, restricted, costOf)
            ? 0f
            : NavTriangleRules.EnterCostOf(NavTriangleCostKind.Water);

    private static bool SharesWaterEdge(int[] triangles, List<int> open, List<int> restricted, Func<int, NavTriangleCostKind> costOf)
    {
        HashSet<(int, int)>? restrictedEdges = null;
        for (int i = 0; i < restricted.Count; i++)
        {
            int t = restricted[i];
            if (costOf(t) != NavTriangleCostKind.Water) continue;
            restrictedEdges ??= [];
            AddEdges(restrictedEdges, triangles, t);
        }
        if (restrictedEdges is null) return false;
        for (int i = 0; i < open.Count; i++)
        {
            int t = open[i];
            if (costOf(t) != NavTriangleCostKind.Water) continue;
            if (HasEdge(restrictedEdges, triangles, t)) return true;
        }
        return false;

        static (int, int) Edge(int a, int b) => a < b ? (a, b) : (b, a);
        static void AddEdges(HashSet<(int, int)> set, int[] tris, int t)
        {
            int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
            set.Add(Edge(a, b));
            set.Add(Edge(b, c));
            set.Add(Edge(c, a));
        }
        static bool HasEdge(HashSet<(int, int)> set, int[] tris, int t)
        {
            int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
            return set.Contains(Edge(a, b)) || set.Contains(Edge(b, c)) || set.Contains(Edge(c, a));
        }
    }

    public static Node3D Build(IEnumerable<NavmeshData> meshes, float originX, float originY, out Stats stats, uint largeForbiddenClass = 0)
    {
        var root = new Node3D { Name = RootName };
        root.SetMeta(VersionMeta, Version);
        var shift = ShiftOf(originX, originY);
        int regions = 0, doorRegions = 0, links = 0, skipped = 0, skippedLinks = 0;
        foreach (var mesh in meshes)
        {
            var state = new MeshBuilderState(mesh, largeForbiddenClass);
            state.BuildInto(root, shift);
            regions += state.Regions;
            doorRegions += state.DoorRegions;
            links += state.Links;
            skipped += state.Skipped;
            skippedLinks += state.SkippedLinks;
        }
        stats = new Stats(regions, doorRegions, links, skipped, skippedLinks);
        return root;
    }

    internal static Vector3 ShiftOf(float originX, float originY) => new Vector3(originX, 0, -originY) * WorldScale.Fo4ToGodot;

    internal static string CoverMetaText(NavCoverNode cover, Vector3 a, Vector3 b) =>
        FormattableString.Invariant($"{cover.Navmesh}|{cover.Triangle}|{a.X:F3},{a.Y:F3},{a.Z:F3}|{b.X:F3},{b.Y:F3},{b.Z:F3}|{(int)cover.Flags}");

    private sealed record CachedCovers(int ChildCount, NavCoverNode[] Nodes);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, CachedCovers> CoverCache = new();
    private static readonly HashSet<Node> RegisteredCoverRoots = new();
    private static readonly NodePath CoverRootNodeName = new(CoverRootName);
    private static readonly NodePath NavRootNodeName = new(RootName);
    private static readonly StringName CoverMetaName = new(CoverMeta);
    private static StringName? _rootNameSn;
    private const ulong NegativeCoverLookupCooldownFrames = 120;
    private static ulong _sceneCoverLookupFrame = ulong.MaxValue;
    private static ulong _sceneCoverRootId;
    private static int _sceneCoverRootChildCount = -1;
    private static WeakReference<Node>? _sceneCoverRoot;

    public static void RegisterCoverRoot(Node? coverRoot)
    {
        if (coverRoot is null || !GodotObject.IsInstanceValid(coverRoot)) return;
        if (!RegisteredCoverRoots.Add(coverRoot)) return;
        coverRoot.TreeExiting += OnCoverRootExiting;
        void OnCoverRootExiting()
        {
            coverRoot.TreeExiting -= OnCoverRootExiting;
            RegisteredCoverRoots.Remove(coverRoot);
            _sceneCoverLookupFrame = ulong.MaxValue;
        }
    }

    public static Node? FindCoverRoot(Node? start)
    {
        for (var cur = start; cur is not null; cur = cur.GetParent())
        {
            if (cur.GetNodeOrNull<Node>(CoverRootNodeName) is { } direct) return direct;
            if (cur.GetNodeOrNull<Node>(NavRootNodeName)?.GetNodeOrNull<Node>(CoverRootNodeName) is { } underNavmesh) return underNavmesh;
        }
        return FindCoverRootIn(SceneRootOf(start));
    }

    private static Node? SceneRootOf(Node? start)
    {
        var root = start?.GetTree()?.Root;
        return root is not null && GodotObject.IsInstanceValid(root) ? root : null;
    }

    private static Node? FindCoverRootIn(Node? sceneRoot)
    {
        if (sceneRoot is null || !GodotObject.IsInstanceValid(sceneRoot)) return null;
        if (sceneRoot.GetNodeOrNull<Node>(CoverRootNodeName) is { } direct) return direct;
        foreach (var registered in RegisteredCoverRoots)
        {
            if (GodotObject.IsInstanceValid(registered) && registered.IsInsideTree() && sceneRoot.IsAncestorOf(registered))
                return registered;
        }
        ulong frame = Engine.GetProcessFrames();
        ulong rootId = sceneRoot.GetInstanceId();
        int rootChildCount = sceneRoot.GetChildCount();
        bool sameRoot = _sceneCoverRootId == rootId && _sceneCoverLookupFrame != ulong.MaxValue;
        if (sameRoot && (_sceneCoverLookupFrame == frame
            || (_sceneCoverRoot is null && _sceneCoverRootChildCount == rootChildCount && frame - _sceneCoverLookupFrame < NegativeCoverLookupCooldownFrames)))
        {
            if (_sceneCoverRoot is not null && _sceneCoverRoot.TryGetTarget(out var cached)
                && GodotObject.IsInstanceValid(cached) && cached.IsInsideTree())
                return cached;
            return null;
        }
        Node? found = FindCoverRootRecursive(sceneRoot);
        if (found is not null) RegisterCoverRoot(found);
        _sceneCoverLookupFrame = frame;
        _sceneCoverRootId = rootId;
        _sceneCoverRootChildCount = rootChildCount;
        _sceneCoverRoot = found is null ? null : new WeakReference<Node>(found);
        return found;
    }

    private static Node? FindCoverRootRecursive(Node node)
    {
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (child is CollisionShape3D or StaticBody3D or MeshInstance3D or MultiMeshInstance3D
                or Light3D or ReflectionProbe or AudioStreamPlayer3D or GpuParticles3D
                or OccluderInstance3D or Marker3D)
                continue;
            if (child is Node3D && child.Name == (_rootNameSn ??= new(RootName)) && child.GetNodeOrNull<Node>(CoverRootNodeName) is { } root)
                return root;
            if (FindCoverRootRecursive(child) is { } nested)
                return nested;
        }
        return null;
    }

    private static NavCoverNode[] CachedCoversOf(Node root)
    {
        int childCount = root.GetChildCount();
        if (CoverCache.TryGetValue(root, out var cached) && cached.ChildCount == childCount)
            return cached.Nodes;
        var parsed = new List<NavCoverNode>(childCount);
        for (int i = 0; i < childCount; i++)
        {
            if (root.GetChild(i) is not Marker3D marker || !marker.HasMeta(CoverMetaName)) continue;
            using var meta = marker.GetMeta(CoverMetaName);
            if (NavCoverMeta.Parse(meta.AsString()) is { } node) parsed.Add(node);
        }
        var array = parsed.Count == 0 ? Array.Empty<NavCoverNode>() : parsed.ToArray();
        CoverCache.AddOrUpdate(root, new CachedCovers(childCount, array));
        return array;
    }

    public static bool HasCoverNear(Node? start, float x, float z, float maxMeters = -1f)
    {
        if (FindCoverRoot(start) is not { } root) return false;
        var nodes = CachedCoversOf(root);
        if (nodes.Length == 0) return false;
        var origin = OriginOf(root);
        x -= origin.X;
        z -= origin.Z;
        float limit = NavCoverRules.EffectiveMaxSearchMeters(maxMeters);
        float limitSq = limit * limit;
        for (int i = 0; i < nodes.Length; i++)
        {
            var (mx, _, mz) = nodes[i].Midpoint;
            float dx = mx - x, dz = mz - z;
            if (dx * dx + dz * dz <= limitSq) return true;
        }
        return false;
    }

    public static List<NavCoverNode> CoversNear(Node? start, float x, float z, float maxMeters = -1f)
    {
        var covers = new List<NavCoverNode>();
        if (FindCoverRoot(start) is not { } root) return covers;
        var nodes = CachedCoversOf(root);
        var origin = OriginOf(root);
        x -= origin.X;
        z -= origin.Z;
        float limit = NavCoverRules.EffectiveMaxSearchMeters(maxMeters);
        float limitSq = limit * limit;
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            var (mx, _, mz) = node.Midpoint;
            float dx = mx - x, dz = mz - z;
            if (dx * dx + dz * dz <= limitSq) covers.Add(node with { Edge = node.Edge.Moved(origin.X, origin.Y, origin.Z) });
        }
        return covers;
    }

    // Constraint: cover metadata is stored cell-local; queries and results are global.
    private static (float X, float Y, float Z) OriginOf(Node root) => root is Node3D node && node.IsInsideTree()
        ? ((float)node.GlobalPosition.X, (float)node.GlobalPosition.Y, (float)node.GlobalPosition.Z) : default;

    public static string? PluginsOf(Node root) =>
        CellPluginStamp.SelectStamp(
            ManifestCellStamp.CurrentFormatVersion,
            root.HasMeta(CellPluginsMeta) ? root.GetMeta(CellPluginsMeta).AsString() : null,
            root.HasMeta(PluginsMeta) ? root.GetMeta(PluginsMeta).AsString() : null);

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
        Func<int, NavTriangleCostKind> costOf,
        float waterEnterCost)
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
            uint dryLayers = NavTriangleRules.RegionLayers(NavTriangleCostKind.Standard, layers);
            Add(root, Region(baseName, verts, triangles, standard, navmeshKey, null, dryLayers, NavTriangleRules.StandardTravelCost));
            added++;
        }
        if (preferred is { Count: > 0 })
        {
            uint dryLayers = NavTriangleRules.RegionLayers(NavTriangleCostKind.Preferred, layers);
            Add(root, Region($"{baseName}_Preferred", verts, triangles, preferred, navmeshKey, null, dryLayers, NavTriangleRules.PreferredTravelCost));
            added++;
        }
        if (water is { Count: > 0 })
        {
            uint waterLayers = NavTriangleRules.RegionLayers(NavTriangleCostKind.Water, layers);
            Add(root, Region($"{baseName}_Water", verts, triangles, water, navmeshKey, null, waterLayers, NavTriangleRules.WaterTravelCost, waterEnterCost));
            added++;
        }
        return added;
    }

    private static NavigationRegion3D Region(string name, Vector3[] verts, int[] triangles, IEnumerable<int> chosen, string navmeshKey, string? door, uint layers, float travelCost, float enterCost = 0f)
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
        var region = new NavigationRegion3D { Name = name, NavigationMesh = navigation, NavigationLayers = layers, TravelCost = travelCost, EnterCost = enterCost };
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

    internal static string Sanitize(string key) => new(key.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
}
}
