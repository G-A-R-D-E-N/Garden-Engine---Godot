using System;
using Godot;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public enum PlayTravelCause
{
    Door,
    Teleport,
    Restore,
}

public static class PlayTravelHost
{
    private sealed record Binding(
        object Owner,
        Func<string?> CurrentInteriorCell,
        Func<string?, bool> CanTravel,
        Func<string?, Transform3D, bool> TravelToCell);

    private static Binding? _active;
    private static (object Owner, Func<Transform3D, bool> Relocate)? _exteriorRelocator;
    private static (object Owner, Func<Node3D, string?, bool> Intercept)? _seamlessDoorIntercept;
    private static Action<bool>? _arrival;
    private static Action<bool>? _nextArrival;
    private static bool _queuedLast;
    private static bool _traveling;

    private static (object Owner, string? Home, string? Current)? _world;

    public static bool HasActive => _active is not null;

    public static bool IsTraveling => _traveling;

    public static PlayTravelCause Cause { get; private set; }

    public static string? CurrentWorld => _world?.Current;

    public static string? HomeWorld => _world?.Home;

    public static bool AwayFromHome => IsOtherWorld(HomeWorld);

    public static void BindWorld(object owner, string? world) =>
        _world = (owner, _world is { } bound && ReferenceEquals(bound.Owner, owner) ? bound.Home : world, world);

    public static bool IsOtherWorld(string? world) =>
        world is not null && CurrentWorld is { } here && !PlayTravelRouter.KeysEqual(here, world);
    public static Vector3? ExteriorDeparture { get; set; }

    public static string? CurrentInteriorCell => _active?.CurrentInteriorCell();

    public static Vector3 TravelStart(Vector3 player) =>
        CurrentInteriorCell is not null && ExteriorDeparture is { } departed ? departed : player;

    public static void Register(
        object owner,
        Func<string?> currentInteriorCell,
        Func<string?, bool> canTravel,
        Func<string?, Transform3D, bool> travelToCell)
    {
        _active = new Binding(owner, currentInteriorCell, canTravel, travelToCell);
    }

    public static void RegisterExteriorRelocator(object owner, Func<Transform3D, bool> relocate)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(relocate);
        _exteriorRelocator = (owner, relocate);
    }

    public static void RegisterSeamlessDoorIntercept(object owner, Func<Node3D, string?, bool> intercept)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(intercept);
        if (_seamlessDoorIntercept is { } held && !ReferenceEquals(held.Owner, owner)
            && (held.Owner is not GodotObject live || GodotObject.IsInstanceValid(live)))
        {
            GD.PushWarning("PlayTravelHost: a seamless door intercept is already registered; the second owner is refused.");
            return;
        }
        _seamlessDoorIntercept = (owner, intercept);
    }

    public static void Unregister(object owner)
    {
        if (_active is not null && ReferenceEquals(_active.Owner, owner))
        {
            _active = null;
            _traveling = false;
            _arrival = null;
            _nextArrival = null;
            _queuedLast = false;
        }
        if (_world is { } world && ReferenceEquals(world.Owner, owner))
            _world = null;
        if (_exteriorRelocator is { } relocator && ReferenceEquals(relocator.Owner, owner))
            _exteriorRelocator = null;
        if (_seamlessDoorIntercept is { } intercept && ReferenceEquals(intercept.Owner, owner))
            _seamlessDoorIntercept = null;
    }

    public static bool TrySeamlessDoorIntercept(Node3D door, string? cellKey) =>
        _seamlessDoorIntercept is { } intercept && intercept.Intercept(door, cellKey);

    public static bool CanTravel(string? cellKey) =>
        _active is { } active && active.CanTravel(cellKey);

    public static bool TryTravel(string? cellKey, Transform3D landing, Action<bool>? arrived = null,
        PlayTravelCause cause = PlayTravelCause.Door)
    {
        if (_active is not { } active) return false;
        Cause = cause;
        _nextArrival = arrived;
        _queuedLast = false;
        bool accepted;
        try
        {
            accepted = active.TravelToCell(cellKey, landing);
        }
        finally
        {
            Cause = PlayTravelCause.Door;
            _nextArrival = null;
        }
        if (!accepted)
        {
            _queuedLast = false;
            return false;
        }
        if (_queuedLast)
        {
            _queuedLast = false;
            return true;
        }
        _traveling = true;
        _arrival = arrived;
        return true;
    }

    internal static Action<bool>? TakeQueuedArrival()
    {
        _queuedLast = true;
        var pending = _nextArrival;
        _nextArrival = null;
        return pending;
    }

    internal static void BeginQueuedArrival(Action<bool>? arrived)
    {
        _traveling = true;
        if (_arrival is null)
            _arrival = arrived;
    }

    public static void CompleteArrival(bool arrived)
    {
        _traveling = false;
        var done = _arrival;
        _arrival = null;
        done?.Invoke(arrived);
    }

    public static bool TryRelocateExterior(Transform3D landing) =>
        _exteriorRelocator is { } relocator && relocator.Relocate(landing);
}
