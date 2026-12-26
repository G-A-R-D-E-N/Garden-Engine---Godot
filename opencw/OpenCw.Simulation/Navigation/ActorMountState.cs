using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Navigation;

public enum ActorFlightPhase
{
    Grounded = 0,
    TakingOff = 1,
    Cruising = 2,
    Hovering = 3,
    Landing = 4,
}

public sealed record ActorMountEntry(
    string RiderKey,
    string MountKey,
    string? SeatKey,
    bool IsPlayer,
    Vector3 LocalSeatOffset,
    double MountedAtSeconds);

public sealed record DoorGunFireEvent(
    string RiderKey,
    string MountKey,
    string WeaponKey,
    Vector3 AimDirection);

public sealed record VertibirdRouteStep(
    Vector3 Position,
    float YawRadians,
    float PitchRadians,
    float RollRadians,
    ActorFlightPhase Phase,
    bool Arrived);

public sealed class VertibirdTravelRoute
{
    public const float DefaultCruiseAltitudeMeters = 45f;
    public const float DefaultCruiseSpeedMetersPerSecond = 28f;
    public const float TakeoffReachMeters = 3f;
    public const float CruiseReachMeters = 6f;
    public const float LandingReachMeters = 0.5f;

    public string MountKey { get; }
    public Vector3 Origin { get; }
    public Vector3 Destination { get; }
    public float CruiseAltitudeMeters { get; }
    public float SpeedMetersPerSecond { get; }
    public IReadOnlyList<Vector3> Waypoints { get; }
    public int WaypointIndex { get; private set; }
    public Vector3 CurrentPosition { get; private set; }
    public float CurrentYawRadians { get; private set; }
    public float CurrentPitchRadians { get; private set; }
    public float CurrentRollRadians { get; private set; }
    public ActorFlightPhase Phase { get; private set; } = ActorFlightPhase.TakingOff;
    public bool Arrived { get; private set; }

    public VertibirdTravelRoute(
        string mountKey,
        Vector3 origin,
        Vector3 destination,
        float speedMetersPerSecond = DefaultCruiseSpeedMetersPerSecond,
        float cruiseAltitudeMeters = DefaultCruiseAltitudeMeters,
        IReadOnlyList<Vector3>? intermediateWaypoints = null)
    {
        MountKey = mountKey;
        Origin = origin;
        Destination = destination;
        SpeedMetersPerSecond = float.IsFinite(speedMetersPerSecond) && speedMetersPerSecond > 0f
            ? speedMetersPerSecond
            : DefaultCruiseSpeedMetersPerSecond;
        CruiseAltitudeMeters = float.IsFinite(cruiseAltitudeMeters) && cruiseAltitudeMeters > 0f
            ? cruiseAltitudeMeters
            : DefaultCruiseAltitudeMeters;

        float cruiseY = MathF.Max(origin.Y, destination.Y) + CruiseAltitudeMeters;
        var list = new List<Vector3> { new(origin.X, cruiseY, origin.Z) };
        if (intermediateWaypoints is not null)
        {
            for (int i = 0; i < intermediateWaypoints.Count; i++)
            {
                var wp = intermediateWaypoints[i];
                list.Add(new Vector3(wp.X, MathF.Max(wp.Y, cruiseY), wp.Z));
            }
        }
        list.Add(new Vector3(destination.X, cruiseY, destination.Z));
        list.Add(destination);
        Waypoints = list;
        CurrentPosition = origin;
        var dx = destination.X - origin.X;
        var dz = destination.Z - origin.Z;
        if (dx * dx + dz * dz > 1e-4f)
            CurrentYawRadians = MathF.Atan2(-dx, -dz);
    }

