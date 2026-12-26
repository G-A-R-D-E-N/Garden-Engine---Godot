using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

internal sealed class PlayerSeatingCoordinator
{
    private (Vector3 Position, double Yaw)? _seatReturn;
    private Node3D? _furniture;
    private int _slot = -1;
    private ulong _occupantId;
    private bool _quickExitPending;
    private PhysicsBody3D? _suppressedActor;
    private readonly List<PhysicsBody3D> _suppressedFurnitureBodies = [];

    public bool IsSeated { get; private set; }

    public Node3D? Furniture => IsSeated && _furniture is { } furniture && GodotObject.IsInstanceValid(furniture) ? furniture : null;

    public bool IsSeatedOn(Node3D furniture) =>
        IsSeated && GodotObject.IsInstanceValid(furniture) && ReferenceEquals(_furniture, furniture);

    public bool ExitBlocked(Node player) =>
        _furniture is { } furniture && GodotObject.IsInstanceValid(furniture) && furniture.HasMeta("fo4_form_key")
        && ScriptRuntimeAccess.Of(player)?.Blocks.IsBlocked(furniture.GetMeta("fo4_form_key").AsString()) == true;

    public Node3D? ClearSeatReturn()
    {
        RestoreFurnitureCollision();
        var left = _furniture is { } furniture && GodotObject.IsInstanceValid(furniture) ? furniture : null;
        SurvivalGate.SetAtBed(false);
        IsSeated = false;
        _quickExitPending = false;
        _furniture = null;
        _slot = -1;
        _occupantId = 0;
        _seatReturn = null;
        return left;
    }

    private void SuppressFurnitureCollision(Node3D player, Node3D furniture)
    {
        RestoreFurnitureCollision();
        if (player is not PhysicsBody3D actorBody || !GodotObject.IsInstanceValid(actorBody)) return;
        _suppressedActor = actorBody;
        AddFurnitureExceptions(actorBody, furniture);
    }

