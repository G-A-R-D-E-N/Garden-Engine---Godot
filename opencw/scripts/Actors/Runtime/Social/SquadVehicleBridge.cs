using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Ui.Hud;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

/// <summary>
/// Runtime bridge synchronizing active squadmates with <see cref="ActorMountState"/> and any
/// vehicle exposing <see cref="ISquadVehicleAdapter"/> (cars, Vertibirds, boats).
/// Once the Drivable Vehicles branch lands, <see cref="PlayerVehicleCoordinator"/> can bind
/// its EnteredVehicle/ExitedVehicle events straight to <see cref="OnPlayerEnteredVehicle"/>
/// and <see cref="OnPlayerExitedVehicle"/>.
/// </summary>
public static class SquadVehicleBridge
{
    private static readonly Dictionary<string, ISquadVehicleAdapter> ActiveAdapters =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class DriveableVehicleSquadAdapter : ISquadVehicleAdapter
    {
        private readonly IDriveableVehicle _vehicle;
        private readonly int _playerSeatIndex;
        private readonly Dictionary<int, string?> _occupants = new();

        public DriveableVehicleSquadAdapter(IDriveableVehicle vehicle, int playerSeatIndex)
        {
            _vehicle = vehicle;
            _playerSeatIndex = playerSeatIndex;
            MountKey = ResolveMountKey(vehicle);
            var existing = vehicle.CaptureNetSnapshot().SeatOccupants;
            if (existing is not null)
            {
                for (var i = 0; i < existing.Length && i < vehicle.SeatCount; i++)
                {
                    if (!string.IsNullOrEmpty(existing[i]))
                        _occupants[i] = existing[i];
                }
            }
            if (playerSeatIndex >= 0 && playerSeatIndex < vehicle.SeatCount)
                _occupants[playerSeatIndex] = "player";
        }

        public string MountKey { get; }
        public bool IsVertibird => _vehicle.Spec.Domain == VehicleDomain.Vtol;

        public IReadOnlyList<SquadVehicleSeat> GetSeats()
        {
            var count = Math.Max(0, _vehicle.SeatCount);
            var hasDoorGun = !string.IsNullOrEmpty(ActorMountState.Current.DoorGunOf(MountKey));
            var list = new List<SquadVehicleSeat>(count);
            for (var i = 0; i < count; i++)
            {
                var role = i == 0
                    ? SquadVehicleSeatRole.Driver
                    : i == 1
                        ? SquadVehicleSeatRole.CoPilot
                        : hasDoorGun
                            ? SquadVehicleSeatRole.Gunner
                            : SquadVehicleSeatRole.Passenger;
                var occupied = i == _playerSeatIndex
                    || (_occupants.TryGetValue(i, out var who) && !string.IsNullOrEmpty(who));
                var world = _vehicle.GetSeatWorldPosition(i);
                var local = GodotObject.IsInstanceValid(_vehicle.Node) ? _vehicle.Node.ToLocal(world) : Vector3.Zero;
                list.Add(new SquadVehicleSeat(
                    SeatIndex: i,
                    Role: role,
                    LocalOffset: new System.Numerics.Vector3((float)local.X, (float)local.Y, (float)local.Z),
                    HasDoorGun: i >= 2 && hasDoorGun,
                    IsOccupied: occupied));
            }
            return list;
        }

        public string? OccupantKeyOf(int seatIndex) => _occupants.GetValueOrDefault(seatIndex);

        public void SetSeatOccupant(int seatIndex, string? npcRefKey) => _occupants[seatIndex] = npcRefKey;
    }

