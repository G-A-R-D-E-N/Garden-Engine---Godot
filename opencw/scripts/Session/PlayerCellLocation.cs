using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class PlayerCellLocation
{
    private static Node3D? _lastCellRoot;
    private static string? _lastCellKey;

    internal static string? CellKey()
    {
        if (PlayTravelHost.CurrentInteriorCell is { Length: > 0 } interior) return interior;
        if (SeamlessInteriorCell() is { } seamless) return seamless;
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return AncestorCellKey(ActorRegistry.Player?.Node);
        return GridCellKey(player) ?? AncestorCellKey(player);
    }

    internal static string? CellKeyOf(Node3D node)
    {
        var ancestor = AncestorCellKey(node);
        if (ancestor is { } cell && RadicleCellFacts.IsInterior(cell) == true) return cell;
        if (ancestor is null && PlayTravelHost.CurrentInteriorCell is { Length: > 0 } interior) return interior;
        return (GodotObject.IsInstanceValid(node) && node.IsInsideTree() ? GridCellKey(node) : null) ?? ancestor;
    }

    private static string? GridCellKey(Node3D node)
    {
        var grid = WorldGrid.ToGrid(node.GlobalPosition);
        var streamers = WorldspaceStreamer.InTree;
        for (int i = 0; i < streamers.Count; i++)
        {
            var streamer = streamers[i];
            if (!GodotObject.IsInstanceValid(streamer) || !streamer.IsInsideTree()) continue;
            var root = streamer.ResidentCellRoot(grid);
            if (root is null) continue;
            if (ReferenceEquals(root, _lastCellRoot) && GodotObject.IsInstanceValid(root)) return _lastCellKey;
            if (PlayCellSceneSession.CellFormKeyOf(root) is { } cell)
            {
                _lastCellRoot = root;
                _lastCellKey = cell;
                return cell;
            }
        }
        return null;
    }

    private static string? SeamlessInteriorCell()
    {
        var streamers = WorldspaceStreamer.InTree;
        for (int i = 0; i < streamers.Count; i++)
        {
            var streamer = streamers[i];
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree()
                && streamer.SeamlessPrestreamer.Host.PlayerInteriorCell is { Length: > 0 } cell) return cell;
        }
        return null;
    }

    private static string? AncestorCellKey(Node? node)
    {
        if (!GodotObject.IsInstanceValid(node)) return null;
        for (Node? current = node; current is not null; current = current.GetParent())
            if (PlayCellSceneSession.CellFormKeyOf(current as Node3D) is { Length: > 0 } cell) return cell;
        return null;
    }

    internal static string? LocationOf(string cellKey) =>
        PlayRecordAccess.TryReadActiveRecords(records =>
                GameLoader.TryParseKey(cellKey, out var key) && records.Winner(key) is { } record
                    && records.Environment.Cell(record).Location is { LocalId: not 0 } location
                    ? location.ToString()
                    : "",
            out string found, error => GD.PushWarning($"[Papyrus] location of cell {cellKey} is unreadable: {error.Message}")) ? found : null;
}