    private void AddFurnitureExceptions(PhysicsBody3D actorBody, Node node)
    {
        if (node is PhysicsBody3D body && GodotObject.IsInstanceValid(body) && !ReferenceEquals(body, actorBody))
        {
            actorBody.AddCollisionExceptionWith(body);
            _suppressedFurnitureBodies.Add(body);
        }
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++) AddFurnitureExceptions(actorBody, node.GetChild(i));
    }

    private void RestoreFurnitureCollision()
    {
        if (_suppressedActor is { } actorBody && GodotObject.IsInstanceValid(actorBody))
        {
            for (int i = 0; i < _suppressedFurnitureBodies.Count; i++)
            {
                var body = _suppressedFurnitureBodies[i];
                if (GodotObject.IsInstanceValid(body)) actorBody.RemoveCollisionExceptionWith(body);
            }
        }
        _suppressedFurnitureBodies.Clear();
        _suppressedActor = null;
    }

    public bool SitAt(
        Node3D player,
        CameraRig rig,
        Node3D furniture,
        Func<double> getYaw,
        Action<double> setYaw,
        Action<Vector3, float> teleport,
        Func<AnimationGraphBridge?> bridge)
    {
        if (!GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(furniture) || !GodotObject.IsInstanceValid(rig)) return false;
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        var playerId = player.GetInstanceId();
        var thirdPerson = FurnitureLookup.Of(furniture)?.ForceThirdPerson == true;
        var playerKeywords = FurnitureLookup.Of(furniture)?.Slots?.Any(s => s.Keyword != null) == true
            ? FurnitureClipSource.ActorKeywords(player)
            : null;
        if (FurnitureLookup.SeatFor(furniture, player.GlobalPosition, slot => FurnitureOccupancy.Shared.IsFree(furnitureId, slot, playerId), isPlayer: true, actorKeywords: playerKeywords) is not { } seat)
        {
            if (FurnitureLookup.Of(furniture)?.Slots is { Count: > 0 }) return false;
            _seatReturn = null;
            _furniture = furniture;
            _slot = -1;
            _occupantId = playerId;
            _quickExitPending = false;
            IsSeated = true;
            SuppressFurnitureCollision(player, furniture);
            FurnitureOccupancy.Shared.Track(furnitureId, playerId, () => EvictSeat(player, rig, teleport));
            rig.EnterFurniture(furniture, forceThirdPerson: thirdPerson);
            setYaw(rig.YawAnchor);
            SurvivalGate.SetAtBed(FurnitureLookup.Of(furniture)?.Sleep == true);
            ScriptRuntimeAccess.Of(player)?.SatDown(player, furniture);
            return true;
        }
        var before = (player.GlobalPosition, getYaw());
        PlayerSeatAnimation.Begin(player, rig, bridge, furniture, seat.Slot, () => LeaveSeat(player, rig, teleport, immediate: true));

        teleport(seat.Position, (float)seat.Yaw);
        SuppressFurnitureCollision(player, furniture);
        IsSeated = true;
        _quickExitPending = false;
        _furniture = furniture;
        _slot = seat.Slot;
        _occupantId = playerId;
        FurnitureOccupancy.Shared.TryReserve(furnitureId, seat.Slot, playerId, () => EvictSeat(player, rig, teleport));
        _seatReturn = before;
        rig.EnterFurniture(furniture, seat.Yaw, thirdPerson);
        SurvivalGate.SetAtBed(FurnitureLookup.Of(furniture)?.Sleep == true);
        ScriptRuntimeAccess.Of(player)?.SatDown(player, furniture);
        return true;
    }

    public void ReseatModel(Node3D player, CameraRig rig, Func<AnimationGraphBridge?> bridge, Action<Vector3, float>? teleport = null)
    {
        if (!IsSeated || _slot < 0 || _furniture is not { } furniture || !GodotObject.IsInstanceValid(furniture)) return;
        PlayerSeatAnimation.Reseat(player, rig, bridge, furniture, _slot, teleport is null ? null : () => LeaveSeat(player, rig, teleport, immediate: true));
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

    public static bool ShouldQuickExitOnHit(bool isSeated, bool exitBlocked, bool quickExitPending, CameraMode cameraMode) =>
        isSeated && !exitBlocked && !quickExitPending && cameraMode is CameraMode.Furniture or CameraMode.Mount;

    public bool TryQuickExitOnHit(Node3D player, CameraRig rig, Action<Vector3, float> teleport)
    {
        if (!GodotObject.IsInstanceValid(player) || !GodotObject.IsInstanceValid(rig)) return false;
        if (_quickExitPending && !PlayerSeatAnimation.IsExitPending(player)) _quickExitPending = false;
        if (!ShouldQuickExitOnHit(IsSeated, ExitBlocked(player), _quickExitPending, rig.Mode)) return false;
        _quickExitPending = true;
        LeaveSeat(player, rig, teleport, immediate: false, restoreReturnPose: true, quick: true);
        return true;
    }

    public void RequestQuickExit(Node3D player, CameraRig rig, Action<Vector3, float> teleport)
    {
        if (!GodotObject.IsInstanceValid(player)) return;
        if (_quickExitPending && !PlayerSeatAnimation.IsExitPending(player)) _quickExitPending = false;
        if (!IsSeated || _quickExitPending || ExitBlocked(player)) return;
        _quickExitPending = true;
        LeaveSeat(player, rig, teleport, immediate: false, restoreReturnPose: true, quick: true);
    }

    public bool InterruptForRagdoll(Node3D player, CameraRig rig)
    {
        if (!IsSeated) return false;
        RestoreFurnitureCollision();
        var left = _furniture;
        var occupantId = _occupantId != 0
            ? _occupantId
            : (GodotObject.IsInstanceValid(player) ? player.GetInstanceId() : 0);
        IsSeated = false;
        _quickExitPending = false;
        SurvivalGate.SetAtBed(false);
        _furniture = null;
        _slot = -1;
        _occupantId = 0;
        _seatReturn = null;
        if (GodotObject.IsInstanceValid(player))
            player.GetNodeOrNull<PlayerSeatAnimation>(PlayerSeatAnimation.NodeName)?.ResetSeat();
        if (occupantId != 0)
            FurnitureOccupancy.Shared.Release(occupantId);
        if (GodotObject.IsInstanceValid(rig) && rig.Mode is CameraMode.Furniture or CameraMode.CharGen)
        {
            if (rig.Mode == CameraMode.CharGen) rig.ForceFirstPerson();
            rig.ExitTransient();
        }
        if (GodotObject.IsInstanceValid(player) && left is not null && GodotObject.IsInstanceValid(left))
            ScriptRuntimeAccess.Of(player)?.StoodUp(player, left);
        return true;
    }

    public void LeaveSeat(Node3D player, CameraRig rig, Action<Vector3, float> teleport, bool immediate = false, bool restoreReturnPose = true, bool quick = false)
    {
        if (!GodotObject.IsInstanceValid(player))
        {
            RestoreFurnitureCollision();
            SurvivalGate.SetAtBed(false);
            if (_occupantId != 0) FurnitureOccupancy.Shared.Release(_occupantId);
            ClearSeatReturn();
            return;
        }
        if (immediate)
            player.GetNodeOrNull<PlayerSeatAnimation>(PlayerSeatAnimation.NodeName)?.ResetSeat();
        else if (PlayerSeatAnimation.TryExit(player, () => LeaveSeat(player, rig, teleport), quick))
            return;
        RestoreFurnitureCollision();
        var left = _furniture;
        var occupantId = _occupantId != 0 ? _occupantId : player.GetInstanceId();
        IsSeated = false;
        _quickExitPending = false;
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
        if (CharGenCamera.ShouldTeleportToSeatReturn(restoreReturnPose, seated, back is not null) && back is { } pose)
            teleport(pose.Position, (float)pose.Yaw);
        if (left is not null && GodotObject.IsInstanceValid(left)) ScriptRuntimeAccess.Of(player)?.StoodUp(player, left);
    }
}
