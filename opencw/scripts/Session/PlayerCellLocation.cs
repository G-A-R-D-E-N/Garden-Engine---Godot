using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class PlayerCellLocation
{
    private static Node3D? _lastCellRoot;
    private static string? _lastCellKey;
    private static ulong _lastCellKeyFrame = ulong.MaxValue;
    private static Node3D? _lastFramePlayer;
    private static Vector2I _lastFrameGrid;
    private static Node3D? _lastFrameRoot;
    private static string? _cachedFrameCellKey;

    internal static string? CellKey()
    {
        if (PlayerInteriorCell() is { } interior) return interior;
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree())
            return AncestorCellKey(ActorRegistry.Player?.Node);
        var grid = WorldGrid.ToGrid(player.GlobalPosition);
        var root = ResidentRootAt(grid);
        ulong frame = Engine.GetProcessFrames();
        if (frame > 0 && frame == _lastCellKeyFrame && ReferenceEquals(player, _lastFramePlayer) && grid == _lastFrameGrid && ReferenceEquals(root, _lastFrameRoot))
            return _cachedFrameCellKey;
        string? resolved = CellKeyForRoot(root) ?? AncestorCellKey(player);
        _lastCellKeyFrame = frame;
        _lastFramePlayer = player;
        _lastFrameGrid = grid;
        _lastFrameRoot = root;
        _cachedFrameCellKey = resolved;
        return resolved;
    }

    internal static string? CellKeyOf(Node3D node)
    {
        var ancestor = AncestorCellKey(node);
        return PlayTravelRouter.NodeCell(ancestor, ancestor is null ? null : RadicleCellFacts.IsInterior(ancestor), PlayerInteriorCell(),
            GodotObject.IsInstanceValid(node) && node.IsInsideTree() ? GridCellKey(node) : null);
    }

    internal static string? PlayerInteriorCell() =>
        PlayTravelHost.CurrentInteriorCell is { Length: > 0 } interior ? interior : SeamlessInteriorCell();

    private static string? GridCellKey(Node3D node) => CellKeyForRoot(ResidentRootAt(WorldGrid.ToGrid(node.GlobalPosition)));

    private static Node3D? ResidentRootAt(Vector2I grid)
    {
        var streamers = WorldspaceStreamer.InTree;
        for (int i = 0; i < streamers.Count; i++)
        {
            var streamer = streamers[i];
            if (!GodotObject.IsInstanceValid(streamer) || !streamer.IsInsideTree()) continue;
            if (streamer.ResidentCellRoot(grid) is { } root) return root;
        }
        return null;
    }

    private static string? CellKeyForRoot(Node3D? root)
    {
        if (root is null) return null;
        if (ReferenceEquals(root, _lastCellRoot) && GodotObject.IsInstanceValid(root)) return _lastCellKey;
        if (PlayCellSceneSession.CellFormKeyOf(root) is { } cell)
        {
            _lastCellRoot = root;
            _lastCellKey = cell;
            return cell;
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
        PlayRecordAccess.TryReadActiveRecords(records => OwnedBedRule.CellLocation(
                GameLoader.TryParseKey(cellKey, out var key) && records.Winner(key) is { } record
                    ? () => records.Environment.Cell(record).Location is { LocalId: not 0 } location ? location.ToString() : null
                    : null),
            out string? found, error => GD.PushWarning($"[Papyrus] location of cell {cellKey} is unreadable: {error.Message}")) ? found : null;
}
