using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Navigation;

namespace OpenCommonwealth.Services.Companions;

/// <summary>
/// Describes a single seat on a drivable car, Vertibird, or boat for automatic squad boarding.
/// </summary>
public readonly record struct SquadVehicleSeat(
    int SeatIndex,
    SquadVehicleSeatRole Role,
    Vector3 LocalOffset,
    bool HasDoorGun,
    bool IsOccupied);

/// <summary>
/// Planned seat assignment pairing one squadmate with a vehicle seat.
/// </summary>
public sealed record SquadSeatAssignment(
    string MemberRefKey,
    string MountKey,
    int SeatIndex,
    SquadVehicleSeatRole Role,
    Vector3 LocalOffset,
    bool HasDoorGun);

/// <summary>
/// Thin contract decoupling pure squad boarding logic from concrete vehicle runtime classes.
/// Ready to bind directly to <c>IDriveableVehicle</c> / <c>PlayerVehicleCoordinator</c> once merged.
/// </summary>
public interface ISquadVehicleAdapter
{
    string MountKey { get; }
    bool IsVertibird { get; }
    IReadOnlyList<SquadVehicleSeat> GetSeats();
    string? OccupantKeyOf(int seatIndex);
    void SetSeatOccupant(int seatIndex, string? npcRefKey);
}

/// <summary>
/// Assigns active squadmates to gunner, co-pilot, and passenger seats in priority order
/// without stealing the player's driver seat, and synchronizes mounts with <see cref="ActorMountState"/>.
/// </summary>
public static class SquadVehicleBoarding
{
    public const string NpcSeatPrefix = "npc:";

    public static string FormatSeatOccupantId(string refKey) =>
        string.IsNullOrWhiteSpace(refKey) ? string.Empty : NpcSeatPrefix + refKey;

    public static IReadOnlyList<SquadSeatAssignment> PlanSeatAssignments(
        IReadOnlyList<SquadMemberEntry> squadMembers,
        string mountKey,
        IReadOnlyList<SquadVehicleSeat> seats,
        bool includeDriverSeat = false,
        int playerDriverSeatIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(squadMembers);
        ArgumentNullException.ThrowIfNull(seats);
        if (string.IsNullOrWhiteSpace(mountKey) || squadMembers.Count == 0 || seats.Count == 0)
            return Array.Empty<SquadSeatAssignment>();

        var freeSeats = new List<SquadVehicleSeat>();
        for (var i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            if (seat.IsOccupied) continue;
            if (!includeDriverSeat && seat.SeatIndex == playerDriverSeatIndex) continue;
            freeSeats.Add(seat);
        }
        if (freeSeats.Count == 0) return Array.Empty<SquadSeatAssignment>();

        // Sort eligible members: standing aggressive/combat humans take gunner seats first; Dogmeat takes passenger last.
        var orderedMembers = squadMembers
            .Where(m => !(m.Telemetry?.IsDowned ?? false))
            .OrderBy(m => m.IsDogmeat ? 2 : m.Engagement == SquadEngagementMode.Aggressive ? 0 : 1)
            .ThenBy(m => m.Role == SquadRole.Leader ? 0 : 1)
            .ToArray();

        var assigned = new List<SquadSeatAssignment>(Math.Min(orderedMembers.Length, freeSeats.Count));
        var takenSeatIndices = new HashSet<int>();

        for (var i = 0; i < orderedMembers.Length; i++)
        {
            var member = orderedMembers[i];
            var picked = PickBestSeat(member, freeSeats, takenSeatIndices);
            if (picked is not { } seat) break;
            takenSeatIndices.Add(seat.SeatIndex);
            assigned.Add(new SquadSeatAssignment(
                MemberRefKey: member.RefKey,
                MountKey: mountKey,
                SeatIndex: seat.SeatIndex,
                Role: seat.Role,
                LocalOffset: seat.LocalOffset,
                HasDoorGun: seat.HasDoorGun));
        }
        return assigned;
    }

    public static IReadOnlyList<SquadSeatAssignment> BoardSquad(
        SquadRoster roster,
        SquadOwner owner,
        ISquadVehicleAdapter vehicle,
        ActorMountState mountState,
        double nowSeconds,
        bool includeDriverSeat = false,
        int playerDriverSeatIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(vehicle);
        ArgumentNullException.ThrowIfNull(mountState);
        if (!roster.Config.Enabled || !roster.Config.AutoBoardVehicles)
            return Array.Empty<SquadSeatAssignment>();

        var members = roster.MembersFor(owner);
        var plan = PlanSeatAssignments(members, vehicle.MountKey, vehicle.GetSeats(), includeDriverSeat, playerDriverSeatIndex);
        for (var i = 0; i < plan.Count; i++)
        {
            var item = plan[i];
            var seatName = $"seat_{item.SeatIndex}_{item.Role}";
            if (!mountState.Mount(
                    riderKey: item.MemberRefKey,
                    mountKey: item.MountKey,
                    seatKey: seatName,
                    isPlayer: false,
                    localSeatOffset: item.LocalOffset,
                    nowSeconds: nowSeconds,
                    isVertibird: vehicle.IsVertibird))
                continue;
            vehicle.SetSeatOccupant(item.SeatIndex, FormatSeatOccupantId(item.MemberRefKey));
            roster.SetVehicleSeat(item.MemberRefKey, item.MountKey, item.SeatIndex, item.Role);
        }
        return plan;
    }

    public static int DismountSquad(
        SquadRoster roster,
        SquadOwner owner,
        string mountKey,
        ISquadVehicleAdapter? vehicle,
        ActorMountState mountState)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(mountState);
        var members = roster.MembersFor(owner);
        var count = 0;
        for (var i = 0; i < members.Count; i++)
        {
            var member = members[i];
            if (!string.Equals(member.VehicleMountKey, mountKey, StringComparison.OrdinalIgnoreCase))
                continue;
            mountState.Dismount(member.RefKey);
            if (vehicle is not null && member.VehicleSeatIndex >= 0)
                vehicle.SetSeatOccupant(member.VehicleSeatIndex, null);
            roster.SetVehicleSeat(member.RefKey, null, -1, SquadVehicleSeatRole.Passenger);
            count++;
        }
        return count;
    }

    private static SquadVehicleSeat? PickBestSeat(
        SquadMemberEntry member,
        List<SquadVehicleSeat> freeSeats,
        HashSet<int> takenSeatIndices)
    {
        SquadVehicleSeat? best = null;
        var bestScore = int.MinValue;
        for (var i = 0; i < freeSeats.Count; i++)
        {
            var seat = freeSeats[i];
            if (takenSeatIndices.Contains(seat.SeatIndex)) continue;
            var score = ScoreSeat(member, seat);
            if (score > bestScore)
            {
                bestScore = score;
                best = seat;
            }
        }
        return best;
    }

    private static int ScoreSeat(SquadMemberEntry member, SquadVehicleSeat seat)
    {
        if (member.IsDogmeat)
        {
            if (seat.Role == SquadVehicleSeatRole.Passenger && !seat.HasDoorGun) return 100;
            if (seat.Role == SquadVehicleSeatRole.CoPilot) return 60;
            return seat.HasDoorGun ? 5 : 40;
        }
        if (seat.HasDoorGun || seat.Role == SquadVehicleSeatRole.Gunner)
            return member.Engagement == SquadEngagementMode.Aggressive ? 120 : 95;
        if (seat.Role == SquadVehicleSeatRole.CoPilot)
            return member.Role == SquadRole.Leader ? 110 : 80;
        if (seat.Role == SquadVehicleSeatRole.Passenger)
            return 70;
        return 10;
    }
}
