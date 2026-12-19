namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;
using Aabb = Godot.Aabb;
using Vector3 = Godot.Vector3;

public static class BuiltObjectSpawner
{
    public const string BuiltMeta = "fo4_built";
    public const string WireGroup = WorkshopPowerWireRenderer.WireGroup;

    private static bool _powerHooked;
    private static readonly Dictionary<string, Node3D> PowerNodes = new(StringComparer.Ordinal);
    private static readonly HashSet<Node3D> _indexedRoots = [];
    private static int _factsTimedSession = int.MinValue;

    private static void HookPower()
    {
        if (_powerHooked) return;
        _powerHooked = true;
        WorkshopPowerGrid.Current.Changed += ApplyPowerMeta;
    }

    private static void ApplyPowerMeta()
    {
        var grid = WorkshopPowerGrid.Current;
        PrunePowerNodes();
        foreach (var node in grid.Nodes)
            if (PowerNodes.TryGetValue(node.Token, out var target) && GodotObject.IsInstanceValid(target))
                target.SetMeta("fo4_powered", grid.IsPowered(node.Token));
        DrawWires(grid);
    }

    public static WorkshopWireLook WireLook => WorkshopPowerWireRenderer.WireLook;

    public static void SetWireLook(WorkshopWireLook look) =>
        WorkshopPowerWireRenderer.SetWireLook(look, PowerNodes);

    internal static int DrawWires(WorkshopPowerGrid grid) =>
        WorkshopPowerWireRenderer.DrawWires(grid, PowerNodes);

    private static void PrunePowerNodes()
    {
        var dead = PowerNodes.Where(pair => !GodotObject.IsInstanceValid(pair.Value)).Select(pair => pair.Key).ToList();
        foreach (var token in dead) PowerNodes.Remove(token);
    }

    private static void TrackRoot(Node root)
    {
        HookPower();
        if (root is Node3D spatial && _indexedRoots.Add(spatial)) IndexPowerNodes(root);
    }

    private static void IndexPowerNodes(Node node)
    {
        if (node is Node3D spatial) IndexPowerNode(spatial);
        foreach (var child in node.GetChildren()) IndexPowerNodes(child);
    }

    private static void IndexPowerNode(Node3D node)
    {
        if (!node.HasMeta("fo4_form_key")) return;
        PowerNodes[node.GetMeta("fo4_form_key").AsString()] = node;
    }

    public static string BuiltNodeName(BuiltObject built) => "Built_" + built.Token[BuiltObjectLedger.TokenPrefix.Length..];

