using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class PlayerPlacedMines
{
    private const string PickName = "MinePick";
    private static readonly StringName BaseTypeMeta = new("fo4_base_type");

    private sealed record Entry(Node3D Node, string RefKey, PlacedMine Mine);

    private static readonly Dictionary<ulong, Entry> Entries = new();
    private static readonly List<Node3D> Pending = new();
    private static SceneTree? _watched;

    public static void Advance()
    {
        Watch();
        RegisterPending();
        if (Entries.Count == 0 || ActorRegistry.Player is not { } player || !GodotObject.IsInstanceValid(player.Node)) return;
        var at = player.Node.GlobalPosition;
        List<ulong>? gone = null;
        foreach (var (id, entry) in Entries)
        {
            var node = entry.Node;
            if (!GodotObject.IsInstanceValid(node))
            {
                (gone ??= []).Add(id);
                continue;
            }
            if (!node.IsInsideTree()) continue;
            var distance = at.DistanceTo(node.GlobalPosition);
            if (distance > entry.Mine.Projectile.TriggerRadius || !ActorEnableState.IsEnabled(node)) continue;
            if (!PlacedMines.Trip(entry.Mine, entry.RefKey, ContainerLedger.Current, distance)) continue;
            PlayerThrowables.Detonate(node, entry.RefKey, entry.Mine.Projectile.ExplosionKey, node.GlobalPosition);
            TakenReference.SetTaken(node, true);
        }
        if (gone is null) return;
        foreach (var id in gone) Entries.Remove(id);
    }

    public static bool TryDisarm(Node3D node)
    {
        if (!Entries.TryGetValue(node.GetInstanceId(), out var entry) || !ActorEnableState.IsEnabled(node)) return false;
        if (!PlacedMines.Disarm(entry.Mine, entry.RefKey, ContainerLedger.Current, PlayerItems.Current)) return false;
        TakenReference.SetTaken(node, true);
        return true;
    }

    public static void MakeAimable(Node3D node, string? name)
    {
        node.AddToGroup("activators");
        if (!string.IsNullOrWhiteSpace(name) && !node.HasMeta("fo4_base_name")) node.SetMeta("fo4_base_name", name);
        if (node.HasNode(PickName)) return;
        Aabb? bounds = null;
        MergeBounds(node, Transform3D.Identity, ref bounds);
        if (bounds is not { } box) return;
        var size = new Vector3(Mathf.Max(box.Size.X, 0.1f), Mathf.Max(box.Size.Y, 0.1f), Mathf.Max(box.Size.Z, 0.1f));
        var body = new StaticBody3D { Name = PickName, CollisionLayer = PhysicsLayers.Bit(PhysicsLayers.PickOnly), CollisionMask = 0 };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = box.GetCenter() });
        node.AddChild(body);
    }

    private static void MergeBounds(Node node, Transform3D toRoot, ref Aabb? bounds)
    {
        if (node is MeshInstance3D { Mesh: not null } mesh)
        {
            var box = toRoot * mesh.GetAabb();
            bounds = bounds is { } held ? held.Merge(box) : box;
        }
        foreach (var child in node.GetChildren())
            MergeBounds(child, child is Node3D spatial ? toRoot * spatial.Transform : toRoot, ref bounds);
    }

    private static void Watch()
    {
        if (Engine.GetMainLoop() is not SceneTree tree || ReferenceEquals(tree, _watched)) return;
        _watched = tree;
        tree.NodeAdded += Notice;
        Sweep(tree.Root);
    }

    private static void Sweep(Node node)
    {
        Notice(node);
        foreach (var child in node.GetChildren()) Sweep(child);
    }

    private static void Notice(Node node)
    {
        if (node is not Node3D holder || !holder.HasMeta(BaseTypeMeta)) return;
        using var type = holder.GetMeta(BaseTypeMeta);
        if (type.AsString() == RecordVocabulary.ClassName("PROJ")) Pending.Add(holder);
    }

    private static void RegisterPending()
    {
        if (Pending.Count == 0) return;
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            foreach (var node in Pending) Register(reader, node);
        }, ex => GD.PushWarning($"[Mines] placed mine record read failed: {ex.Message}"));
        if (read) Pending.Clear();
    }

    private static void Register(IRecordReader reader, Node3D node)
    {
        if (!GodotObject.IsInstanceValid(node) || Entries.ContainsKey(node.GetInstanceId())
            || !node.HasMeta("fo4_form_key") || !node.HasMeta("fo4_base_form_key")) return;
        using var refMeta = node.GetMeta("fo4_form_key");
        using var baseMeta = node.GetMeta("fo4_base_form_key");
        if (PlacedMines.Read(reader, baseMeta.AsString()) is not { } mine) return;
        Entries[node.GetInstanceId()] = new Entry(node, refMeta.AsString(), mine);
        MakeAimable(node, mine.Name);
    }
}
