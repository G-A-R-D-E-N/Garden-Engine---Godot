namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Aabb = Godot.Aabb;
using Vector3 = Godot.Vector3;

public static class BuiltObjectSpawner
{
    public const string BuiltMeta = "fo4_built";
    public const string BuiltGroup = "built_objects";

    public static string NodeName(BuiltObject built) => "Built_" + built.Token[BuiltObjectLedger.TokenPrefix.Length..];

    public static PackedScene? SceneOf(string baseKey)
    {
        if (!PlayHost.TryParseFormKey(baseKey, out var key)) return null;
        if (!PlayHost.TryReadRecords(records =>
            {
                var env = records.Environment;
                return env.Winner(key) is { } record ? ModelPathResolver.PrimaryModelPath(env, record) : null;
            }, out var model, ex => GD.PushWarning($"BuiltObjectSpawner.SceneOf record read failed: {ex.Message}")) || string.IsNullOrWhiteSpace(model))
            return null;
        var path = CellTscnWriter.BakedTscnPath(model, AssetCachePaths.Root);
        return ResourceLoader.Exists(path) ? GD.Load<PackedScene>(path) : null;
    }

    public static Node3D? Instance(PackedScene scene) => scene.Instantiate() as Node3D;

    public static Node3D? Spawn(Node3D cell, BuiltObject built)
    {
        if (ContainerLedger.Current.IsTaken(built.Token)) return null;
        if (cell.HasNode(NodeName(built))) return cell.GetNode<Node3D>(NodeName(built));
        if (SceneOf(built.Base) is not { } scene || Instance(scene) is not { } node) return null;
        node.Name = NodeName(built);
        node.SetMeta("fo4_form_key", built.Token);
        node.SetMeta("fo4_base_form_key", built.Base);
        node.SetMeta("fo4_dynamic_ref", true);
        node.SetMeta(BuiltMeta, true);
        node.AddToGroup(BuiltGroup);
        if (!HasCollision(node)) node.AddChild(Body(node));
        cell.AddChild(node);
        node.Position = new Vector3((float)built.X, (float)built.Y, (float)built.Z);
        node.Rotation = new Vector3(0f, (float)built.Yaw, 0f);
        return node;
    }

    public static void Restore(Node root, bool rebuild = false)
    {
        if (root is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            Reconcile(cell, rebuild);
            return;
        }
        foreach (var child in root.GetChildren()) Restore(child, rebuild);
    }

    private static void Reconcile(Node3D cell, bool rebuild)
    {
        var live = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var child in cell.GetChildren())
            if (child.HasMeta(BuiltMeta) && child.GetMeta("fo4_form_key").AsString() is { Length: > 0 } token) live[token] = child;
        IReadOnlyCollection<string> kept = rebuild ? Array.Empty<string>() : live.Keys;
        var plan = BuiltObjectLedger.Current.Reconcile(cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), kept, ContainerLedger.Current.IsTaken);
        foreach (var token in rebuild ? live.Keys.ToArray() : plan.Free)
        {
            cell.RemoveChild(live[token]);
            live[token].QueueFree();
        }
        foreach (var built in plan.Spawn)
            if (Spawn(cell, built) is null) GD.PushWarning($"[Workshop] {built.Token}: its model is not converted; the built object is left out");
    }

    public static bool HasCollision(Node node)
    {
        if (node is CollisionObject3D) return true;
        foreach (var child in node.GetChildren())
            if (HasCollision(child)) return true;
        return false;
    }

    public static StaticBody3D Body(Node3D root)
    {
        var box = new Aabb();
        var first = true;
        Grow(root, Transform3D.Identity, ref box, ref first);
        var body = new StaticBody3D { Name = "BuiltBody" };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = box.Size }, Position = box.GetCenter() });
        return body;
    }

    private static void Grow(Node node, Transform3D to, ref Aabb box, ref bool first)
    {
        foreach (var child in node.GetChildren())
        {
            var local = child is Node3D spatial ? to * spatial.Transform : to;
            if (child is MeshInstance3D { Mesh: { } mesh })
            {
                var part = local * mesh.GetAabb();
                box = first ? part : box.Merge(part);
                first = false;
            }
            Grow(child, local, ref box, ref first);
        }
    }
}
}

namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;
using RadicleException = Radicle.Interop.RadicleException;
using RadicleRecord = Radicle.Interop.Record;

public static class WorkshopBenches
{
    public static readonly string[] PrimitiveKeywordEditorIds = { "WorkshopLinkedPrimitiveKeyword", "WorkshopLinkedPrimitive" };
    public static readonly string[] CenterKeywordEditorIds = { "WorkshopLinkCenter" };

    private const string FormKeyMeta = "fo4_form_key";
    private const string BaseKeyMeta = "fo4_base_form_key";

    private static readonly Dictionary<string, bool> Known = new(StringComparer.Ordinal);
    private static object? _sources;

    public static bool Is(Node3D node) =>
        PlayHost.TryReadRecords(_ => IsUnderLock(node), out var workshop, ex => GD.PushWarning($"WorkshopBenches.Is record read failed: {ex.Message}")) && workshop;

    private static bool IsUnderLock(Node3D node)
    {
        if (!node.HasMeta(BaseKeyMeta)) return false;
        var baseKey = node.GetMeta(BaseKeyMeta).AsString();
        try
        {
            if (!GameLoader.HasLoadOrder || UiRecordSources.Current() is not { } sources) return false;
            if (!ReferenceEquals(_sources, sources))
            {
                Known.Clear();
                _sources = sources;
            }
            if (Known.TryGetValue(baseKey, out var known)) return known;
            if (!GameLoader.TryParseKey(baseKey, out var key)) return false;
            return Known[baseKey] = WorkshopSession.IsWorkshopBench(sources.Records, RecordKey.Format(key));
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    public static Node3D? Nearest(SceneTree tree, Vector3 from)
    {
        Node3D? best = null;
        var bestDistance = double.MaxValue;
        foreach (var node in tree.GetNodesInGroup("containers"))
        {
            if (node is not Node3D bench || !GodotObject.IsInstanceValid(bench) || bench.IsQueuedForDeletion()) continue;
            var distance = bench.GlobalPosition.DistanceSquaredTo(from);
            if (distance < bestDistance && Is(bench))
            {
                best = bench;
                bestDistance = distance;
            }
        }
        return best;
    }

    public static bool InSameArea(SceneTree tree, Vector3 settler, Vector3? target = null) =>
        PlayHost.TryReadRecords(_ =>
        {
            foreach (var candidate in tree.GetNodesInGroup("containers"))
            {
                if (candidate is not Node3D bench || !GodotObject.IsInstanceValid(bench) || bench.IsQueuedForDeletion() || !IsUnderLock(bench)) continue;
                var contains = AreaUnderLock(bench);
                if (contains(settler) && (target is not { } point || contains(point))) return true;
            }
            return false;
        }, out var inArea, ex => GD.PushWarning($"WorkshopBenches.InSameArea record read failed: {ex.Message}")) && inArea;

    public static Func<Vector3, bool> AreaOf(Node3D bench)
    {
        return PlayHost.TryReadRecords(_ => AreaUnderLock(bench), out var area, ex => GD.PushWarning($"WorkshopBenches.AreaOf record read failed: {ex.Message}")) ? area : _ => false;
    }

    private static Func<Vector3, bool> AreaUnderLock(Node3D bench) => ReadArea(() => ResolveArea(bench));

    internal static Func<Vector3, bool> ReadArea(Func<Func<Vector3, bool>> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return _ => false;
        }
    }

    private static Func<Vector3, bool> ResolveArea(Node3D bench)
    {
        if (!PlayHost.TryParseFormKey(bench.GetMeta(FormKeyMeta, "").AsString(), out var refKey))
            return _ => false;
        return PlayHost.TryReadRecords<Func<Vector3, bool>>(records =>
        {
            if (records.Winner(refKey) is not { } placed) return _ => false;
            var tree = bench.GetTree();
            var shapes = LinkedKeys(records, placed, PrimitiveKeywordEditorIds);
            if (shapes.Count > 0)
            {
                var volumes = NodesOf(tree, "trigger_volumes", shapes).OfType<Area3D>().ToArray();
                return point => volumes.Any(volume => Contains(volume, point));
            }
            var centers = LinkedKeys(records, placed, CenterKeywordEditorIds);
            var center = centers.Count == 0 ? bench : NodesOf(tree, CellCompiler.EditorMarkerGroup, centers).FirstOrDefault();
            if (center is null) return _ => false;
            var radius = WorkshopArea.FallbackRadiusFo4Units * WorldScale.Fo4ToGodot;
            var origin = center.GlobalPosition;
            return point => WorkshopArea.InVolume(AreaShape.Sphere, radius, radius, radius, point.X - origin.X, point.Y - origin.Y, point.Z - origin.Z);
        }, out var area, ex => GD.PushWarning($"WorkshopBenches.ResolveArea record read failed: {ex.Message}")) ? area : _ => false;
    }

    public static IReadOnlyList<PlayerItems> StashOf(SceneTree tree, Func<Vector3, bool> area)
    {
        var stores = new List<PlayerItems>();
        foreach (var node in tree.GetNodesInGroup("containers"))
        {
            if (node is not Node3D container || !GodotObject.IsInstanceValid(container) || container.IsQueuedForDeletion() || !container.HasMeta(FormKeyMeta)) continue;
            if (ContainerLedger.Current.Find(container.GetMeta(FormKeyMeta).AsString()) is { } held && area(container.GlobalPosition) && !stores.Contains(held)) stores.Add(held);
        }
        return stores;
    }

    private static bool Contains(Area3D volume, Vector3 point)
    {
        if (!GodotObject.IsInstanceValid(volume) || !volume.IsInsideTree() || volume.GetNodeOrNull<CollisionShape3D>("Shape")?.Shape is not { } shape) return false;
        var local = volume.GlobalTransform.AffineInverse() * point;
        switch (shape)
        {
            case BoxShape3D box:
                return WorkshopArea.InVolume(AreaShape.Box, box.Size.X / 2, box.Size.Y / 2, box.Size.Z / 2, local.X, local.Y, local.Z);
            case SphereShape3D sphere:
                return WorkshopArea.InVolume(AreaShape.Sphere, sphere.Radius, sphere.Radius, sphere.Radius, local.X, local.Y, local.Z);
            case ConvexPolygonShape3D convex:
                var half = Vector3.Zero;
                foreach (var corner in convex.Points) half = new Vector3(Math.Max(half.X, Math.Abs(corner.X)), Math.Max(half.Y, Math.Abs(corner.Y)), Math.Max(half.Z, Math.Abs(corner.Z)));
                return WorkshopArea.InVolume(AreaShape.Ellipsoid, half.X, half.Y, half.Z, local.X, local.Y, local.Z);
            default:
                return false;
        }
    }

    private static List<string> LinkedKeys(RecordSource records, RadicleRecord placed, string[] keywordEditorIds)
    {
        var keywords = keywordEditorIds.Select(name => records.FindEditorId(name, "KYWD"))
            .OfType<RadicleRecord>().Select(record => records.Info(record).FormKey);
        return LinkedKeys(keywords, records.Environment.PlacedReference(placed).LinkedReferences);
    }

    internal static List<string> LinkedKeys(IEnumerable<Radicle.Interop.FormKey> keywords, IEnumerable<Radicle.Interop.LinkedReference> links)
    {
        var wanted = keywords.ToHashSet();
        return links.Where(link => link.Keyword is { } linked && wanted.Contains(linked))
            .Select(link => link.Reference?.ToString() ?? throw new InvalidOperationException("Workshop link has no target.")).ToList();
    }

    private static IEnumerable<Node3D> NodesOf(SceneTree tree, string group, List<string> formKeys)
    {
        if (formKeys.Count == 0) return Enumerable.Empty<Node3D>();
        return tree.GetNodesInGroup(group).OfType<Node3D>()
            .Where(node => GodotObject.IsInstanceValid(node) && node.HasMeta(FormKeyMeta) && formKeys.Contains(node.GetMeta(FormKeyMeta).AsString()));
    }
}
}