    public static PackedScene? SceneOf(string baseKey)
    {
        if (!PlayRecordAccess.TryParseFormKey(baseKey, out var key)) return null;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var env = records.Environment;
                return env.Winner(key) is { } record ? ModelPathResolver.PrimaryModelPath(env, record) : null;
            }, out var model, ex => GD.PushWarning($"BuiltObjectSpawner.SceneOf record read failed: {ex.Message}")) || string.IsNullOrWhiteSpace(model))
            return null;
        var path = PlacedModels.BakedTscnPath(model, AssetCachePaths.Root);
        return ResourceLoader.Exists(path) ? GD.Load<PackedScene>(path) : null;
    }

    public static Node3D? InstantiateBuilt(PackedScene scene) => scene.Instantiate() as Node3D;

    public static Node3D? SpawnBuiltObject(Node3D cell, BuiltObject built)
    {
        TrackRoot(cell);
        if (ContainerLedger.Current.IsTaken(built.Token)) return null;
        if (cell.HasNode(BuiltNodeName(built)))
        {
            var existing = cell.GetNode<Node3D>(BuiltNodeName(built));
            var ledgerLocal = new Vector3((float)built.X, (float)built.Y, (float)built.Z);
            if (GodotObject.IsInstanceValid(existing) && existing.Position.DistanceSquaredTo(ledgerLocal) > 1e-8)
            {
                existing.Position = ledgerLocal;
                existing.Rotation = new Vector3(0f, (float)built.Yaw, 0f);
                NavService.NotifyObjectMoved(existing, built.Token, built.Cell);
            }
            return existing;
        }
        using var scene = SceneOf(built.Base);
        if (scene is null || InstantiateBuilt(scene) is not { } node) return null;
        node.Name = BuiltNodeName(built);
        node.SetMeta("fo4_form_key", built.Token);
        node.SetMeta("fo4_base_form_key", built.Base);
        node.SetMeta("fo4_dynamic_ref", true);
        node.SetMeta(BuiltMeta, true);
        node.AddToGroup(BuiltObjectGroups.BuiltGroup);
        if (!HasCollision(node)) node.AddChild(Body(node));
        cell.AddChild(node);
        node.Position = new Vector3((float)built.X, (float)built.Y, (float)built.Z);
        node.Rotation = new Vector3(0f, (float)built.Yaw, 0f);
        IndexPowerNode(node);
        RegisterPower(node, built);
        string placedCellKey = !string.IsNullOrWhiteSpace(built.Cell) ? built.Cell : cell.HasMeta(CellCompiler.CellFormKeyMetadata) ? cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() : string.Empty;
        NotifyNavPlaced(node, built.Token, placedCellKey);
        return node;
    }

    private static void RegisterPower(Node3D node, BuiltObject built)
    {
        if (!TryFacts(built, out var found) || !PlayScriptObjects.Scanned || found.Facts.Kind == PowerNodeKind.None) return;
        var (facts, name) = found;
        PowerNodes[built.Token] = node;
        WorkshopPowerGrid.Current.Register(NewState(built, facts));
        node.SetMeta("fo4_powered", WorkshopPowerGrid.Current.IsPowered(built.Token));
        if (facts.Kind == PowerNodeKind.Switch && !BlocksActivation(built.Base)) MakeUsable(node, name);
    }

    // The power counter carries the switch keyword but blocks activation.
    private static bool BlocksActivation(string baseKey) =>
        !PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"BuiltObjectSpawner.BlocksActivation record read failed: {ex.Message}") };
                return reader.FormLinks(baseKey, "KWDA").Any(k => reader.EditorId(k) is null or "BlockPlayerActivation") || reader.FailureCount > 0;
            },
            out bool blocked, ex => GD.PushWarning($"BuiltObjectSpawner.BlocksActivation record read failed: {ex.Message}")) || blocked;

    // Constraint: the aim picker ignores an activator that has no name and no activate text.
    private static void MakeUsable(Node3D node, string? name)
    {
        node.AddToGroup("activators");
        node.SetMeta("fo4_base_type", ActivationTexts.BaseType);
        if (!string.IsNullOrWhiteSpace(name)) node.SetMeta("fo4_base_name", name);
    }

    private static bool TryFacts(BuiltObject built, out (PowerNodeFacts Facts, string? Name) found)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var read = PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"BuiltObjectSpawner.RegisterPower record read failed: {ex.Message}") };
                return (WorkshopPowerFacts.Of(reader, built.Base), reader.Name(built.Base));
            },
            out found, ex => GD.PushWarning($"BuiltObjectSpawner.RegisterPower record read failed: {ex.Message}"));
        if (_factsTimedSession == PlayRecordAccess.RecordSessionId) return read;
        _factsTimedSession = PlayRecordAccess.RecordSessionId;
        GD.Print($"[Workshop] first power facts lookup this record session: {clock.Elapsed.TotalMilliseconds:0.0} ms ({built.Base})");
        return read;
    }

    private static PowerNodeState NewState(BuiltObject built, PowerNodeFacts facts) =>
        new(built.Token, facts.Kind, facts.Supply, facts.Demand, built.X, built.Y, built.Z,
            CounterTarget: facts.CounterTarget, Connectable: facts.Connectable, RadiationRadius: facts.RadiationRadius);

    internal static void NotifyNavPlaced(Node3D node, string token, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || string.IsNullOrWhiteSpace(cellKey)) return;
        bool structural = NavObstacleBinder.MeasureWorldBounds(node) is { } bounds && NavGeometryHarvest.IsStructuralBuild(bounds);
        NavService.NotifyObjectPlaced(node, token, cellKey, structural);
    }

    internal static void NotifyNavRemoved(Node3D node, string token, string cellKey)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(cellKey)) return;
        if (NavObstacleBinder.MeasureWorldBounds(node) is not { } bounds) return;
        bool structural = NavGeometryHarvest.IsStructuralBuild(bounds);
        NavService.NotifyObjectRemoved(node, token, cellKey, bounds, structural);
    }

    internal static void NotifyNavScrapped(Node3D node, string token, string cellKey, bool isBuilt)
    {
        if (!GodotObject.IsInstanceValid(node) || string.IsNullOrWhiteSpace(cellKey)) return;
        if (NavObstacleBinder.MeasureWorldBounds(node) is not { } bounds) return;
        if (isBuilt)
        {
            NavService.NotifyObjectRemoved(node, token, cellKey, bounds, NavGeometryHarvest.IsStructuralBuild(bounds));
            return;
        }
        NavService.NotifyStaticScrapped(node, token, cellKey, bounds);
    }

    public static void RestoreBuilt(Node root, bool rebuild = false)
    {
        if (root is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            Reconcile(cell, rebuild);
            return;
        }
        foreach (var child in root.GetChildren()) RestoreBuilt(child, rebuild);
    }

    private static void Reconcile(Node3D cell, bool rebuild)
    {
        var live = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var child in cell.GetChildren())
            if (child.HasMeta(BuiltMeta) && child.GetMeta("fo4_form_key").AsString() is { Length: > 0 } token) live[token] = child;
        IReadOnlyCollection<string> kept = rebuild ? Array.Empty<string>() : live.Keys;
        var cellKey = cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        var plan = BuiltObjectLedger.Current.Reconcile(cellKey, kept, ContainerLedger.Current.IsTaken);
        foreach (var token in rebuild ? live.Keys.ToArray() : plan.Free)
        {
            if (live[token] is Node3D gone)
            {
                var goneBounds = NavObstacleBinder.MeasureWorldBounds(gone);
                string goneCellKey = string.IsNullOrWhiteSpace(cellKey) ? cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() : cellKey;
                bool structural = goneBounds is { } measured && NavGeometryHarvest.IsStructuralBuild(measured);
                if (goneBounds is { } boundsWithStructural) NavService.NotifyObjectRemoved(gone, token, goneCellKey, boundsWithStructural, structural);
                else NavService.NotifyObjectRemoved(gone, token, goneCellKey, default);
            }
            cell.RemoveChild(live[token]);
            live[token].QueueFree();
        }
        foreach (var built in plan.Spawn)
            if (SpawnBuiltObject(cell, built) is null) GD.PushWarning($"[Workshop] {built.Token}: its model is not converted; the built object is left out");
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

