using System;
using Godot;

namespace OpenCommonwealth;

public static class PlayTravelHost
{
    private sealed record Binding(
        object Owner,
        Func<string?> CurrentInteriorCell,
        Func<string?, bool> CanTravel,
        Func<string?, Transform3D, bool> TravelToCell);

    private static Binding? _active;

    public static bool HasActive => _active is not null;

    public static string? CurrentInteriorCell => _active?.CurrentInteriorCell();

    public static void Register(
        object owner,
        Func<string?> currentInteriorCell,
        Func<string?, bool> canTravel,
        Func<string?, Transform3D, bool> travelToCell)
    {
        _active = new Binding(owner, currentInteriorCell, canTravel, travelToCell);
    }

    public static void Unregister(object owner)
    {
        if (_active is not null && ReferenceEquals(_active.Owner, owner))
            _active = null;
    }

    public static bool CanTravel(string? cellKey) =>
        _active is { } active && active.CanTravel(cellKey);

    public static bool TryTravel(string? cellKey, Transform3D landing) =>
        _active is { } active && active.TravelToCell(cellKey, landing);
}