namespace OpenCommonwealth
{
using System;
using Godot;

public static class WorkshopFootprint
{
    public const float Margin = 0.05f;
    public const float MinSize = 0.05f;
    public const float SupportRise = 0.35f;
    public const float SupportDrop = 0.35f;

    public static Aabb Transformed(Transform3D transform, Aabb bounds)
    {
        var first = true;
        var result = new Aabb();
        for (var corner = 0; corner < 8; corner++)
        {
            var point = transform * bounds.GetEndpoint(corner);
            result = first ? new Aabb(point, Vector3.Zero) : result.Expand(point);
            first = false;
        }
        return result;
    }

    public static Aabb? Include(Aabb? measured, Transform3D transform, Aabb localBounds)
    {
        if (localBounds.Size == Vector3.Zero) return measured;
        var box = Transformed(transform, localBounds);
        return measured is { } known ? known.Merge(box) : box;
    }

    private static double BaseHeight((Vector3 Size, Vector3 Center) probe) => probe.Center.Y - probe.Size.Y * 0.5f - Margin;

    public static Vector3 GroundedOrigin(Vector3 surface, Basis basis, (Vector3 Size, Vector3 Center) probe) =>
        surface - Vector3.Up * (basis.Y.Y * BaseHeight(probe));

    public static Vector3? PlacementOrigin(Vector3 surface, Basis basis, (Vector3 Size, Vector3 Center)? probe, Func<Vector3, bool> area)
    {
        if (!area(surface)) return null;
        if (probe is not { } measured) return surface;
        var origin = GroundedOrigin(surface, basis, measured);
        return area(origin) ? origin : null;
    }