public static class WorkshopBenches
{
    public static readonly string[] PrimitiveKeywordEditorIds = { "WorkshopLinkedPrimitiveKeyword", "WorkshopLinkedPrimitive" };
    public static readonly string[] CenterKeywordEditorIds = { "WorkshopLinkCenter" };

    private const string BenchFormKeyMeta = "fo4_form_key";
    private const string BenchBaseKeyMeta = "fo4_base_form_key";

    private static readonly Dictionary<string, bool> BenchKnownCache = new(StringComparer.Ordinal);
    private static object? _sources;

    public static bool Is(Node3D node) =>
        PlayRecordAccess.TryReadRecords(_ => IsUnderLock(node), out var workshop, ex => GD.PushWarning($"WorkshopBenches.Is record read failed: {ex.Message}")) && workshop;

    private static bool IsUnderLock(Node3D node)
    {
        if (!node.HasMeta(BenchBaseKeyMeta)) return false;
        var baseKey = node.GetMeta(BenchBaseKeyMeta).AsString();
        try
        {
            if (!GameLoader.HasLoadOrder || UiRecordSources.Current() is not { } sources) return false;
            if (!ReferenceEquals(_sources, sources))
            {
                BenchKnownCache.Clear();
                _sources = sources;
            }
            if (BenchKnownCache.TryGetValue(baseKey, out var known)) return known;
            if (!GameLoader.TryParseKey(baseKey, out var key)) return false;
            return BenchKnownCache[baseKey] = WorkshopSession.IsWorkshopBench(sources.Records, RecordKey.Format(key));
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    public static Node3D? NearestBench(SceneTree tree, Vector3 from)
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
        PlayRecordAccess.TryReadRecords(_ =>
        {
            foreach (var candidate in tree.GetNodesInGroup("containers"))
            {
                if (candidate is not Node3D bench || !GodotObject.IsInstanceValid(bench) || bench.IsQueuedForDeletion() || !IsUnderLock(bench)) continue;
                var contains = AreaUnderLock(bench);
                if (contains(settler) && (target is not { } point || contains(point))) return true;
            }
            return false;
        }, out var inArea, ex => GD.PushWarning($"WorkshopBenches.InSameArea record read failed: {ex.Message}")) && inArea;

    public static Func<Vector3, bool> AreaOf(Node3D bench) => AreaOrNull(bench) ?? (_ => false);

    public static Func<Vector3, bool>? AreaOrNull(Node3D bench) =>
        PlayRecordAccess.TryReadRecords(_ => AreaUnderLockOrNull(bench), out var area, ex => GD.PushWarning($"WorkshopBenches.AreaOrNull record read failed: {ex.Message}")) ? area : null;

    private static Func<Vector3, bool> AreaUnderLock(Node3D bench) => ReadArea(() => ResolveArea(bench) ?? (_ => false));

    private static Func<Vector3, bool>? AreaUnderLockOrNull(Node3D bench) => ReadAreaOrNull(() => ResolveArea(bench));

    private static Func<Vector3, bool>? ReadAreaOrNull(Func<Func<Vector3, bool>?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            WarnAreaRead(ex);
            return null;
        }
    }

    internal static Func<Vector3, bool> ReadArea(Func<Func<Vector3, bool>> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException)
        {
            WarnAreaRead(ex);
            return _ => false;
        }
    }

