using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

internal sealed class PlayerSeatingCoordinator
{
    private (Vector3 Position, double Yaw)? _seatReturn;
    private Node3D? _furniture;
    private int _slot = -1;
    private ulong _occupantId;

    public bool IsSeated { get; private set; }

    public bool IsSeatedOn(Node3D furniture) =>
        IsSeated && GodotObject.IsInstanceValid(furniture) && ReferenceEquals(_furniture, furniture);

    public bool ExitBlocked(Node player) =>
        _furniture is { } furniture && GodotObject.IsInstanceValid(furniture) && furniture.HasMeta("fo4_form_key")
        && ScriptRuntimeAccess.Of(player)?.Blocks.IsBlocked(furniture.GetMeta("fo4_form_key").AsString()) == true;

    public Node3D? ClearSeatReturn()
    {
        var left = _furniture is { } furniture && GodotObject.IsInstanceValid(furniture) ? furniture : null;
        SurvivalGate.SetAtBed(false);
        IsSeated = false;
        _furniture = null;
        _slot = -1;
        _occupantId = 0;
        _seatReturn = null;
        return left;
    }

    public void SitAt(
        Node3D player,
        CameraRig rig,
        Node3D furniture,
        Func<double> getYaw,
        Action<double> setYaw,
        Action<Vector3, float> teleport,
        Func<AnimationGraphBridge?> bridge)
    {
        if (!GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(furniture) || !GodotObject.IsInstanceValid(rig)) return;
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        var playerId = player.GetInstanceId();
        var thirdPerson = FurnitureLookup.Of(furniture)?.ForceThirdPerson == true;
        if (FurnitureLookup.SeatFor(furniture, player.GlobalPosition, slot => FurnitureOccupancy.Shared.IsFree(furnitureId, slot, playerId), isPlayer: true) is not { } seat)
        {
            if (FurnitureLookup.SeatFor(furniture, player.GlobalPosition, isPlayer: true) is not null) return;
            _seatReturn = null;
            _furniture = furniture;
            _slot = -1;
            _occupantId = playerId;
            IsSeated = true;
            FurnitureOccupancy.Shared.Track(furnitureId, playerId, () => EvictSeat(player, rig, teleport));
            rig.EnterFurniture(furniture, forceThirdPerson: thirdPerson);
            setYaw(rig.YawAnchor);
            SurvivalGate.SetAtBed(FurnitureLookup.Of(furniture)?.Sleep == true);
            ScriptRuntimeAccess.Of(player)?.SatDown(player, furniture);
            return;
        }
        var before = (player.GlobalPosition, getYaw());
        PlayerSeatAnimation.Begin(player, rig, bridge, furniture, seat.Slot);

        teleport(seat.Position, (float)seat.Yaw);
        IsSeated = true;
        _furniture = furniture;
        _slot = seat.Slot;
        _occupantId = playerId;
        FurnitureOccupancy.Shared.TryReserve(furnitureId, seat.Slot, playerId, () => EvictSeat(player, rig, teleport));
        _seatReturn = before;
        rig.EnterFurniture(furniture, seat.Yaw, thirdPerson);
        SurvivalGate.SetAtBed(FurnitureLookup.Of(furniture)?.Sleep == true);
        ScriptRuntimeAccess.Of(player)?.SatDown(player, furniture);
    }

    public void ReseatModel(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge)
    {
        if (!IsSeated || _slot < 0 || _furniture is not { } furniture || !GodotObject.IsInstanceValid(furniture)) return;
        PlayerSeatAnimation.Reseat(player, rig, bridge, furniture, _slot);
    }

    public void EvictSeat(Node3D player, CameraRig rig, Action<Vector3, float> teleport)
    {
        if (!GodotObject.IsInstanceValid(player))
        {
            if (_occupantId != 0) FurnitureOccupancy.Shared.Release(_occupantId);
            ClearSeatReturn();
            return;
        }
        player.GetNodeOrNull<PlayerSeatAnimation>(PlayerSeatAnimation.NodeName)?.ResetSeat();
        LeaveSeat(player, rig, teleport);
    }

    public void LeaveSeat(Node3D player, CameraRig rig, Action<Vector3, float> teleport, bool immediate = false)
    {
        if (!GodotObject.IsInstanceValid(player))
        {
            SurvivalGate.SetAtBed(false);
            if (_occupantId != 0) FurnitureOccupancy.Shared.Release(_occupantId);
            ClearSeatReturn();
            return;
        }
        if (immediate)
            player.GetNodeOrNull<PlayerSeatAnimation>(PlayerSeatAnimation.NodeName)?.ResetSeat();
        else if (PlayerSeatAnimation.TryExit(player, () => LeaveSeat(player, rig, teleport)))
            return;
        var left = _furniture;
        var occupantId = _occupantId != 0 ? _occupantId : player.GetInstanceId();
        IsSeated = false;
        SurvivalGate.SetAtBed(false);
        _furniture = null;
        _slot = -1;
        _occupantId = 0;
        FurnitureOccupancy.Shared.Release(occupantId);
        var back = _seatReturn;
        _seatReturn = null;
        bool rigValid = GodotObject.IsInstanceValid(rig);
        var seated = rigValid && rig.Mode is CameraMode.Furniture or CameraMode.CharGen;
        if (rigValid)
        {
            if (rig.Mode == CameraMode.CharGen) rig.ForceFirstPerson();
            rig.ExitTransient();
        }
        if (seated && back is { } pose) teleport(pose.Position, (float)pose.Yaw);
        if (left is not null && GodotObject.IsInstanceValid(left)) ScriptRuntimeAccess.Of(player)?.StoodUp(player, left);
    }
}
