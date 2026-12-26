using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Trade;
using Point = System.Numerics.Vector3;

namespace OpenCommonwealth;

internal static class NavAuthoredRuntime
{
    private const string EmbeddedName = "EmbeddedNavmesh";
    private const string BaseMeta = "fo4_base_form_key";

    private sealed class Cell(Node3D nav, Vector3 shift, string space, IReadOnlyList<NavPrecutMesh> meshes)
    {
        public Node3D Nav { get; } = nav;
        public Vector3 Shift { get; } = shift;
        public string Space { get; } = space;
        public IReadOnlyList<NavPrecutMesh> Meshes { get; } = meshes;
        public Dictionary<NavigationRegion3D, (NavigationMesh Authored, int[] Removed)> Regions { get; } = [];
        public HashSet<NavigationLink3D> CutLinks { get; } = [];
    }

    private static readonly Dictionary<ulong, Cell> Cells = [];
    private static bool _queued;

    internal static void Attach(Node3D nav, string cellKey)
    {
        var navId = nav.GetInstanceId();
        Task.Run(() =>
        {
            if (PlayRecordAccess.TryReadActiveRecords(records => Read(records, cellKey), out var read,
                    ex => GD.PushWarning($"[Nav] {cellKey}: navmesh precuts not read: {ex.Message}")) && read.Meshes.Count > 0)
                Callable.From(() => Bind(navId, read.Shift, read.Space, read.Meshes)).CallDeferred();
        });
    }

    private static (Vector3 Shift, string Space, List<NavPrecutMesh> Meshes) Read(RecordSource records, string cellKey)
    {
        if (!GameLoader.TryParseKey(cellKey, out var cell)) return (Vector3.Zero, cellKey, []);
        var (originX, originY, space, meshes) = NavPrecutDoorway.Read(records, cell, message => GD.PushWarning(message));
        return (NavmeshBuilder.ShiftOf(originX, originY), space, meshes);
    }

    private static void Bind(ulong navId, Vector3 shift, string space, IReadOnlyList<NavPrecutMesh> meshes)
    {
        if (GodotObject.InstanceFromId(navId) is not Node3D nav) return;
        Cells[navId] = new Cell(nav, shift, space, meshes);
        QueueRefresh();
    }

    internal static void QueueRefresh()
    {
        if (_queued || Cells.Count == 0) return;
        _queued = true;
        Callable.From(Refresh).CallDeferred();
    }

