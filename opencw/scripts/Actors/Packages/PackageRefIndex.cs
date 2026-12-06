using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public static class PackageRefIndex
{
    public const ulong RebuildMsec = 5000;

    private static Dictionary<string, Node3D> _nodes = new();
    private static bool _built;
    private static ulong _builtAt;

    public static Node3D? Find(Node root, string key)
    {
        if (key.StartsWith(BuiltObjectLedger.TokenPrefix, StringComparison.Ordinal))
            return root.GetTree().GetNodesInGroup(BuiltObjectSpawner.BuiltGroup).OfType<Node3D>()
                .FirstOrDefault(node => !node.IsQueuedForDeletion() && node.GetMeta(CellTscnWriter.FormKeyMeta).AsString() == key);
        if (!GameLoader.TryParseKey(key, out var wanted)) return null;
        if (_nodes.TryGetValue(Normal(wanted), out var node) && GodotObject.IsInstanceValid(node) && node.IsInsideTree()) return node;
        if (_built && Time.GetTicksMsec() - _builtAt < RebuildMsec) return null;
        Rebuild(root);
        return _nodes.GetValueOrDefault(Normal(wanted));
    }

    /* Constraint: the probe supplies its own answer because it runs without a load order; the engine reads the winning placed-reference record so an anchor outside the loaded cells still has a position. */
    public static Func<string, Vector3?> PlacedPositions { get; set; } = ReadPlacedPosition;

    private static Vector3? ReadPlacedPosition(string key)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(key, out var form)) return null;
        try
        {
            var env = GameLoader.Records.Environment;
            if (env.Winner(form) is not { } record || env.PlacedReference(record).Position is not { } placed) return null;
            return new Vector3(placed.X, placed.Z, -placed.Y) * WorldScale.Fo4ToGodot;
        }
        catch (Exception e) when (e is RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    private static string Normal(RadicleKey key) => $"{key.LocalId:X8}:{key.Plugin.ToLowerInvariant()}";

    private static void Rebuild(Node root)
    {
        _nodes = new();
        foreach (var node in root.FindChildren("*", "Node3D", true, false).OfType<Node3D>())
            if (node.HasMeta(CellTscnWriter.FormKeyMeta) && GameLoader.TryParseKey(node.GetMeta(CellTscnWriter.FormKeyMeta).AsString(), out var key))
                _nodes[Normal(key)] = node;
        _built = true;
        _builtAt = Time.GetTicksMsec();
    }
}
