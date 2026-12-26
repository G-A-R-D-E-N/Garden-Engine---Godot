using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Gameplay;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class DroppedRefSpawner
{
    public const string DroppedMeta = "fo4_dropped";
    private const string CacheFolder = "dropped_models";
    private const string FirstPersonModelPath = "WEAP\\FirstPersonModel";
    private static DefaultItemMods? _stockMods;
    private static int _stockSession = -1;

    public static string NodeName(string token) => "Dropped_" + token[DroppedItemStates.TokenPrefix.Length..];

    public static void Mark(Node3D node, string token, string id, string baseType, int count)
    {
        node.Name = NodeName(token);
        node.SetMeta("fo4_form_key", token);
        node.SetMeta("fo4_base_form_key", id);
        node.SetMeta("fo4_base_type", baseType);
        node.SetMeta("fo4_count", count);
        node.SetMeta("fo4_dynamic_ref", true);
        node.SetMeta(DroppedMeta, true);
        if (baseType is { Length: > 0 } && ItemRecordTypes.PickupBaseTypes.Contains(baseType))
            node.AddToGroup("movable");
        if (!BuiltObjectSpawner.HasCollision(node)) node.AddChild(ColliderBody(node));
    }

    internal static Node3D? Instantiate(string baseKey, IReadOnlyList<string>? mods = null)
    {
        var paths = ResolveModelPaths(baseKey, mods);
        if (paths.Count > 1)
        {
            try
            {
                if (CompositeWeaponBuilder.Build(paths, CacheFolder, "DroppedModel") is { } composite) return composite;
                GD.PushWarning($"[Drop] {baseKey}: composite weapon build failed; falling back to base scene.");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                GD.PushWarning($"[Drop] {baseKey}: composite model load failed; falling back to base scene: {ex.Message}");
            }
        }
        using (var scene = BuiltObjectSpawner.SceneOf(baseKey))
            if (scene is not null && BuiltObjectSpawner.InstantiateBuilt(scene) is { } single) return single;
        return paths.Count == 1 ? CompositeWeaponBuilder.Build(paths, CacheFolder, "DroppedModel") : null;
    }

    private static IReadOnlyList<string> ResolveModelPaths(string baseKey, IReadOnlyList<string>? mods)
    {
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                if (reader.Signature(baseKey) is not { } signature) return Array.Empty<string>();
                string? primary = ModelOf(reader, baseKey);
                string? firstPerson = null;
                List<string?>? modPaths = null;
                if (signature == "WEAP")
                {
                    if (string.IsNullOrWhiteSpace(primary) && reader.FormLinks(baseKey, FirstPersonModelPath).FirstOrDefault() is { } fpKey)
                        firstPerson = ModelOf(reader, fpKey);
                    var modKeys = StockMods(reader, baseKey, mods);
                    if (modKeys.Count > 0)
                    {
                        modPaths = new List<string?>(modKeys.Count);
                        foreach (var modKey in modKeys)
                            modPaths.Add(ModelOf(reader, modKey));
                    }
                }
                return DroppedItemModelRules.CollectModelPaths(primary, firstPerson, modPaths);
            }, out var resolved, ex => GD.PushWarning($"[Drop] model resolve failed for {baseKey}: {ex.Message}")))
            return [];
        return resolved;
    }

    private static string? ModelOf(IRecordReader reader, string id) =>
        ConverterRecordReads.ModelPath(reader, id, static () => null);

    private static IReadOnlyCollection<string> StockMods(IRecordReader reader, string baseKey, IReadOnlyList<string>? mods)
    {
        if (mods is { Count: > 0 }) return mods;
        if (_stockSession != PlayRecordAccess.RecordSessionId || _stockMods is null)
        {
            _stockMods = new DefaultItemMods();
            _stockSession = PlayRecordAccess.RecordSessionId;
        }
        return _stockMods.For(reader, baseKey).Mods;
    }

    private static StaticBody3D ColliderBody(Node3D root)
    {
        var box = new Aabb();
        bool hasMesh = false;
        GrowBounds(root, Transform3D.Identity, ref box, ref hasMesh);
        var size = DroppedItemModelRules.ColliderSize(hasMesh, (float)box.Size.X, (float)box.Size.Y, (float)box.Size.Z);
        var center = hasMesh ? box.GetCenter() : new Vector3(0f, size.Y * 0.5f, 0f);
        var body = new StaticBody3D { Name = "DroppedBody" };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(size.X, size.Y, size.Z) }, Position = center });
        return body;
    }

    private static void GrowBounds(Node node, Transform3D to, ref Aabb box, ref bool hasMesh)
    {
        foreach (var child in node.GetChildren())
        {
            var local = child is Node3D spatial ? to * spatial.Transform : to;
            if (child is MeshInstance3D { Mesh: { } mesh })
            {
                var part = local * mesh.GetAabb();
                box = hasMesh ? box.Merge(part) : part;
                hasMesh = true;
            }
            GrowBounds(child, local, ref box, ref hasMesh);
        }
    }

    internal static void PromoteClutter(Node3D node)
    {
        if (!PlayRecordAccess.HasRecords) ClutterBodies.TryPromote(node);
        else
            PlayRecordAccess.TryReadRecords(
                records => ClutterBodies.TryPromote(node, new RadicleRecordReader(records)),
                ex => GD.PushWarning($"[Drop] clutter promotion failed: {ex.Message}"));
        KeepRestingPose(node);
    }

    private static void KeepRestingPose(Node3D node)
    {
        if (ClutterBodies.FindRigid(node) is not { } rigid) return;
        using var tokenMeta = node.GetMeta("fo4_form_key");
        var token = tokenMeta.AsString();
        var row = DroppedItemStates.Current.Placed.FirstOrDefault(placed => placed.Token == token);
        if (row is null) return;
        var modelLow = ModelMinY(node);
        rigid.SleepingStateChanged += () =>
        {
            if (!rigid.Sleeping || rigid.Freeze || !node.IsInsideTree() || node.IsQueuedForDeletion()) return;
            if (!ReferenceEquals(DroppedItemStates.Current.Placed.FirstOrDefault(placed => placed.Token == token), row)) return;
            var at = node.Position;
            var yaw = node.Rotation.Y;
            var height = at.Y + ModelMinY(node, new Transform3D(node.Transform.Basis, Vector3.Zero)) - modelLow * node.Scale.Y;
            if (!at.IsFinite() || !double.IsFinite(yaw) || !double.IsFinite(height)) return;
            row = row with { X = at.X, Y = height, Z = at.Z, Yaw = yaw };
            DroppedItemStates.Current.Place(row);
        };
    }

    public static Node3D? Spawn(Node3D cell, DroppedRef drop)
    {
        if (cell.HasNode(NodeName(drop.Token))) return cell.GetNode<Node3D>(NodeName(drop.Token));
        if (Instantiate(drop.Id, drop.State.Mods) is not { } node) return null;
        Mark(node, drop.Token, drop.Id, drop.BaseType, drop.Count);
        cell.AddChild(node);
        node.Position = new Vector3((float)drop.X, (float)drop.Y, (float)drop.Z);
        node.Rotation = new Vector3(0f, (float)drop.Yaw, 0f);
        PromoteClutter(node);
        return node;
    }

    // Requires: Restore reads DroppedItemStates.Current, so a load must have applied its section first; rebuild frees every live dropped item before respawning from the registry.
    public static void Restore(Node root, bool rebuild = false)
    {
        if (!GodotObject.IsInstanceValid(root)) return;
        if (root is Node3D cell && cell.HasMeta(CellCompiler.CellFormKeyMetadata))
        {
            Reconcile(cell, rebuild);
            return;
        }
        foreach (var child in root.GetChildren()) Restore(child, rebuild);
    }

    private static void Reconcile(Node3D cell, bool rebuild)
    {
        if (!GodotObject.IsInstanceValid(cell)) return;
        var live = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var child in cell.GetChildren())
        {
            if (!GodotObject.IsInstanceValid(child) || !child.HasMeta(DroppedMeta)) continue;
            using var tokenMeta = child.GetMeta("fo4_form_key");
            if (tokenMeta.AsString() is { Length: > 0 } token) live[token] = child;
        }
        IReadOnlyCollection<string> kept = rebuild ? Array.Empty<string>() : live.Keys;
        using var cellMeta = cell.GetMeta(CellCompiler.CellFormKeyMetadata);
        var plan = DroppedItemStates.Current.Reconcile(cellMeta.AsString(), kept);
        foreach (var token in rebuild ? live.Keys.ToArray() : plan.Free)
        {
            if (!live.TryGetValue(token, out var existing) || !GodotObject.IsInstanceValid(existing))
            {
                GD.PushWarning($"[Drop] {token}: skipped freeing unresolved dropped item node");
                continue;
            }
            cell.RemoveChild(existing);
            existing.QueueFree();
        }
        foreach (var drop in plan.Spawn.Where(row => !ContainerLedger.Current.IsTaken(row.Token)))
            if (Spawn(cell, drop) is null) GD.PushWarning($"[Drop] {drop.Token}: its model is not converted; the dropped item is left out");
    }

    // Requires: call before a load rebuilds the drops; run the result only once a failed load has respawned them.
    public static Action CaptureMotion(Node within)
    {
        var poses = new List<(Node Cell, string Name, Transform3D Holder, Transform3D Body, Vector3 Linear, Vector3 Angular, bool Asleep)>();
        if (within.IsInsideTree())
            foreach (var node in within.GetTree().GetNodesInGroup("movable"))
                if (node is Node3D drop && drop.HasMeta(DroppedMeta) && ClutterBodies.FindRigid(drop) is { Freeze: false } rigid)
                    poses.Add((drop.GetParent(), drop.Name, drop.GlobalTransform, rigid.GlobalTransform, rigid.LinearVelocity, rigid.AngularVelocity, rigid.Sleeping));
        return () =>
        {
            foreach (var was in poses)
            {
                if (!GodotObject.IsInstanceValid(was.Cell) || was.Cell.GetNodeOrNull<Node3D>(was.Name) is not { } drop || ClutterBodies.FindRigid(drop) is not { } rigid) continue;
                drop.GlobalTransform = was.Holder;
                rigid.GlobalTransform = was.Body;
                if (was.Asleep)
                {
                    rigid.Sleeping = true;
                    continue;
                }
                if (!ClutterBodies.IsHeld(drop)) ClutterBodies.ReleaseAfterCarry(drop, was.Linear);
                rigid.AngularVelocity = was.Angular;
            }
        };
    }

    public static double ModelMinY(Node3D node, Transform3D? pose = null)
    {
        var low = double.PositiveInfinity;
        Grow(node, pose ?? Transform3D.Identity, ref low);
        return double.IsFinite(low) ? low : 0;
    }

    private static void Grow(Node node, Transform3D to, ref double low)
    {
        foreach (var child in node.GetChildren())
        {
            var local = child is Node3D spatial ? to * spatial.Transform : to;
            if (child is MeshInstance3D { Mesh: { } mesh })
            {
                var part = local * mesh.GetAabb();
                low = Math.Min(low, part.Position.Y);
            }
            Grow(child, local, ref low);
        }
    }
}
