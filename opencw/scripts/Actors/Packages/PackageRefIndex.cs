using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class PackageRefIndex
{
    public const ulong RebuildMsec = 5000;

    private static readonly Dictionary<string, Node3D> Nodes = new();
    private static readonly List<string> DeadKeys = new();
    private static bool _built;
    private static ulong _builtAt;

    public static Node3D? Find(Node root, string key)
    {
        if (!GodotObject.IsInstanceValid(root) || string.IsNullOrEmpty(key)) return null;
        if (key.StartsWith(BuiltObjectLedger.TokenPrefix, StringComparison.Ordinal))
        {
            if (root.GetTree() is not { } tree) return null;
            foreach (var candidate in tree.GetNodesInGroup(BuiltObjectGroups.BuiltGroup))
            {
                if (candidate is Node3D built
                    && GodotObject.IsInstanceValid(built)
                    && !built.IsQueuedForDeletion()
                    && built.HasMeta(WalkThrough.FormKeyMeta))
                {
                    using var builtMeta = built.GetMeta(WalkThrough.FormKeyMeta);
                    if (builtMeta.AsString() == key)
                        return built;
                }
            }
            return null;
        }
        if (!GameLoader.TryParseKey(key, out var wanted)) return null;
        var normalized = NormalKey(wanted);
        if (Nodes.TryGetValue(normalized, out var node) && GodotObject.IsInstanceValid(node) && node.IsInsideTree()) return node;
        if (_built && Time.GetTicksMsec() - _builtAt < RebuildMsec) return null;
        Rebuild(root);
        return Nodes.TryGetValue(normalized, out var rebuilt) && GodotObject.IsInstanceValid(rebuilt) && rebuilt.IsInsideTree() ? rebuilt : null;
    }

    public static Func<string, Vector3?> PlacedPositions { get; set; } = ReadPlacedPosition;

    internal static Func<IRecordReader, string, (double X, double Y, double Z)?> PlacedReader { get; set; } =
        static (reader, key) => PlacedRefPosition.Read(reader, key);

    private static Vector3? ReadPlacedPosition(string key) =>
        PlayRecordAccess.TryReadRecords(records => PlacedReader(new RadicleRecordReader(records), key), out var placed)
            && placed is { } position
            ? new Vector3((float)position.X, (float)position.Z, (float)-position.Y) * WorldScale.Fo4ToGodot
            : null;

    public static void Forget(Node? cellRoot)
    {
        if (Nodes.Count == 0) return;
        DeadKeys.Clear();
        bool cellValid = cellRoot is not null && GodotObject.IsInstanceValid(cellRoot);
        foreach (var (key, node) in Nodes)
        {
            if (!GodotObject.IsInstanceValid(node)
                || node.IsQueuedForDeletion()
                || (cellValid && (node == cellRoot || cellRoot!.IsAncestorOf(node))))
            {
                DeadKeys.Add(key);
            }
        }
        for (int i = 0; i < DeadKeys.Count; i++)
            Nodes.Remove(DeadKeys[i]);
        DeadKeys.Clear();
        if (Nodes.Count == 0)
            _built = false;
    }

    public static void Clear()
    {
        Nodes.Clear();
        _built = false;
        _builtAt = 0;
    }

    private static string NormalKey(RadicleKey key) => $"{key.LocalId:X8}:{key.Plugin.ToLowerInvariant()}";

    private static void Rebuild(Node root)
    {
        Nodes.Clear();
        if (GodotObject.IsInstanceValid(root)) CollectFormKeyNodes(root);
        _built = true;
        _builtAt = Time.GetTicksMsec();
    }

    private static void CollectFormKeyNodes(Node node)
    {
        if (node.IsQueuedForDeletion()) return;
        if (node is Node3D node3d && node3d.HasMeta(WalkThrough.FormKeyMeta))
        {
            using var formKeyMeta = node3d.GetMeta(WalkThrough.FormKeyMeta);
            if (GameLoader.TryParseKey(formKeyMeta.AsString(), out var key))
                Nodes[NormalKey(key)] = node3d;
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            CollectFormKeyNodes(node.GetChild(i));
    }
}