    private static void Refresh()
    {
        _queued = false;
        foreach (var gone in Cells.Where(pair => !GodotObject.IsInstanceValid(pair.Value.Nav)).Select(pair => pair.Key).ToArray())
            Cells.Remove(gone);
        var known = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Present(string reference) => known.TryGetValue(reference, out var present)
            ? present
            : known[reference] = !ContainerLedger.Current.IsTaken(reference) && ActorEnableState.IsEnabled(reference);
        var blocked = new Dictionary<string, Point[][]>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in Cells.Values.SelectMany(cell => cell.Meshes))
            blocked[mesh.Navmesh] = NavPrecuts.Disabled(mesh, Present).Select(triangle => mesh.Triangle(triangle).ToArray()).ToArray();
        foreach (var space in Cells.Values.GroupBy(cell => cell.Space, StringComparer.OrdinalIgnoreCase))
        {
            var shared = space.SelectMany(cell => cell.Meshes).SelectMany(mesh => blocked[mesh.Navmesh]).ToArray();
            foreach (var cell in space) Apply(cell, blocked, shared);
        }
    }

    private static void Apply(Cell cell, Dictionary<string, Point[][]> blocked, Point[][] shared)
    {
        var changed = new List<Vector3>();
        foreach (var child in cell.Nav.GetChildren())
        {
            if (child is NavigationRegion3D region && region.HasMeta(NavmeshBuilder.NavmeshMeta))
            {
                using var meta = region.GetMeta(NavmeshBuilder.NavmeshMeta);
                CutRegion(cell, region, blocked.GetValueOrDefault(meta.AsString()) ?? [], changed);
            }
            else if (child is NavigationLink3D link) CutLink(cell, link, shared, changed);
        }
        MarkChanged(cell.Nav, changed);
    }

    private static void CutRegion(Cell cell, NavigationRegion3D region, Point[][] blocked, List<Vector3> changed)
    {
        var cutBefore = cell.Regions.TryGetValue(region, out var held);
        if (!cutBefore && (blocked.Length == 0 || region.NavigationMesh is null)) return;
        var authored = cutBefore ? held.Authored : region.NavigationMesh;
        var vertices = authored.GetVertices();
        var removed = new List<int>();
        for (var i = 0; i < authored.GetPolygonCount(); i++)
        {
            var polygon = authored.GetPolygon(i);
            Point Corner(int corner) => World(cell, region.Transform * vertices[polygon[corner]]);
            if (polygon.Length == 3 && blocked.Any(triangle => NavPrecuts.SameTriangle(triangle, Corner(0), Corner(1), Corner(2))))
                removed.Add(i);
        }
        if (cutBefore ? removed.SequenceEqual(held.Removed) : removed.Count == 0) return;
        var mesh = authored;
        if (removed.Count > 0)
        {
            mesh = (NavigationMesh)authored.Duplicate();
            mesh.ClearPolygons();
            for (var i = 0; i < authored.GetPolygonCount(); i++)
                if (!removed.Contains(i)) mesh.AddPolygon(authored.GetPolygon(i));
        }
        cell.Regions[region] = (authored, removed.ToArray());
        region.NavigationMesh = mesh;
        changed.AddRange(vertices.Select(vertex => region.Transform * vertex));
    }

    private static void CutLink(Cell cell, NavigationLink3D link, Point[][] shared, List<Vector3> changed)
    {
        var from = link.Transform * link.StartPosition;
        var to = link.Transform * link.EndPosition;
        var start = World(cell, from);
        var end = World(cell, to);
        var cut = shared.Any(triangle => NavPrecuts.Covers(triangle, start) || NavPrecuts.Covers(triangle, end));
        if (cut && link.Enabled)
        {
            link.Enabled = false;
            cell.CutLinks.Add(link);
        }
        else if (!cut && cell.CutLinks.Remove(link)) link.Enabled = true;
        else return;
        changed.Add(from);
        changed.Add(to);
    }

    private static Point World(Cell cell, Vector3 local)
    {
        var world = local + cell.Shift;
        return new Point((float)world.X, (float)world.Y, (float)world.Z);
    }

    private static void MarkChanged(Node3D nav, List<Vector3> local)
    {
        if (local.Count == 0 || !nav.IsInsideTree()) return;
        var points = local.Select(point => nav.GlobalTransform * point).ToArray();
        var lift = NavLinkRules.MaxBidirectionalStepMeters;
        NavMapState.MarkTopologyChanged(nav.GetWorld3D().NavigationMap, new NavAabb(
            points.Min(point => (float)point.X), points.Min(point => (float)point.Y) - lift, points.Min(point => (float)point.Z),
            points.Max(point => (float)point.X), points.Max(point => (float)point.Y) + lift, points.Max(point => (float)point.Z)));
    }

    internal static bool IsEmbedded(Node node) => node.GetNodeOrNull<Node3D>(EmbeddedName) is not null;

    internal static bool TryEmbed(Node3D node)
    {
        if (IsEmbedded(node))
        {
            SetEmbeddedActive(node, true);
            return true;
        }
        if (!node.HasMeta(BaseMeta) || !GameLoader.TryParseKey(node.GetMeta(BaseMeta).AsString(), out var baseForm)) return false;
        if (!PlayRecordAccess.TryReadActiveRecords(records => NavPrecutDoorway.ReadEmbedded(records, baseForm), out var mesh,
                ex => GD.PushWarning($"[Nav] {baseForm}: embedded navmesh not read: {ex.Message}")) || mesh is null)
            return false;
        var root = NavmeshBuilder.Build([mesh], 0f, 0f, out _);
        root.Name = EmbeddedName;
        node.AddChild(root);
        return true;
    }

    internal static void SetEmbeddedActive(Node node, bool active)
    {
        if (node.GetNodeOrNull<Node3D>(EmbeddedName) is not { } embedded) return;
        var toggled = embedded.GetChildren().OfType<NavigationRegion3D>().Where(region => region.Enabled != active).ToArray();
        foreach (var region in toggled) region.Enabled = active;
        MarkChanged(embedded, toggled.SelectMany(Floor).ToList());
    }

    internal static void PublishEmbedded(Node node)
    {
        if (node.GetNodeOrNull<Node3D>(EmbeddedName) is { } embedded)
            MarkChanged(embedded, embedded.GetChildren().OfType<NavigationRegion3D>().SelectMany(Floor).ToList());
    }

    private static IEnumerable<Vector3> Floor(NavigationRegion3D region) =>
        region.NavigationMesh.GetVertices().Select(vertex => region.Transform * vertex);
}
