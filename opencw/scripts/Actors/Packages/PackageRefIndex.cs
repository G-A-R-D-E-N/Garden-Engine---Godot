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

    private static readonly Dictionary<(uint LocalId, string Plugin), Node3D> Nodes = new();
    private static readonly Dictionary<Node, List<(uint LocalId, string Plugin)>> CellKeys = new();
    private static readonly List<(uint LocalId, string Plugin)> DeadKeys = new();
    private static StringName? _formKeyMetaSn;
    private static StringName? _builtGroupSn;
    private static StringName FormKeyMetaSn => _formKeyMetaSn ??= new(WalkThrough.FormKeyMeta);
    private static StringName BuiltGroupSn => _builtGroupSn ??= new(BuiltObjectGroups.BuiltGroup);
    private static bool _built;
    private static ulong _builtAt;
    private static bool _cellTrackingActive;
    private static int _topologyVersion;
    private static int _builtTopologyVersion;
    private static ulong _lastRootId;
    private static string? _lastInteriorCell;

    public static Node3D? Find(Node root, string key)
    {
        if (!GodotObject.IsInstanceValid(root) || string.IsNullOrEmpty(key)) return null;
        if (key.StartsWith(BuiltObjectLedger.TokenPrefix, StringComparison.Ordinal))
            return FindBuiltObject(root, key);
        if (!GameLoader.TryParseKey(key, out var wanted)) return null;
        if (ReferenceEnable.Find(key) is { } enabledNode) return enabledNode;
        var normalized = NormalizeKey(wanted);
        if (Nodes.TryGetValue(normalized, out var node) && GodotObject.IsInstanceValid(node) && node.IsInsideTree()) return node;
        InvalidateOnContextSwitch(root);
        if (ShouldSkipRebuild(_built, _cellTrackingActive, _topologyVersion, _builtTopologyVersion, Time.GetTicksMsec(), _builtAt))
            return null;
        Rebuild(root);
        return Nodes.TryGetValue(normalized, out var rebuilt) && GodotObject.IsInstanceValid(rebuilt) && rebuilt.IsInsideTree() ? rebuilt : null;
    }

    private static Node3D? FindBuiltObject(Node root, string key)
    {
        if (root.GetTree() is not { } tree) return null;
        foreach (var candidate in tree.GetNodesInGroup(BuiltGroupSn))
        {
            if (candidate is Node3D built
                && GodotObject.IsInstanceValid(built)
                && !built.IsQueuedForDeletion()
                && built.HasMeta(FormKeyMetaSn))
            {
                using var builtMeta = built.GetMeta(FormKeyMetaSn);
                if (builtMeta.AsString() == key)
                    return built;
            }
        }
        return null;
    }

    private static void InvalidateOnContextSwitch(Node root)
    {
        ulong rootId = root.GetInstanceId();
        string? interiorCell = PlayTravelHost.CurrentInteriorCell;
        if (rootId == _lastRootId && string.Equals(interiorCell, _lastInteriorCell, StringComparison.Ordinal)) return;
        _lastRootId = rootId;
        _lastInteriorCell = interiorCell;
        _built = false;
    }

    public static bool ShouldSkipRebuild(
        bool built,
        bool cellTrackingActive,
        int topologyVersion,
        int builtTopologyVersion,
        ulong nowMsec,
        ulong builtAtMsec)
    {
        if (!built) return false;
        if (cellTrackingActive && topologyVersion == builtTopologyVersion) return true;
        return nowMsec - builtAtMsec < RebuildMsec;
    }

    public static void RegisterCell(Node? cellRoot)
    {
        if (cellRoot is null || !GodotObject.IsInstanceValid(cellRoot)) return;
        var existing = PrepareCellKeyList(cellRoot);
        CollectFormKeyNodes(cellRoot, existing);
        _topologyVersion++;
    }

    internal static void RegisterCell(Node? cellRoot, IReadOnlyList<(string Key, Node3D Node)> formKeyNodes)
    {
        if (cellRoot is null || !GodotObject.IsInstanceValid(cellRoot)) return;
        var existing = PrepareCellKeyList(cellRoot);
        for (int i = 0; i < formKeyNodes.Count; i++)
        {
            var (rawKey, node3d) = formKeyNodes[i];
            if (!GodotObject.IsInstanceValid(node3d) || node3d.IsQueuedForDeletion()) continue;
            if (!GameLoader.TryParseKey(rawKey, out var key)) continue;
            var normalized = NormalizeKey(key);
            Nodes[normalized] = node3d;
            existing.Add(normalized);
        }
        _topologyVersion++;
    }

    private static List<(uint LocalId, string Plugin)> PrepareCellKeyList(Node cellRoot)
    {
        _cellTrackingActive = true;
        if (CellKeys.TryGetValue(cellRoot, out var existing))
        {
            for (int i = 0; i < existing.Count; i++) Nodes.Remove(existing[i]);
            existing.Clear();
            return existing;
        }
        existing = new List<(uint LocalId, string Plugin)>();
        CellKeys[cellRoot] = existing;
        return existing;
    }

    public static Func<string, Vector3?> PlacedPositions { get; set; } = ReadPlacedPosition;

    private static Vector3? ReadPlacedPosition(string key) =>
        PlayRecordAccess.TryReadRecords(records => PlacedRefPosition.Read(new RadicleRecordReader(records), key), out var placed)
            && placed is { } position
            ? new Vector3((float)position.X, (float)position.Z, (float)-position.Y) * WorldScale.Fo4ToGodot
            : null;

    public static void Forget(Node? cellRoot)
    {
        if (cellRoot is not null && CellKeys.Remove(cellRoot, out var tracked))
        {
            for (int i = 0; i < tracked.Count; i++) Nodes.Remove(tracked[i]);
            _topologyVersion++;
            if (Nodes.Count == 0) _built = false;
            return;
        }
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
        _topologyVersion++;
        if (Nodes.Count == 0)
            _built = false;
    }

    public static void Clear()
    {
        Nodes.Clear();
        CellKeys.Clear();
        _built = false;
        _builtAt = 0;
        _cellTrackingActive = false;
        _topologyVersion++;
        _builtTopologyVersion = 0;
    }

    private static readonly Dictionary<string, string> LowerPlugins = new(StringComparer.Ordinal);

    public static (uint LocalId, string Plugin) NormalizeKey(RadicleKey key)
    {
        if (!LowerPlugins.TryGetValue(key.Plugin, out var plugin))
            LowerPlugins[key.Plugin] = plugin = key.Plugin.ToLowerInvariant();
        return (key.LocalId, plugin);
    }

    private static void Rebuild(Node root)
    {
        Nodes.Clear();
        CellKeys.Clear();
        if (GodotObject.IsInstanceValid(root)) CollectFormKeyNodes(root, null);
        _built = true;
        _builtAt = Time.GetTicksMsec();
        _builtTopologyVersion = _topologyVersion;
    }

    private static bool IsNonFormKeyLeaf(Node node) =>
        node is CollisionShape3D or OccluderInstance3D or NavigationRegion3D or NavigationObstacle3D
            or MultiMeshInstance3D or ReflectionProbe or AudioStreamPlayer3D or GpuParticles3D;

    private static void CollectFormKeyNodes(Node node, List<(uint LocalId, string Plugin)>? trackedKeys)
    {
        if (IsNonFormKeyLeaf(node) || node.IsQueuedForDeletion()) return;
        if (node is Node3D node3d && node3d.HasMeta(FormKeyMetaSn))
        {
            using var formKeyMeta = node3d.GetMeta(FormKeyMetaSn);
            if (GameLoader.TryParseKey(formKeyMeta.AsString(), out var key))
            {
                var normalized = NormalizeKey(key);
                Nodes[normalized] = node3d;
                trackedKeys?.Add(normalized);
            }
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            CollectFormKeyNodes(node.GetChild(i), trackedKeys);
    }
}
