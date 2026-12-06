using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

internal sealed class PlayerSeatingCoordinator
{
    private (Vector3 Position, double Yaw)? _seatReturn;

    public void Clear() => _seatReturn = null;

    public void SitAt(
        Node3D player,
        CameraRig rig,
        Node3D furniture,
        Func<double> getYaw,
        Action<double> setYaw,
        Action<Vector3, float> teleport,
        Func<AnimationGraphBridge?> bridge)
    {
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        var playerId = player.GetInstanceId();
        if (FurnitureLookup.SeatFor(furniture, player.GlobalPosition, slot => FurnitureOccupancy.Shared.IsFree(furnitureId, slot, playerId)) is not { } seat)
        {
            _seatReturn = null;
            FurnitureOccupancy.Shared.Track(furnitureId, playerId, () => EvictSeat(player, rig, teleport));
            rig.EnterFurniture(furniture);
            setYaw(rig.YawAnchor);
            return;
        }
        var before = (player.GlobalPosition, getYaw());
        PlayerSeatAnimation.Begin(player, rig, bridge, furniture, seat.Slot);
        teleport(seat.Position, (float)seat.Yaw);
        FurnitureOccupancy.Shared.TryReserve(furnitureId, seat.Slot, playerId, () => EvictSeat(player, rig, teleport));
        _seatReturn = before;
        rig.EnterFurniture(furniture, seat.Yaw);
    }

    public void EvictSeat(Node3D player, CameraRig rig, Action<Vector3, float> teleport)
    {
        player.GetNodeOrNull<PlayerSeatAnimation>(PlayerSeatAnimation.NodeName)?.ResetSeat();
        LeaveSeat(player, rig, teleport);
    }

    public void LeaveSeat(Node3D player, CameraRig rig, Action<Vector3, float> teleport)
    {
        if (PlayerSeatAnimation.TryExit(player, () => LeaveSeat(player, rig, teleport))) return;
        FurnitureOccupancy.Shared.Release(player.GetInstanceId());
        var back = _seatReturn;
        _seatReturn = null;
        var seated = rig.Mode == CameraMode.Furniture;
        rig.ExitTransient();
        if (seated && back is { } pose) teleport(pose.Position, (float)pose.Yaw);
    }
}