    private static void WarnAreaRead(Exception ex)
    {
        if (_areaReadWarnings++ < 3)
            GD.PushWarning($"[Workshop] workshop area read failed: {ex.Message}");
    }

    private static Func<Vector3, bool>? ResolveArea(Node3D bench)
    {
        if (!PlayRecordAccess.TryParseFormKey(bench.GetMeta(BenchFormKeyMeta, "").AsString(), out var refKey))
            return null;
        return PlayRecordAccess.TryReadRecords<Func<Vector3, bool>?>(records =>
        {
            if (records.Winner(refKey) is not { } placed) return null;
            var tree = bench.GetTree();
            var shapes = LinkedKeys(records, placed, PrimitiveKeywordEditorIds);
            if (shapes.Count > 0)
            {
                var volumes = NodesOf(tree, "trigger_volumes", shapes).OfType<Area3D>().ToArray();
                return point => volumes.Any(volume => InsideVolume(volume, point));
            }
            var centers = LinkedKeys(records, placed, CenterKeywordEditorIds);
            var center = centers.Count == 0 ? bench : NodesOf(tree, CellCompiler.EditorMarkerGroup, centers).FirstOrDefault();
            if (center is null) return null;
            if (PrimitiveArea(records, placed) is not { } primitive) return null;
            var origin = center.GlobalPosition;
            var scale = WorldScale.Fo4ToGodot;
            var toLocal = bench.GlobalBasis.Orthonormalized().Inverse();
            return point =>
            {
                var local = toLocal * (point - origin);
                return WorkshopArea.InVolume(primitive.Shape, primitive.HalfX * scale, primitive.HalfZ * scale, primitive.HalfY * scale, local.X, local.Y, local.Z);
            };
        }, out var area, ex => GD.PushWarning($"WorkshopBenches.ResolveArea record read failed: {ex.Message}")) ? area : null;
    }

    public static IReadOnlyList<PlayerItems> StashOf(SceneTree tree, Func<Vector3, bool> area)
    {
        var stores = new List<PlayerItems>();
        foreach (var node in tree.GetNodesInGroup("containers"))
        {
            if (node is not Node3D container || !GodotObject.IsInstanceValid(container) || container.IsQueuedForDeletion() || !container.HasMeta(BenchFormKeyMeta)) continue;
            if (ContainerLedger.Current.Find(container.GetMeta(BenchFormKeyMeta).AsString()) is { } held && area(container.GlobalPosition) && !stores.Contains(held)) stores.Add(held);
        }
        return stores;
    }

