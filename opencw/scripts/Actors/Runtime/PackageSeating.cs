using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Furniture;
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

    internal string? HeldMarkerKey { get; private set; }

    internal int HeldSlot { get; private set; } = -1;

    internal PackageSeatOutcome TrySeat(
        Node3D puppet,
        Node treeRoot,
        ActivePackage package,
        SeatRequest request) =>
        package.Anchor?.RefKey is { } key && PackageRefIndex.Find(treeRoot, key) is { } furniture
            ? TrySeat(puppet, furniture, request)
            : PackageSeatOutcome.NoFurniture;

    internal readonly record struct SeatRequest(
        string ActorRefKey,
        ulong Occupant,
        NpcLocoState Pose,
        NpcLocomotion? Locomotion,
        Action OnEvict,
        Action? OnSnap = null);

    internal PackageSeatOutcome TrySeat(
        Node3D puppet,
        Node3D furniture,
        SeatRequest request)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(furniture)) return PackageSeatOutcome.NoFurniture;
        if (FurnitureLookup.Of(furniture)?.Slots is not { Count: > 0 } slots) return PackageSeatOutcome.NoFurniture;
        var furnitureId = FurnitureLookup.OccupancyKey(furniture);
        var markerKey = MarkerKeyOf(furniture, furnitureId);
        if (!TryClaimSeat(puppet, furniture, slots, furnitureId, markerKey, request, out var seat))
            return PackageSeatOutcome.NoSeat;
        ApplySeatPlayback(puppet, furniture, slots.Count, furnitureId, seat, request);
        _held.Take(furniture);
        return PackageSeatOutcome.Seated;
    }

    private bool TryClaimSeat(
        Node3D puppet,
        Node3D furniture,
        IReadOnlyList<FurnitureSlot> slots,
        ulong furnitureId,
        string markerKey,
        SeatRequest request,
        out (Vector3 Position, double Yaw, int Slot) seat)
    {
        seat = default;
        var keywords = HasKeywordSlot(slots) ? FurnitureClipSource.ActorKeywords(puppet) : null;
        if (FurnitureLookup.SeatFor(furniture, puppet.GlobalPosition, slot => IsSlotFree(furnitureId, markerKey, slot, request), actorKeywords: keywords) is not { } chosen)
            return false;
        if (!FurnitureReservationTable.Shared.Reserve(markerKey, chosen.Slot, request.ActorRefKey))
            return false;
        request.OnSnap?.Invoke();
        if (!FurnitureOccupancy.Shared.TryReserve(furnitureId, chosen.Slot, request.Occupant, request.OnEvict))
        {
            FurnitureReservationTable.Shared.Release(markerKey, chosen.Slot, request.ActorRefKey);
            return false;
        }
        SeatSlot = chosen.Slot;
        HeldMarkerKey = markerKey;
        HeldSlot = chosen.Slot;
        seat = chosen;
        return true;
    }

    private static bool IsSlotFree(ulong furnitureId, string markerKey, int slot, SeatRequest request) =>
        FurnitureOccupancy.Shared.IsFree(furnitureId, slot, request.Occupant)
        && FurnitureReservationTable.Shared.IsFree(markerKey, slot, request.ActorRefKey);

    private void ApplySeatPlayback(Node3D puppet, Node3D furniture, int slotCount, ulong furnitureId, (Vector3 Position, double Yaw, int Slot) seat, SeatRequest request)
    {
        var clips = FurnitureClipSource.Prepare(puppet, furniture, slot: seat.Slot);
        _beforeSeat = request.OnSnap == null ? puppet.GlobalTransform : null;
        var seatPos = seat.Position;
        if (seatPos.Y > puppet.GlobalPosition.Y + 0.30f) seatPos.Y = puppet.GlobalPosition.Y;
        puppet.GlobalPosition = seatPos;
        puppet.GlobalRotation = new Vector3(0f, (float)seat.Yaw, 0f);
        if (_furniture is null || !GodotObject.IsInstanceValid(_furniture))
            _furniture = FurniturePlayback.Ensure(puppet);
        var playback = _furniture;
        var began = clips != null && playback.Begin(clips, request.OnSnap != null);
        if (began) playback.WhenPosed(() =>
        {
            if (GodotObject.IsInstanceValid(playback))
                FurnitureOccupancy.Shared.JoinSync(furnitureId, slotCount, request.Occupant, playback.PlaySync);
        });
        LogSeatOutcome(request, furniture, seat.Slot, began, clips != null);
    }

    private static void LogSeatOutcome(SeatRequest request, Node3D furniture, int slot, bool began, bool hasClips)
    {
        var clip = began ? "furniture enter/loop/exit clips" : request.Locomotion?.Request(request.Pose) == true ? $"locomotion {request.Pose} pose" : "none";
        var missing = clip == "furniture enter/loop/exit clips" ? "nothing" : !hasClips ? "furniture clips (reason in the stub line above)" : "furniture clips (not loadable)";
        if (clip == "none" && NpcLocomotionStates.IsPose(request.Pose)) missing += $", locomotion {request.Pose} clip";
        GD.Print($"[Package] {request.ActorRefKey}: seated slot {slot} of {furniture.Name} by transform; animation={clip}; missing={missing}.");
    }

    internal void Restore(Node3D? puppet, ulong occupant, bool restoreTransform, bool notify = true)
    {
        FurnitureOccupancy.Shared.Release(occupant);
        ReleaseReservation(null);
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

    private void ReleaseReservation(string? actorRefKey)
    {
        if (HeldMarkerKey is not { } marker || HeldSlot < 0)
            return;
        if (actorRefKey is null)
            FurnitureReservationTable.Shared.Release(marker, HeldSlot);
        else
            FurnitureReservationTable.Shared.Release(marker, HeldSlot, actorRefKey);
        HeldMarkerKey = null;
        HeldSlot = -1;
    }

    private static string MarkerKeyOf(Node3D furniture, ulong furnitureId)
    {
        if (furniture.HasMeta("fo4_form_key"))
        {
            using var meta = furniture.GetMeta("fo4_form_key");
            var text = meta.AsString();
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return furnitureId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool HasKeywordSlot(IReadOnlyList<FurnitureSlot> slots)
    {
        for (int i = 0; i < slots.Count; i++)
            if (slots[i].Keyword != null) return true;
        return false;
    }
}