    public static string ResolveMountKey(IDriveableVehicle vehicle)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        return !string.IsNullOrWhiteSpace(vehicle.VehicleNetId)
            ? vehicle.VehicleNetId
            : $"{vehicle.CatalogKey}:{vehicle.Node.GetInstanceId()}";
    }

    public static IReadOnlyList<SquadSeatAssignment> OnPlayerEnteredVehicle(IDriveableVehicle vehicle, int playerSeatIndex)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        if (!GodotObject.IsInstanceValid(vehicle.Node)) return Array.Empty<SquadSeatAssignment>();
        var adapter = new DriveableVehicleSquadAdapter(vehicle, playerSeatIndex);
        return OnPlayerEnteredVehicle(
            adapter,
            SquadOwner.Local,
            nowSeconds: Time.GetTicksMsec() / 1000.0,
            includeDriverSeat: false,
            playerDriverSeatIndex: playerSeatIndex);
    }

    public static int OnPlayerExitedVehicle(IDriveableVehicle vehicle, Vector3 safeExitOrigin, float yawRadians)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        return OnPlayerExitedVehicle(ResolveMountKey(vehicle), SquadOwner.Local, safeExitOrigin, yawRadians);
    }

    public static void SyncActiveVehicleSeats(IDriveableVehicle vehicle)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        if (!GodotObject.IsInstanceValid(vehicle.Node)) return;
        var mountKey = ResolveMountKey(vehicle);
        SyncSeatedTransforms((key, seatIndex) =>
            string.Equals(key, mountKey, StringComparison.OrdinalIgnoreCase) && seatIndex >= 0 && seatIndex < vehicle.SeatCount
                ? vehicle.GetSeatGlobalTransform(seatIndex)
                : null);
    }

    public static IReadOnlyList<SquadSeatAssignment> OnPlayerEnteredVehicle(
        ISquadVehicleAdapter adapter,
        SquadOwner owner,
        double nowSeconds = 0.0,
        bool includeDriverSeat = false,
        int playerDriverSeatIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ActiveAdapters[adapter.MountKey] = adapter;
        var assigned = SquadVehicleBoarding.BoardSquad(
            SquadRoster.Current,
            owner,
            adapter,
            ActorMountState.Current,
            nowSeconds,
            includeDriverSeat,
            playerDriverSeatIndex);

        if (assigned.Count > 0)
            SettlerWorkshopPort.Current.PostInfoToast(assigned.Count == 1
                ? "1 squadmate boarded the vehicle."
                : $"{assigned.Count} squadmates boarded the vehicle.");
        return assigned;
    }

    public static int OnPlayerExitedVehicle(string mountKey, SquadOwner owner, Vector3 safeExitOrigin, float yawRadians)
    {
        if (string.IsNullOrWhiteSpace(mountKey)) return 0;
        ActiveAdapters.TryGetValue(mountKey, out var adapter);
        var members = SquadRoster.Current.MembersFor(owner);
        var dismounted = SquadVehicleBoarding.DismountSquad(
            SquadRoster.Current, owner, mountKey, adapter, ActorMountState.Current);
        ActiveAdapters.Remove(mountKey);

        if (dismounted <= 0) return 0;
        var slot = 0;
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (!string.Equals(m.VehicleMountKey, mountKey, StringComparison.OrdinalIgnoreCase)) continue;
            var actor = ActorRegistry.Find(m.RefKey)?.Node;
            if (actor is null || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree()) continue;
            var offset = SquadDoorwayYield.FormationOffset(
                SquadRoster.Current.Formation, slot++, dismounted, yawRadians, baseSpacingMeters: 1.6f);
            actor.GlobalPosition = safeExitOrigin + new Vector3(offset.X, 0f, offset.Z);
        }
        return dismounted;
    }

    public static void SyncSeatedTransforms(Func<string, int, Transform3D?> seatTransformLookup)
    {
        ArgumentNullException.ThrowIfNull(seatTransformLookup);
        var members = SquadRoster.Current.Members;
        for (var i = 0; i < members.Count; i++)
        {
            var m = members[i];
            if (string.IsNullOrEmpty(m.VehicleMountKey) || m.VehicleSeatIndex < 0) continue;
            if (seatTransformLookup(m.VehicleMountKey, m.VehicleSeatIndex) is not { } seatXform) continue;
            var actor = ActorRegistry.Find(m.RefKey)?.Node;
            if (actor is null || !GodotObject.IsInstanceValid(actor) || !actor.IsInsideTree()) continue;
            actor.GlobalTransform = seatXform;
        }
    }

    public static bool TryFireGunnerDoorGun(string memberRefKey, Vector3 aimDirection)
    {
        var dir = new System.Numerics.Vector3((float)aimDirection.X, (float)aimDirection.Y, (float)aimDirection.Z);
        return ActorMountState.Current.RecordDoorGunShot(memberRefKey, dir, out _);
    }

    public static void Clear() => ActiveAdapters.Clear();
}
