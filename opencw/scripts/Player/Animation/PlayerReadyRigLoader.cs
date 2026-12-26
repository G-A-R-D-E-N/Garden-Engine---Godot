using System;
using Godot;

namespace OpenCommonwealth;

internal static class PlayerReadyRigLoader
{
    internal static void QueueAttach(PlayerController player, string path, Action attach)
    {
        if (string.IsNullOrWhiteSpace(path) || !ResourceLoader.Exists(path))
            return;
        if (DisplayServer.GetName() == "headless"
            || ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.Loaded)
        {
            attach();
            return;
        }
        var status = ResourceLoader.LoadThreadedGetStatus(path);
        if (status != ResourceLoader.ThreadLoadStatus.InProgress
            && ResourceLoader.LoadThreadedRequest(path) != Error.Ok)
        {
            attach();
            return;
        }
        var waiter = new PlayerReadyRigWaiter
        {
            Name = "PlayerReadyRigWaiter_" + unchecked((uint)path.GetHashCode()),
            ProcessMode = Node.ProcessModeEnum.Always,
        };
        waiter.Configure(player, path, attach);
        player.AddChild(waiter);
    }
}

internal sealed partial class PlayerReadyRigWaiter : Node
{
    private PlayerController? _player;
    private string _path = "";
    private Action? _attach;

    internal void Configure(PlayerController player, string path, Action attach)
    {
        _player = player;
        _path = path;
        _attach = attach;
    }

    public override void _Process(double delta)
    {
        if (_player is null || !GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree())
        {
            QueueFree();
            return;
        }
        if (ResourceLoader.LoadThreadedGetStatus(_path) == ResourceLoader.ThreadLoadStatus.InProgress)
            return;
        var attach = _attach;
        _player = null;
        _attach = null;
        QueueFree();
        try
        {
            attach?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Player] Deferred rig attach failed for {_path}: {ex.Message}");
        }
    }
}
