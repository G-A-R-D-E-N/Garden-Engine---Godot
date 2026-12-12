using System;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

internal sealed class PlayExteriorAudio
{
    private readonly ExteriorAudioLifecycle<Node> _lifecycle = new(ReleaseNode);
    private Vector2I? _grid;

    public bool CanTick(bool traveling, bool interior, Node3D? player) => CanTickPlayer(traveling, interior, player) && player!.IsInsideTree();

    private static bool CanTickPlayer(bool traveling, bool interior, Node3D? player) =>
        !interior && !traveling && player is not null && GodotObject.IsInstanceValid(player);

    public bool TrySwitchCell(WorldspaceStreamer streamer, Node3D player, Vector2I grid)
    {
        if (_grid == grid || !streamer.IsCellResident(grid.X, grid.Y)) return false;
        if (TransitionCurrent(streamer, player, grid)) return true;
        _lifecycle.Clear();
        _grid = grid;
        return true;
    }

    public void Attach(Node host, WorldspaceStreamer streamer, Vector2I grid, Node3D player) =>
        _lifecycle.Attach(() => streamer.AttachCellAudio(host, grid, player, static (parent, root, body, key) => CellAudio.Attach(parent, root, body as PlayerController, key)));

    public Node3D? LoadInterior(Func<Node3D?> load) => _lifecycle.LoadInterior(load);

    public void Clear() => _lifecycle.Clear();

    public void SetGrid(Vector2I grid) => _grid = grid;

    public void QueueAttach(Node host, WorldspaceStreamer streamer, Node3D player, Vector2I grid, bool interior, bool traveling) =>
        Callable.From(() => AttachAfterRelease(host, streamer, player, grid, interior, traveling)).CallDeferred();

    private void AttachAfterRelease(Node host, WorldspaceStreamer streamer, Node3D player, Vector2I grid, bool interior, bool traveling)
    {
        if (!GodotObject.IsInstanceValid(host) || !GodotObject.IsInstanceValid(streamer) || !GodotObject.IsInstanceValid(player)
            || !host.IsInsideTree() || interior || traveling) return;
        Attach(host, streamer, grid, player);
    }

    private bool TransitionCurrent(WorldspaceStreamer streamer, Node3D player, Vector2I grid)
    {
        if (CellAudio.Current is not { } current || !GodotObject.IsInstanceValid(current)) return false;
        if (streamer.ResidentCellRoot(grid) is not { } cellRoot) return false;
        if (!current.TransitionTo(cellRoot, player as PlayerController)) return false;
        _grid = grid;
        return true;
    }

    private static void ReleaseNode(Node node)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        node.GetParent()?.RemoveChild(node);
        node.Free();
    }
}
