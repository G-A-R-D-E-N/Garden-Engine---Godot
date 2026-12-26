using Radicle.Interop;

namespace OpenCommonwealth.Services;

public sealed record FurnitureSlot(int Index, double X, double Y, double Z, double Heading, FurnitureMarkerSides Sides, FormKey? Keyword);

public readonly record struct SeatPose(double X, double Y, double Z, double Yaw);

public static class FurnitureSlots
{
    public const string PlayerKeywordEditorId = "PlayerKeyword";
    private static readonly int InteractionPoints = System.Numerics.BitOperations.PopCount((uint)FurnitureMarkerFlag.InteractionPointMask);
    private const FurnitureMarkerSides SideBits = FurnitureMarkerSides.Front | FurnitureMarkerSides.Rear | FurnitureMarkerSides.Right | FurnitureMarkerSides.Left | FurnitureMarkerSides.Other;
    private const ushort DisabledSideBits = (ushort)(FurnitureEntryTypes.Front | FurnitureEntryTypes.Behind | FurnitureEntryTypes.Right | FurnitureEntryTypes.Left);
    public const double MaxSeatDistance = 3.0;

    // Invariant: returns the first index with the smallest squared distance under maxDistance squared, else -1.
    public static int Nearest(IReadOnlyList<double> distancesSquared, Func<int, bool>? free = null, double maxDistance = MaxSeatDistance)
    {
        var best = -1;
        var nearest = maxDistance * maxDistance;
        for (var i = 0; i < distancesSquared.Count; i++)
        {
            if (distancesSquared[i] >= nearest || free != null && !free(i)) continue;
            nearest = distancesSquared[i];
            best = i;
        }
        return best;
    }

    public static int Pick(IReadOnlyList<FurnitureSlot> slots, IReadOnlyList<double> distancesSquared, Func<int, bool> free, Func<FormKey, bool> carries, double maxDistance = MaxSeatDistance)
    {
        if (Nearest(distancesSquared, maxDistance: maxDistance) < 0) return -1;
        var own = Nearest(distancesSquared, i => slots[i].Keyword is { } keyword && carries(keyword) && free(i), double.PositiveInfinity);
        return own >= 0 ? own : Nearest(distancesSquared, i => slots[i].Keyword is null && free(i), maxDistance);
    }

    // Requires: markerParams row i pairs with MNAM bit i and with the ENAM marker index i; bits 22..31 of MNAM are flags, not points.
    public static IReadOnlyList<FurnitureSlot> From(uint? markerFlags, IReadOnlyList<FurnitureMarkerParam> markerParams, IReadOnlyList<FurnitureMarkerSlot> disabledPoints)
    {
        var slots = new List<FurnitureSlot>();
        for (var i = 0; i < markerParams.Count; i++)
        {
            if (markerFlags is { } flags && (i >= InteractionPoints || (flags >> i & 1) == 0)) continue;
            var row = markerParams[i];
            var sides = row.Sides & SideBits;
            foreach (var marker in disabledPoints)
                if (marker.Index == i && marker.DisabledEntryPoints is { } disabled)
                    sides &= ~(FurnitureMarkerSides)(disabled & DisabledSideBits);
            slots.Add(new FurnitureSlot(i, row.Offset.X, row.Offset.Y, row.Offset.Z, row.RotationZ, sides, row.Keyword));
        }
        return slots;
    }

    public static FurnitureSlot? FindByIndex(IReadOnlyList<FurnitureSlot>? slots, int rawIndex)
    {
        if (slots is null || rawIndex < 0) return null;
        for (var i = 0; i < slots.Count; i++)
            if (slots[i].Index == rawIndex) return slots[i];
        return null;
    }

    public static FurnitureMarkerSides SidesFor(IReadOnlyList<FurnitureSlot>? slots, int rawIndex) =>
        FindByIndex(slots, rawIndex)?.Sides ?? FurnitureMarkerSides.None;

    // Invariant: Godot yaw is minus the FO4 heading, matching Fo4Rotation.
    public static SeatPose Local(FurnitureSlot slot)
    {
        var k = WorldScale.Fo4ToGodot;
        return new SeatPose(slot.X * k, slot.Z * k, -slot.Y * k, -slot.Heading);
    }

    private static readonly (FurnitureMarkerSides Side, double LocalX, double LocalZ)[] ExitSideOffsets =
    [
        (FurnitureMarkerSides.Front, 0.0, -0.75),
        (FurnitureMarkerSides.Left, -0.75, 0.0),
        (FurnitureMarkerSides.Right, 0.75, 0.0),
        (FurnitureMarkerSides.Rear, 0.0, 0.75),
    ];

    public static (double X, double Z)? PickExitOffset(
        FurnitureSlot slot,
        double seatYaw,
        Func<double, double, bool> isClear)
    {
        double sin = Math.Sin(seatYaw);
        double cos = Math.Cos(seatYaw);
        for (int i = 0; i < ExitSideOffsets.Length; i++)
        {
            var (side, lx, lz) = ExitSideOffsets[i];
            if ((slot.Sides & side) == 0) continue;
            double wx = lx * cos + lz * sin;
            double wz = -lx * sin + lz * cos;
            if (isClear(wx, wz)) return (wx, wz);
        }
        return null;
    }

    public static bool HasAnyExitSide(FurnitureSlot slot) =>
        (slot.Sides & (FurnitureMarkerSides.Front | FurnitureMarkerSides.Rear | FurnitureMarkerSides.Left | FurnitureMarkerSides.Right)) != 0;
}