    private VertibirdTravelRoute(VertibirdTravelRoute other)
    {
        MountKey = other.MountKey;
        Origin = other.Origin;
        Destination = other.Destination;
        CruiseAltitudeMeters = other.CruiseAltitudeMeters;
        SpeedMetersPerSecond = other.SpeedMetersPerSecond;
        Waypoints = new List<Vector3>(other.Waypoints);
        WaypointIndex = other.WaypointIndex;
        CurrentPosition = other.CurrentPosition;
        CurrentYawRadians = other.CurrentYawRadians;
        CurrentPitchRadians = other.CurrentPitchRadians;
        CurrentRollRadians = other.CurrentRollRadians;
        Phase = other.Phase;
        Arrived = other.Arrived;
    }

    internal VertibirdTravelRoute Clone() => new(this);

    public VertibirdRouteStep Step(float deltaSeconds, float? groundHeight = null)
    {
        if (Arrived || Waypoints.Count == 0)
        {
            Arrived = true;
            Phase = ActorFlightPhase.Grounded;
            return new VertibirdRouteStep(CurrentPosition, CurrentYawRadians, 0f, 0f, Phase, true);
        }

        float dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        if (dt <= 0f)
            return new VertibirdRouteStep(CurrentPosition, CurrentYawRadians, CurrentPitchRadians, CurrentRollRadians, Phase, false);

        int lastIndex = Waypoints.Count - 1;
        bool isTakeoff = WaypointIndex == 0;
        bool isLanding = WaypointIndex >= lastIndex;

        var target = Waypoints[Math.Min(WaypointIndex, lastIndex)];
        float minAltitude = !isLanding && groundHeight is { } g && float.IsFinite(g) ? g + 8f : float.NegativeInfinity;
        if (target.Y < minAltitude) target.Y = minAltitude;

        float reach = SpeedMetersPerSecond * dt;
        if (isTakeoff) reach *= 0.65f;
        else if (isLanding) reach *= 0.45f;

        var offset = target - CurrentPosition;
        float dist = offset.Length();
        float reachThreshold = isTakeoff ? TakeoffReachMeters : (isLanding ? LandingReachMeters : CruiseReachMeters);

        Vector3 nextPos;
        if (!float.IsFinite(dist) || dist <= reachThreshold || dist <= reach)
        {
            nextPos = target;
            if (isLanding)
            {
                Arrived = true;
                Phase = ActorFlightPhase.Grounded;
                CurrentPosition = nextPos;
                CurrentPitchRadians = 0f;
                CurrentRollRadians = 0f;
                return new VertibirdRouteStep(CurrentPosition, CurrentYawRadians, 0f, 0f, Phase, true);
            }
            WaypointIndex++;
            Phase = WaypointIndex >= lastIndex ? ActorFlightPhase.Landing : ActorFlightPhase.Cruising;
        }
        else
        {
            nextPos = CurrentPosition + offset * (reach / dist);
            if (!isLanding && nextPos.Y < minAltitude) nextPos.Y = minAltitude;
            Phase = isTakeoff ? ActorFlightPhase.TakingOff : (isLanding ? ActorFlightPhase.Landing : ActorFlightPhase.Cruising);
        }

        var moved = nextPos - CurrentPosition;
        float horizSq = moved.X * moved.X + moved.Z * moved.Z;
        float prevYaw = CurrentYawRadians;
        if (horizSq > 1e-6f)
            CurrentYawRadians = MathF.Atan2(-moved.X, -moved.Z);

        float horizDist = MathF.Sqrt(horizSq);
        float targetPitch = horizDist > 1e-3f ? Math.Clamp(MathF.Atan2(moved.Y, horizDist), -0.45f, 0.45f) : 0f;
        float deltaYaw = WrapAngleRadians(CurrentYawRadians - prevYaw);
        float targetRoll = isLanding ? 0f : Math.Clamp(-(deltaYaw / dt) * 0.45f, -0.5f, 0.5f);
        float smooth = Math.Clamp(dt * 4f, 0f, 1f);
        CurrentPitchRadians += (targetPitch - CurrentPitchRadians) * smooth;
        CurrentRollRadians += (targetRoll - CurrentRollRadians) * smooth;
        CurrentPosition = nextPos;

        return new VertibirdRouteStep(CurrentPosition, CurrentYawRadians, CurrentPitchRadians, CurrentRollRadians, Phase, false);
    }