    public static Vector3[] SupportPoints((Vector3 Size, Vector3 Center) probe)
    {
        var x = probe.Size.X * 0.5f;
        var z = probe.Size.Z * 0.5f;
        var y = BaseHeight(probe);
        return
        [
            new Vector3(probe.Center.X, y, probe.Center.Z),
            new Vector3(probe.Center.X - x, y, probe.Center.Z - z),
            new Vector3(probe.Center.X + x, y, probe.Center.Z - z),
            new Vector3(probe.Center.X + x, y, probe.Center.Z + z),
            new Vector3(probe.Center.X - x, y, probe.Center.Z + z),
        ];
    }

    public static (Vector3 Size, Vector3 Center)? Probe(Aabb bounds)
    {
        if (bounds.Size.X <= 0f || bounds.Size.Z <= 0f || bounds.Size.Y < 0f) return null;
        var size = new Vector3(
            Mathf.Max(MinSize, bounds.Size.X - 2f * Margin),
            Mathf.Max(MinSize, bounds.Size.Y - 2f * Margin),
            Mathf.Max(MinSize, bounds.Size.Z - 2f * Margin));
        var center = new Vector3(
            bounds.Position.X + bounds.Size.X * 0.5f,
            bounds.Position.Y + Margin + size.Y * 0.5f,
            bounds.Position.Z + bounds.Size.Z * 0.5f);
        return (size, center);
    }
}
}

namespace OpenCommonwealth
{
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Workshop;
using Node = Godot.Node;
using RadicleException = Radicle.Interop.RadicleException;

public static class WorkshopObjectRecords
{
    public const string WorkObjectKeyword = "WorkshopWorkObject";

    public static CommandTarget? Of(ActivationTarget target)
    {
        if (target.RefKey.Length == 0 || !PlayHost.TryParseFormKey(target.BaseKey, out var baseKey)) return null;
        return PlayHost.TryReadRecords(records =>
        {
            var work = records.FindEditorId(WorkObjectKeyword, "KYWD") is { } keyword && records.Winner(baseKey) is { } record
                && records.Keywords(record).Contains(records.Info(keyword).FormKey);
            var bed = FurnitureInfo.Of(records, baseKey) is { Sleep: true };
            return WorkshopObjectFacts.Of(target.RefKey, work, bed, workshopItem: !work && !bed && IsWorkshopItem(records, target));
        }, out var result, ex => Godot.GD.PushWarning($"WorkshopObjectRecords.Of record read failed: {ex.Message}")) ? result : null;
    }

    private static bool IsWorkshopItem(RecordSource records, ActivationTarget target)
    {
        if (target.Groups.Contains("actors")) return false;
        if (target.Handle is Node node && node.HasMeta(BuiltObjectSpawner.BuiltMeta)) return true;
        try
        {
            if (!GameLoader.TryParseKey(target.RefKey, out var refKey) || records.Winner(refKey) is not { } placed) return false;
            var keyword = WorkshopKeyword.Resolve(records.Environment, _ => { });
            return records.Environment.PlacedReference(placed).LinkedReferences.Any(link => link.Keyword is { } linked && linked.Equals(keyword));
        }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException)
        {
            return false;
        }
    }
}
}