    public static IReadOnlyList<PlayerItems> SharedStashOf(SceneTree tree, Node3D bench, Func<Vector3, bool> area)
    {
        var benchKey = bench.HasMeta(BenchFormKeyMeta) ? bench.GetMeta(BenchFormKeyMeta).AsString() : string.Empty;
        if (benchKey.Length == 0) return StashOf(tree, area);
        var workshopOf = WorkshopIdOf(tree);
        return SharedWorkshopPool.OrderedStores(benchKey, id => StoresFor(tree, id, area, workshopOf, benchKey), SupplyLineGraph.Current);
    }

    private static Func<string, string> WorkshopIdOf(SceneTree tree) => containerKey =>
        tree.GetNodesInGroup("containers").OfType<Node3D>().FirstOrDefault(node => GodotObject.IsInstanceValid(node) && node.HasMeta(BenchFormKeyMeta) && node.GetMeta(BenchFormKeyMeta).AsString() == containerKey) is { } bench ? WorkshopId(tree, bench) : string.Empty;

    public static IReadOnlyList<PlayerItems> CraftingStashOf(SceneTree tree, Node3D station) =>
        OwnerOf(tree, station) is { } bench ? SharedStashOf(tree, bench, AreaOf(bench)) : StashOf(tree, AreaOf(station));

    internal static string WorkshopId(SceneTree tree, Node3D bench)
    {
        var benchKey = bench.HasMeta(BenchFormKeyMeta) ? bench.GetMeta(BenchFormKeyMeta).AsString() : string.Empty;
        if (benchKey.Length == 0 || !Is(bench)) return benchKey;
        return OwnerOf(tree, bench)?.GetMeta(BenchFormKeyMeta).AsString() ?? benchKey;
    }

    private static Node3D? OwnerOf(SceneTree tree, Node3D inside)
    {
        foreach (var candidate in tree.GetNodesInGroup("containers"))
        {
            if (candidate is not Node3D other || other == inside || !GodotObject.IsInstanceValid(other) || other.IsQueuedForDeletion() || !other.HasMeta(BenchFormKeyMeta) || !Is(other)) continue;
            if (other.GetMeta(BenchFormKeyMeta).AsString().Length > 0 && AreaOf(other)(inside.GlobalPosition)) return other;
        }
        return null;
    }

    private static IReadOnlyList<PlayerItems> StoresFor(SceneTree tree, string workshopId, Func<Vector3, bool> area, Func<string, string> workshopOf, string benchKey)
    {
        if (workshopId.Length == 0) return StashOf(tree, area);
        if (workshopId == benchKey) return StashOf(tree, area);
        var stores = new List<PlayerItems>();
        Node3D? linkedBench = null;
        foreach (var candidate in tree.GetNodesInGroup("containers"))
        {
            if (candidate is Node3D benchNode && GodotObject.IsInstanceValid(benchNode) && benchNode.HasMeta(BenchFormKeyMeta) && benchNode.GetMeta(BenchFormKeyMeta).AsString() == workshopId)
            {
                linkedBench = benchNode;
                break;
            }
        }
        var linkedArea = linkedBench is null ? (Func<Vector3, bool>)(_ => false) : AreaOf(linkedBench);
        foreach (var node in tree.GetNodesInGroup("containers"))
        {
            if (node is not Node3D container || !GodotObject.IsInstanceValid(container) || container.IsQueuedForDeletion() || !container.HasMeta(BenchFormKeyMeta)) continue;
            var key = container.GetMeta(BenchFormKeyMeta).AsString();
            if (workshopOf(key) != workshopId && (Is(container) || !linkedArea(container.GlobalPosition))) continue;
            if (ContainerLedger.Current.Find(key) is { } held && !stores.Contains(held)) stores.Add(held);
        }
        return stores;
    }

