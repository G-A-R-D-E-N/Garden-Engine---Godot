using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public enum PackageSeatOutcome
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
    private readonly OpenCommonwealth.Core.SeatHold<Node3D> _held = new();

    internal Action<Node3D>? Sat { get => _held.Sat; set => _held.Sat = value; }

    internal Action<Node3D>? Left { get => _held.Left; set => _held.Left = value; }

    internal bool ExitPending => _seatPending;

    internal int SeatSlot { get; private set; } = -1;

    internal static NpcLocoState SnapPose(FurnitureUse use) => use switch
    {
        FurnitureUse.Sit => NpcLocoState.Sit,
        FurnitureUse.Lay => NpcLocoState.Sleep,
        FurnitureUse.Workbench => NpcLocoState.Use,
        _ => NpcLocoState.Idle,
    };

    internal bool TryRequestExit()
    {
        if (_furniture is not null && GodotObject.IsInstanceValid(_furniture) && _furniture.State != FurnitureState.None)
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
        if (!_seatPending || (_furniture is not null && GodotObject.IsInstanceValid(_furniture) && _furniture.State != FurnitureState.None)) return false;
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
        Action onEvict) =>
        package.Anchor?.RefKey is { } key && PackageRefIndex.Find(treeRoot, key) is { } furniture
            ? TrySeat(puppet, furniture, actorRefKey, occupant, pose, locomotion, onEvict)
            : PackageSeatOutcome.NoFurniture;

    internal PackageSeatOutcome TrySeat(
        Node3D puppet,
        Node3D furniture,
        string actorRefKey,
        ulong occupant,
        NpcLocoState pose,
        NpcLocomotion? locomotion,
        Action onEvict,
        Action? onSnap = null)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(furniture)) return PackageSeatOutcome.NoFurniture;
        if (FurnitureLookup.Of(furniture)?.Slots is not { Count: > 0 } slots) return PackageSeatOutcome.NoFurniture;
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        var keywords = HasKeywordSlot(slots) ? FurnitureClipSource.ActorKeywords(puppet) : null;
        if (FurnitureLookup.SeatFor(furniture, puppet.GlobalPosition, slot => FurnitureOccupancy.Shared.IsFree(furnitureId, slot, occupant), actorKeywords: keywords) is not { } seat)
            return PackageSeatOutcome.NoSeat;
        onSnap?.Invoke();
        FurnitureOccupancy.Shared.TryReserve(furnitureId, seat.Slot, occupant, onEvict);
        SeatSlot = seat.Slot;
        var clips = FurnitureClipSource.Prepare(puppet, furniture, slot: seat.Slot);
        _beforeSeat = onSnap == null ? puppet.GlobalTransform : null;
        var seatPos = seat.Position;
        if (seatPos.Y > puppet.GlobalPosition.Y + 0.30f)
            seatPos.Y = puppet.GlobalPosition.Y;
        puppet.GlobalPosition = seatPos;
        puppet.GlobalRotation = new Vector3(0f, (float)seat.Yaw, 0f);
        if (_furniture is null || !GodotObject.IsInstanceValid(_furniture))
            _furniture = FurniturePlayback.Ensure(puppet);
        var playback = _furniture;
        var began = clips != null && _furniture.Begin(clips, onSnap != null);
        if (began) playback.WhenPosed(() =>
        {
            if (GodotObject.IsInstanceValid(playback))
                FurnitureOccupancy.Shared.JoinSync(furnitureId, slots.Count, occupant, playback.PlaySync);
        });
        var clip = began ? "furniture enter/loop/exit clips" : locomotion?.Request(pose) == true ? $"locomotion {pose} pose" : "none";
        var missing = clip == "furniture enter/loop/exit clips" ? "nothing" : clips == null ? "furniture clips (reason in the stub line above)" : "furniture clips (not loadable)";
        if (clip == "none" && NpcLocomotionStates.IsPose(pose)) missing += $", locomotion {pose} clip";
        GD.Print($"[Package] {actorRefKey}: seated slot {seat.Slot} of {furniture.Name} by transform; animation={clip}; missing={missing}.");
        _held.Take(furniture);
        return PackageSeatOutcome.Seated;
    }

    internal void Restore(Node3D? puppet, ulong occupant, bool restoreTransform, bool notify = true)
    {
        FurnitureOccupancy.Shared.Release(occupant);
        SeatSlot = -1;
        _held.Release(notify);
        if (_beforeSeat is not { } back) return;
        _beforeSeat = null;
        if (restoreTransform && puppet != null && GodotObject.IsInstanceValid(puppet)) puppet.GlobalTransform = back;
    }

    internal void Reset(Node3D? puppet, ulong occupant, bool restoreTransform, bool notify = true)
    {
        if (_furniture != null && GodotObject.IsInstanceValid(_furniture)) _furniture.Reset();
        Restore(puppet, occupant, restoreTransform, notify);
        _seatPending = false;
    }

    private static bool HasKeywordSlot(IReadOnlyList<FurnitureSlot> slots)
    {
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Keyword != null) return true;
        return false;
    }
}