    internal static float WrapAngleRadians(float radians)
    {
        if (!float.IsFinite(radians)) return 0f;
        float twoPi = MathF.PI * 2f;
        float wrapped = (radians + MathF.PI) % twoPi;
        if (wrapped < 0f) wrapped += twoPi;
        return wrapped - MathF.PI;
    }
}

public sealed record ActorMountSnapshot(
    IReadOnlyDictionary<string, ActorMountEntry> RidersByKey,
    IReadOnlyDictionary<string, string> DoorGuns,
    IReadOnlyDictionary<string, bool> AllowFlying,
    IReadOnlyDictionary<string, ActorFlightPhase> FlightPhases,
    IReadOnlyDictionary<string, VertibirdTravelRoute> TravelRoutes,
    string? LastPlayerMountKey);

public sealed class ActorMountState
{
    public static ActorMountState Current { get; } = new();

    private readonly ConcurrentDictionary<string, ActorMountEntry> _ridersByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HashSet<string>> _ridersByMount = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _doorGuns = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _allowFlying = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ActorFlightPhase> _flightPhases = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, VertibirdTravelRoute> _travelRoutes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _mountLock = new();
    private string? _lastPlayerMountKey;

    public string? LastPlayerMountKey => _lastPlayerMountKey;

    public event Action<string, string>? PlayerEnteredVertibird;
    public event Action<DoorGunFireEvent>? DoorGunFired;

