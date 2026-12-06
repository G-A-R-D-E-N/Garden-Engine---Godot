using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

internal enum PackageSeatOutcome
{
    NoFurniture,
    NoSeat,
    Seated,
}

internal sealed class PackageSeating
{
    private FurniturePlayback? _furniture;
    private Transform3D? _beforeSeat;
    private bool _seatPending;

    internal int SeatSlot { get; private set; } = -1;

    internal bool TryRequestExit()
    {
        if (_furniture is { State: not FurnitureState.None })
        {
            _furniture.RequestExit(false);
            _seatPending = true;
            return true;
        }
        _seatPending = false;
        return false;
    }

    internal bool FinishPendingExit()
    {
        if (!_seatPending || _furniture?.State != FurnitureState.None) return false;
        _seatPending = false;
        return true;
    }

    internal PackageSeatOutcome TrySeat(
        Node3D puppet,
        Node treeRoot,
        string actorRefKey,
        ulong occupant,
        ActivePackage package,
        NpcLocoState pose,
        NpcLocomotion? locomotion,
        Action onEvict)
    {
        if (package.Anchor?.RefKey is not { } key || PackageRefIndex.Find(treeRoot, key) is not { } furniture
            || FurnitureLookup.Of(furniture)?.Slots is not { Count: > 0 }) return PackageSeatOutcome.NoFurniture;
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        if (FurnitureLookup.SeatFor(furniture, puppet.GlobalPosition, slot => FurnitureOccupancy.Shared.IsFree(furnitureId, slot, occupant)) is not { } seat)
            return PackageSeatOutcome.NoSeat;
        FurnitureOccupancy.Shared.TryReserve(furnitureId, seat.Slot, occupant, onEvict);
        SeatSlot = seat.Slot;
        var clips = FurnitureClipSource.Prepare(puppet, furniture, slot: seat.Slot);
        _beforeSeat = puppet.GlobalTransform;
        var rotation = puppet.GlobalRotation;
        rotation.Y = (float)seat.Yaw;
        puppet.GlobalPosition = seat.Position;
        puppet.GlobalRotation = rotation;
        _furniture ??= FurniturePlayback.Ensure(puppet);
        var clip = clips != null && _furniture.Begin(clips) ? "furniture enter/loop/exit clips" : locomotion?.Request(pose) == true ? $"locomotion {pose} pose" : "none";
        var missing = clip == "furniture enter/loop/exit clips" ? "nothing" : clips == null ? "furniture clips (reason in the stub line above)" : "furniture clips (not loadable)";
        if (clip == "none") missing += $", locomotion {pose} clip";
        GD.Print($"[Package] {actorRefKey}: seated slot {seat.Slot} of {furniture.Name} by transform; animation={clip}; missing={missing}.");
        return PackageSeatOutcome.Seated;
    }

    internal void Restore(Node3D? puppet, ulong occupant, bool restoreTransform)
    {
        FurnitureOccupancy.Shared.Release(occupant);
        SeatSlot = -1;
        if (_beforeSeat is not { } back) return;
        _beforeSeat = null;
        if (restoreTransform && puppet != null) puppet.GlobalTransform = back;
    }

    internal void Reset(Node3D? puppet, ulong occupant, bool restoreTransform)
    {
        if (_furniture != null && GodotObject.IsInstanceValid(_furniture)) _furniture.Reset();
        Restore(puppet, occupant, restoreTransform);
        _seatPending = false;
    }
}