    private const string PrimitiveBoundsXField = "REFR\\PrimitiveBoundsX";
    private const string PrimitiveBoundsYField = "REFR\\PrimitiveBoundsY";
    private const string PrimitiveBoundsZField = "REFR\\PrimitiveBoundsZ";
    private const string PrimitiveTypeField = "REFR\\PrimitiveType";
    private static int _noVolumeWarnings;
    private static int _areaReadWarnings;

    private static (AreaShape Shape, double HalfX, double HalfY, double HalfZ)? PrimitiveArea(RecordSource records, Radicle.Interop.Record placed)
    {
        var x = ScalarOf(records.GetField(placed, PrimitiveBoundsXField));
        var y = ScalarOf(records.GetField(placed, PrimitiveBoundsYField));
        var z = ScalarOf(records.GetField(placed, PrimitiveBoundsZField));
        if (x is null || y is null || z is null)
        {
            if (_noVolumeWarnings++ < 3)
                GD.PushWarning("[Workshop] a workshop ref carries no REFR\\PrimitiveBoundsX/Y/Z, so its bench has no workshop volume.");
            return null;
        }
        var shape = ScalarOf(records.GetField(placed, PrimitiveTypeField)) switch
        {
            2 => AreaShape.Sphere,
            5 => AreaShape.Ellipsoid,
            _ => AreaShape.Box,
        };
        return (shape, Math.Abs(x.Value), Math.Abs(y.Value), Math.Abs(z.Value));
    }

    private static double? ScalarOf(string? text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static bool InsideVolume(Area3D volume, Vector3 point)
    {
        if (!GodotObject.IsInstanceValid(volume) || !volume.IsInsideTree() || volume.GetNodeOrNull<CollisionShape3D>("Shape")?.Shape is not { } shape) return false;
        var local = volume.GlobalTransform.AffineInverse() * point;
        if (shape is BoxShape3D box) return WorkshopArea.InVolume(AreaShape.Box, box.Size.X / 2, box.Size.Y / 2, box.Size.Z / 2, local.X, local.Y, local.Z);
        if (shape is SphereShape3D sphere) return WorkshopArea.InVolume(AreaShape.Sphere, sphere.Radius, sphere.Radius, sphere.Radius, local.X, local.Y, local.Z);
        if (shape is ConvexPolygonShape3D convex)
        {
            var half = Vector3.Zero;
            foreach (var corner in convex.Points) half = new Vector3(Math.Max(half.X, Math.Abs(corner.X)), Math.Max(half.Y, Math.Abs(corner.Y)), Math.Max(half.Z, Math.Abs(corner.Z)));
            return WorkshopArea.InVolume(AreaShape.Ellipsoid, half.X, half.Y, half.Z, local.X, local.Y, local.Z);
        }
        return false;
    }

    private static List<string> LinkedKeys(RecordSource records, Radicle.Interop.Record placed, string[] keywordEditorIds)
    {
        var keywords = keywordEditorIds.Select(name => records.FindEditorId(name, "KYWD"))
            .OfType<Radicle.Interop.Record>().Select(record => records.Info(record).FormKey);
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
            .Where(node => GodotObject.IsInstanceValid(node) && node.HasMeta(BenchFormKeyMeta) && formKeys.Contains(node.GetMeta(BenchFormKeyMeta).AsString()));
    }
}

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

    public static (Vector3 Size, Vector3 Center)? Probe(RecordBounds? bounds, float scale)
    {
        var converted = WorkshopObnd.ToGodot(bounds, scale);
        if (converted == default) return null;
        var origin = new Vector3((float)converted.MinX, (float)converted.MinY, (float)converted.MinZ);
        var size = new Vector3((float)(converted.MaxX - converted.MinX), (float)(converted.MaxY - converted.MinY), (float)(converted.MaxZ - converted.MinZ));
        return Probe(new Aabb(origin, size));
    }