    public bool Mount(
        string riderKey,
        string mountKey,
        string? seatKey = null,
        bool isPlayer = false,
        Vector3? localSeatOffset = null,
        double nowSeconds = 0.0,
        bool isVertibird = false)
    {
        if (string.IsNullOrWhiteSpace(riderKey) || string.IsNullOrWhiteSpace(mountKey)) return false;
        if (string.Equals(riderKey, mountKey, StringComparison.OrdinalIgnoreCase)) return false;

        lock (_mountLock)
        {
            RemoveRiderLocked(riderKey);
            var entry = new ActorMountEntry(
                riderKey,
                mountKey,
                seatKey,
                isPlayer,
                localSeatOffset ?? Vector3.Zero,
                nowSeconds);
            _ridersByKey[riderKey] = entry;
            if (!_ridersByMount.TryGetValue(mountKey, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _ridersByMount[mountKey] = set;
            }
            set.Add(riderKey);
            if (isPlayer) _lastPlayerMountKey = mountKey;
        }

        if (isPlayer && isVertibird)
            PlayerEnteredVertibird?.Invoke(riderKey, mountKey);
        return true;
    }

    public bool Dismount(string riderKey)
    {
        if (string.IsNullOrWhiteSpace(riderKey)) return false;
        lock (_mountLock)
            return RemoveRiderLocked(riderKey);
    }

    private bool RemoveRiderLocked(string riderKey)
    {
        if (!_ridersByKey.TryRemove(riderKey, out var removed)) return false;
        if (_ridersByMount.TryGetValue(removed.MountKey, out var set))
        {
            set.Remove(riderKey);
            if (set.Count == 0) _ridersByMount.TryRemove(removed.MountKey, out _);
        }
        return true;
    }

    public ActorMountEntry? EntryOf(string? riderKey) =>
        string.IsNullOrWhiteSpace(riderKey) ? null : _ridersByKey.GetValueOrDefault(riderKey);

    public string? MountOf(string? riderKey) => EntryOf(riderKey)?.MountKey;

    public bool IsRidingMount(string? riderKey) => EntryOf(riderKey) is not null;

    public bool IsPlayerRiding()
    {
        foreach (var entry in _ridersByKey.Values)
            if (entry.IsPlayer) return true;
        return false;
    }

    public bool IsPlayersLastRiddenMount(string? mountKey) =>
        !string.IsNullOrWhiteSpace(mountKey)
        && _lastPlayerMountKey is { } last
        && string.Equals(last, mountKey, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ActorMountEntry> RidersOf(string? mountKey)
    {
        if (string.IsNullOrWhiteSpace(mountKey)) return Array.Empty<ActorMountEntry>();
        lock (_mountLock)
        {
            if (!_ridersByMount.TryGetValue(mountKey, out var set) || set.Count == 0)
                return Array.Empty<ActorMountEntry>();
            var list = new List<ActorMountEntry>(set.Count);
            foreach (var riderKey in set)
                if (_ridersByKey.TryGetValue(riderKey, out var entry))
                    list.Add(entry);
            return list;
        }
    }

    public void AttachDoorGun(string mountKey, string weaponKey)
    {
        if (string.IsNullOrWhiteSpace(mountKey)) return;
        if (string.IsNullOrWhiteSpace(weaponKey)) _doorGuns.TryRemove(mountKey, out _);
        else _doorGuns[mountKey] = weaponKey;
    }

    public string? DoorGunOf(string? mountKey) =>
        string.IsNullOrWhiteSpace(mountKey) ? null : _doorGuns.GetValueOrDefault(mountKey);

    public bool CanFireDoorGun(string? riderKey, out string mountKey, out string weaponKey)
    {
        mountKey = "";
        weaponKey = "";
        if (EntryOf(riderKey) is not { } entry) return false;
        if (!_doorGuns.TryGetValue(entry.MountKey, out var gun) || string.IsNullOrWhiteSpace(gun)) return false;
        mountKey = entry.MountKey;
        weaponKey = gun;
        return true;
    }

    public bool RecordDoorGunShot(string riderKey, Vector3 aimDirection, out DoorGunFireEvent? fireEvent)
    {
        fireEvent = null;
        if (!CanFireDoorGun(riderKey, out var mountKey, out var weaponKey)) return false;
        var lenSq = aimDirection.LengthSquared();
        var dir = lenSq > 1e-8f && float.IsFinite(lenSq) ? aimDirection / MathF.Sqrt(lenSq) : -Vector3.UnitZ;
        fireEvent = new DoorGunFireEvent(riderKey, mountKey, weaponKey, dir);
        DoorGunFired?.Invoke(fireEvent);
        return true;
    }

    public void SetAllowFlying(string actorKey, bool allow)
    {
        if (string.IsNullOrWhiteSpace(actorKey)) return;
        _allowFlying[actorKey] = allow;
        if (!allow) _flightPhases[actorKey] = ActorFlightPhase.Grounded;
    }

    public bool AllowsFlying(string? actorKey) =>
        !string.IsNullOrWhiteSpace(actorKey) && (!_allowFlying.TryGetValue(actorKey, out var allowed) || allowed);

    public void SetFlightPhase(string actorKey, ActorFlightPhase phase)
    {
        if (string.IsNullOrWhiteSpace(actorKey)) return;
        _flightPhases[actorKey] = phase;
    }

    public ActorFlightPhase FlightPhaseOf(string? actorKey) =>
        !string.IsNullOrWhiteSpace(actorKey) && _flightPhases.TryGetValue(actorKey, out var phase)
            ? phase
            : ActorFlightPhase.Grounded;

    public bool IsFlying(string? actorKey) => FlightPhaseOf(actorKey) != ActorFlightPhase.Grounded;

    public int FlyingStateInt(string? actorKey) => (int)FlightPhaseOf(actorKey);

    public VertibirdTravelRoute BeginTravelRoute(
        string mountKey,
        Vector3 origin,
        Vector3 destination,
        float speedMetersPerSecond = VertibirdTravelRoute.DefaultCruiseSpeedMetersPerSecond,
        float cruiseAltitudeMeters = VertibirdTravelRoute.DefaultCruiseAltitudeMeters,
        IReadOnlyList<Vector3>? intermediateWaypoints = null)
    {
        var route = new VertibirdTravelRoute(mountKey, origin, destination, speedMetersPerSecond, cruiseAltitudeMeters, intermediateWaypoints);
        _travelRoutes[mountKey] = route;
        _allowFlying[mountKey] = true;
        _flightPhases[mountKey] = ActorFlightPhase.TakingOff;
        return route;
    }

    public VertibirdTravelRoute? RouteOf(string? mountKey) =>
        string.IsNullOrWhiteSpace(mountKey) ? null : _travelRoutes.GetValueOrDefault(mountKey);

    public VertibirdRouteStep? StepTravelRoute(string mountKey, float deltaSeconds, float? groundHeight = null)
    {
        if (string.IsNullOrWhiteSpace(mountKey) || !_travelRoutes.TryGetValue(mountKey, out var route)) return null;
        if (!AllowsFlying(mountKey))
        {
            _flightPhases[mountKey] = ActorFlightPhase.Grounded;
            return null;
        }
        var step = route.Step(deltaSeconds, groundHeight);
        _flightPhases[mountKey] = step.Phase;
        if (step.Arrived) _travelRoutes.TryRemove(mountKey, out _);
        return step;
    }

    public bool CancelTravelRoute(string mountKey)
    {
        if (string.IsNullOrWhiteSpace(mountKey)) return false;
        return _travelRoutes.TryRemove(mountKey, out _);
    }

    public ActorMountSnapshot Capture()
    {
        lock (_mountLock)
        {
            var riders = new Dictionary<string, ActorMountEntry>(_ridersByKey, StringComparer.OrdinalIgnoreCase);
            var doorGuns = new Dictionary<string, string>(_doorGuns, StringComparer.OrdinalIgnoreCase);
            var allowFlying = new Dictionary<string, bool>(_allowFlying, StringComparer.OrdinalIgnoreCase);
            var flightPhases = new Dictionary<string, ActorFlightPhase>(_flightPhases, StringComparer.OrdinalIgnoreCase);
            var routes = new Dictionary<string, VertibirdTravelRoute>(_travelRoutes.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, route) in _travelRoutes)
                routes[key] = route.Clone();
            return new ActorMountSnapshot(riders, doorGuns, allowFlying, flightPhases, routes, _lastPlayerMountKey);
        }
    }

    public void Restore(ActorMountSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_mountLock)
        {
            _ridersByKey.Clear();
            _ridersByMount.Clear();
            _doorGuns.Clear();
            _allowFlying.Clear();
            _flightPhases.Clear();
            _travelRoutes.Clear();
            _lastPlayerMountKey = snapshot.LastPlayerMountKey;

            foreach (var (riderKey, entry) in snapshot.RidersByKey)
            {
                _ridersByKey[riderKey] = entry;
                if (!_ridersByMount.TryGetValue(entry.MountKey, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    _ridersByMount[entry.MountKey] = set;
                }
                set.Add(riderKey);
            }
            foreach (var (mountKey, gun) in snapshot.DoorGuns)
                _doorGuns[mountKey] = gun;
            foreach (var (actorKey, allow) in snapshot.AllowFlying)
                _allowFlying[actorKey] = allow;
            foreach (var (actorKey, phase) in snapshot.FlightPhases)
                _flightPhases[actorKey] = phase;
            foreach (var (mountKey, route) in snapshot.TravelRoutes)
                _travelRoutes[mountKey] = route.Clone();
        }
    }

    public void Clear()
    {
        lock (_mountLock)
        {
            _ridersByKey.Clear();
            _ridersByMount.Clear();
            _doorGuns.Clear();
            _allowFlying.Clear();
            _flightPhases.Clear();
            _travelRoutes.Clear();
            _lastPlayerMountKey = null;
        }
    }
}
