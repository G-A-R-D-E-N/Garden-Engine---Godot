using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal static class PlayerCellLocation
{
    internal static string? CellKey()
    {
        if (PlayTravelHost.CurrentInteriorCell is { Length: > 0 } interior) return interior;
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return AncestorCellKey();
        var grid = WorldGrid.ToGrid(player.GlobalPosition);
        foreach (var streamer in WorldspaceStreamer.InTree)
            if (GodotObject.IsInstanceValid(streamer) && streamer.IsInsideTree()
                && PlayCellSceneSession.CellFormKeyOf(streamer.ResidentCellRoot(grid)) is { } cell) return cell;
        return AncestorCellKey();
    }

    private static string? AncestorCellKey()
    {
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return null;
        for (Node? current = player; current is not null; current = current.GetParent())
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