    public static (Vector3 Size, Vector3 Center)? Union((Vector3 Size, Vector3 Center)? first, (Vector3 Size, Vector3 Center)? second)
    {
        if (first is not { } a) return second;
        if (second is not { } b) return a;
        var min = new Vector3(
            Mathf.Min(a.Center.X - a.Size.X * 0.5f, b.Center.X - b.Size.X * 0.5f),
            Mathf.Min(a.Center.Y - a.Size.Y * 0.5f, b.Center.Y - b.Size.Y * 0.5f),
            Mathf.Min(a.Center.Z - a.Size.Z * 0.5f, b.Center.Z - b.Size.Z * 0.5f));
        var max = new Vector3(
            Mathf.Max(a.Center.X + a.Size.X * 0.5f, b.Center.X + b.Size.X * 0.5f),
            Mathf.Max(a.Center.Y + a.Size.Y * 0.5f, b.Center.Y + b.Size.Y * 0.5f),
            Mathf.Max(a.Center.Z + a.Size.Z * 0.5f, b.Center.Z + b.Size.Z * 0.5f));
        return (max - min, (min + max) * 0.5f);
    }

    public static Vector3 SnapDelta(
        Vector3 candidate,
        (Vector3 Size, Vector3 Center)? ghost,
        (Vector3 Size, Vector3 Center)? neighbor,
        Transform3D neighborTransform,
        float snapDistance)
    {
        if (ghost is not { } g || neighbor is not { } n || snapDistance <= 0f) return Vector3.Zero;
        var neighborCenter = neighborTransform * n.Center;
        var ghostCenter = candidate + g.Center;
        var best = Vector3.Zero;
        var bestDistance = snapDistance;
        var halfX = (g.Size.X + n.Size.X) * 0.5f;
        var halfZ = (g.Size.Z + n.Size.Z) * 0.5f;
        Vector3[] options =
        [
            new Vector3(neighborCenter.X - halfX - ghostCenter.X, 0f, neighborCenter.Z - ghostCenter.Z),
            new Vector3(neighborCenter.X + halfX - ghostCenter.X, 0f, neighborCenter.Z - ghostCenter.Z),
            new Vector3(neighborCenter.X - ghostCenter.X, 0f, neighborCenter.Z - halfZ - ghostCenter.Z),
            new Vector3(neighborCenter.X - ghostCenter.X, 0f, neighborCenter.Z + halfZ - ghostCenter.Z),
        ];
        foreach (var option in options)
        {
            var distance = Mathf.Abs(option.X) + Mathf.Abs(option.Z);
            if (distance <= snapDistance && distance < bestDistance)
            {
                bestDistance = (float)distance;
                best = option;
            }
        }
        return best;
    }
}

public static class WorkshopObjectRecords
{
    public const string WorkObjectKeyword = "WorkshopWorkObject";

    public static CommandTarget? RecordCommandTarget(ActivationTarget target)
    {
        if (target.RefKey.Length == 0 || !PlayRecordAccess.TryParseFormKey(target.BaseKey, out var baseKey)) return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var work = records.FindEditorId(WorkObjectKeyword, "KYWD") is { } keyword && records.Winner(baseKey) is { } record
                && records.Keywords(record).Contains(records.Info(keyword).FormKey);
            var bed = FurnitureInfo.Of(records, baseKey) is { Sleep: true };
            return WorkshopObjectFacts.Of(target.RefKey, work, bed, workshopItem: !work && !bed && IsWorkshopItem(records, target));
        }, out var result, ex => Godot.GD.PushWarning($"WorkshopObjectRecords.RecordCommandTarget record read failed: {ex.Message}")) ? result : null;
    }

    private static bool IsWorkshopItem(RecordSource records, ActivationTarget target)
    {
        if (target.Groups.Contains("actors")) return false;
        if (target.Handle is Node node && node.HasMeta(BuiltObjectSpawner.BuiltMeta)) return true;
        try
        {
            if (!GameLoader.TryParseKey(target.RefKey, out var refKey) || records.Winner(refKey) is not { } placed) return false;
            if (WorkshopKeyword.Resolve(new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records), _ => { }) is not { } keyword) return false;
            return records.Environment.PlacedReference(placed).LinkedReferences.Any(link => link.Keyword is { } linked && linked.Equals(keyword));
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException)
        {
            return false;
        }
    }
}
}
