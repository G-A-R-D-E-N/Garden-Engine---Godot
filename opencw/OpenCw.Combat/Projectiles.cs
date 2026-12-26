namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Numerics;

public enum ProjectileType : uint
{
    Unknown = 0,
    Missile = 1,
    Lobber = 2,
    Beam = 3,
    Flame = 4,
    Cone = 5,
    Barrier = 6,
    Arrow = 7,
}

public readonly record struct ProjectileMotion(float Speed, float Gravity, float Range, float Lifetime);

public readonly record struct ProjectilePayload(float Force, float CollisionRadius, float ExplosionProximity, float ExplosionTimer);

public readonly record struct ProjectileMine(uint Type, uint Flags, string? ExplosionKey, string? Model);

public sealed record ProjectileInfo(
    string? ProjectileKey,
    ProjectileMotion Flight,
    ProjectilePayload Impact,
    ProjectileMine Kind)
{
    public float Speed => Flight.Speed;

    public float Gravity => Flight.Gravity;

    public float Range => Flight.Range;

    public float Lifetime => Flight.Lifetime;

    public float Force => Impact.Force;

    public float CollisionRadius => Impact.CollisionRadius;

    public float ExplosionProximity => Impact.ExplosionProximity;

    public float ExplosionTimer => Impact.ExplosionTimer;

    public uint Type => Kind.Type;

    public uint Flags => Kind.Flags;

    public string? ExplosionKey => Kind.ExplosionKey;

    public string? Model => Kind.Model;

    public ProjectileType ProjectileKind => Enum.IsDefined((ProjectileType)Kind.Type) ? (ProjectileType)Kind.Type : ProjectileType.Unknown;

    public bool IsMissile => Kind.Type == (uint)ProjectileType.Missile;

    public bool IsLobber => Kind.Type == (uint)ProjectileType.Lobber;

    public bool IsBeam => Kind.Type == (uint)ProjectileType.Beam;

    public bool IsFlame => Kind.Type == (uint)ProjectileType.Flame;

    public bool IsCone => Kind.Type == (uint)ProjectileType.Cone;

    public bool IsArrow => Kind.Type == (uint)ProjectileType.Arrow;

    public bool ExtinguishInWater => IsFlame;

    public bool UsesBallisticFlight => Kind.Type is (uint)ProjectileType.Missile or (uint)ProjectileType.Lobber or (uint)ProjectileType.Flame or (uint)ProjectileType.Cone or (uint)ProjectileType.Arrow;

    public float BounceRestitution { get; init; } = 0.45f;

    public int MaxBounces { get; init; } = 3;

    public float ConeSpread { get; init; }

    public bool HasTimedExplosion => Kind.ExplosionKey is not null && Impact.ExplosionTimer > 0;

    public bool HasDetonation => Kind.ExplosionKey is not null;

    public double TimerSeconds => Impact.ExplosionTimer;

    public string? ModelKey => Kind.Model;

    public double TriggerRadius => Impact.ExplosionProximity;

    public double ArmDelaySeconds { get; init; }

    public bool IsMine { get; init; }

    public bool HasGravity { get; init; }

    public bool HasProximity { get; init; }

    public bool HasTimer { get; init; }

    public bool HasExplosionFlag { get; init; }

    public bool HasExplosion => HasExplosionFlag && !string.IsNullOrEmpty(ExplosionKey);

    public bool CanBePickedUp { get; init; }

    public ProximityMineConfig MineConfig => new(ArmDelaySeconds, TriggerRadius);
}

public enum ProjectileOutcome
{
    Flying,
    Impact,
    Expired,
    Exploded,
}

public sealed class ProjectileFlight
{
    private readonly ProjectileInfo _info;
    private float _elapsed;
    private float _distance;
    private bool _launched;

    public ProjectileFlight(ProjectileInfo info)
    {
        _info = info ?? throw new ArgumentNullException(nameof(info));
    }

    public ProjectileInfo Info => _info;

    public Vector3 Position { get; private set; }

    public Vector3 Velocity { get; private set; }

    public float ElapsedSeconds => _elapsed;

    public float DistanceTraveled => _distance;

    public bool Done { get; private set; }

    public bool Resting { get; private set; }

    public bool Launched => _launched;

    public int Bounces { get; private set; }

    public bool Extinguished { get; private set; }

    public float EffectiveCollisionRadius =>
        Info.IsFlame || Info.IsCone
            ? MathF.Max(0f, Info.CollisionRadius) + _distance * MathF.Max(0f, Info.ConeSpread)
            : MathF.Max(0f, Info.CollisionRadius);

    public const float GravityUnitsPerSecondSquared = 9.81f * WorldScale.Fo4UnitsPerMeter;
    public const float MinBounceSpeedUnits = 80f;

    public void Launch(Vector3 origin, Vector3 direction)
    {
        Position = origin;
        var len = direction.Length();
        var dir = len > 0 && float.IsFinite(len) ? direction / len : new Vector3(0, 0, -1);
        var speed = float.IsFinite(Info.Speed) && Info.Speed > 0 ? Info.Speed : 0f;
        Velocity = dir * speed;
        _elapsed = 0;
        _distance = 0;
        Bounces = 0;
        Extinguished = false;
        Done = false;
        Resting = false;
        _launched = true;
    }

    public static bool TryAimAt(ProjectileInfo info, Vector3 origin, Vector3 target, out Vector3 direction)
    {
        if (info is null)
        {
            direction = default;
            return false;
        }
        var ballistic = new Vector3(target.X, target.Y, target.Z);
        var delta = ballistic - origin;
        var planarDistance = MathF.Sqrt((delta.X * delta.X) + (delta.Z * delta.Z));
        var speed = float.IsFinite(info.Speed) && info.Speed > 0 ? info.Speed : 0f;
        var gravity = GravityUnits(info);
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z) || !float.IsFinite(planarDistance) || !float.IsFinite(speed) || !float.IsFinite(gravity))
        {
            direction = default;
            return false;
        }
        if (TryAimBallistic(origin, target, speed, gravity, out direction)) return true;
        return TryAimDirect(delta, planarDistance, out direction);
    }

    public ProjectileOutcome Advance(double seconds)
    {
        if (Done) return ProjectileOutcome.Expired;
        if (!double.IsFinite(seconds) || seconds <= 0) return ProjectileOutcome.Flying;
        if (!_launched) return ExpireImmediately();
        if (Resting) return AdvanceResting(seconds);
        AdvancePosition(seconds);
        return EndOutcome();
    }

    public ProjectileOutcome Impact() => ImpactAt(Position);

    internal void ClampPosition(Vector3 at)
    {
        if (float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z)) Position = at;
    }

    public ProjectileOutcome ImpactAt(Vector3 at)
    {
        if (float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z)) Position = at;
        if (Info.HasTimedExplosion)
        {
            Velocity = default;
            Resting = true;
            return ProjectileOutcome.Flying;
        }
        Done = true;
        return ProjectileOutcome.Impact;
    }

    public ProjectileOutcome BounceAt(Vector3 at, Vector3 surfaceNormal)
    {
        if (float.IsFinite(at.X) && float.IsFinite(at.Y) && float.IsFinite(at.Z)) Position = at;
        if (!Info.HasTimedExplosion || !Info.IsLobber) return ImpactAt(at);
        var normalLen = surfaceNormal.Length();
        if (!float.IsFinite(normalLen) || normalLen <= 1e-6f || Bounces >= Math.Max(0, Info.MaxBounces))
        {
            Velocity = default;
            Resting = true;
            return ProjectileOutcome.Flying;
        }
        var n = surfaceNormal / normalLen;
        var restitution = Math.Clamp(float.IsFinite(Info.BounceRestitution) ? Info.BounceRestitution : 0.45f, 0f, 1f);
        var reflected = Vector3.Reflect(Velocity, n) * restitution;
        Bounces++;
        if (reflected.Length() < MinBounceSpeedUnits)
        {
            Velocity = default;
            Resting = true;
            return ProjectileOutcome.Flying;
        }
        Position += n * 2f;
        Velocity = reflected;
        return ProjectileOutcome.Flying;
    }

    public ProjectileOutcome Extinguish()
    {
        Extinguished = true;
        Velocity = default;
        Done = true;
        return ProjectileOutcome.Expired;
    }

    private ProjectileOutcome ExpireImmediately()
    {
        Done = true;
        return ProjectileOutcome.Expired;
    }

    private ProjectileOutcome AdvanceResting(double seconds)
    {
        _elapsed += (float)seconds;
        Velocity = default;
        return EndOutcome();
    }

    private void AdvancePosition(double seconds)
    {
        var g = GravityUnits(Info);
        var dt = (float)seconds;
        Velocity = new Vector3(Velocity.X, Velocity.Y - g * GravityUnitsPerSecondSquared * dt, Velocity.Z);
        var step = Velocity * dt;
        Position += step;
        _distance += step.Length();
        _elapsed += dt;
    }

    private static float GravityUnits(ProjectileInfo info) =>
        info.HasGravity && float.IsFinite(info.Gravity) ? info.Gravity : 0f;

    private static bool TryAimBallistic(Vector3 origin, Vector3 target, float speed, float gravity, out Vector3 direction)
    {
        direction = default;
        var delta = target - origin;
        var planarDistance = MathF.Sqrt((delta.X * delta.X) + (delta.Z * delta.Z));
        if (planarDistance <= 0f || speed <= 0f || gravity <= 0f) return false;
        var accel = gravity * GravityUnitsPerSecondSquared;
        var discriminant = (speed * speed * speed * speed) - accel * ((accel * planarDistance * planarDistance) + (2f * delta.Y * speed * speed));
        if (!float.IsFinite(discriminant) || discriminant < 0f) return false;
        var rise = MathF.Sqrt(discriminant);
        var angle = MathF.Atan2((speed * speed - rise), (accel * planarDistance));
        var planar = new Vector3(delta.X / planarDistance, 0f, delta.Z / planarDistance);
        var aimed = (planar * MathF.Cos(angle)) + new Vector3(0f, MathF.Sin(angle), 0f);
        var length = aimed.Length();
        if (!float.IsFinite(length) || length <= 0f) return false;
        direction = aimed / length;
        return float.IsFinite(direction.X) && float.IsFinite(direction.Y) && float.IsFinite(direction.Z);
    }

    private static bool TryAimDirect(Vector3 delta, float planarDistance, out Vector3 direction)
    {
        direction = default;
        if (delta.LengthSquared() <= 0f || !float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z)) return false;
        var length = delta.Length();
        if (!float.IsFinite(planarDistance) || !float.IsFinite(length) || length <= 0f) return false;
        direction = delta / length;
        return float.IsFinite(direction.X) && float.IsFinite(direction.Y) && float.IsFinite(direction.Z);
    }

    private ProjectileOutcome EndOutcome()
    {
        if (Info.HasTimedExplosion && _elapsed >= Info.ExplosionTimer) { Done = true; return ProjectileOutcome.Exploded; }
        if (!Resting && Info.Lifetime > 0 && _elapsed >= Info.Lifetime) { Done = true; return ProjectileOutcome.Expired; }
        if (Resting && Info.Lifetime > 0 && _elapsed >= Info.Lifetime && !Info.HasTimedExplosion) { Done = true; return ProjectileOutcome.Expired; }
        if (!Resting && Info.Range > 0 && _distance >= Info.Range) { Done = true; return ProjectileOutcome.Expired; }
        if (!Resting && IsStationaryExhausted()) { Done = true; return ProjectileOutcome.Expired; }
        return ProjectileOutcome.Flying;
    }

    private bool IsStationaryExhausted()
    {
        var speed = float.IsFinite(Info.Speed) ? Info.Speed : 0f;
        var gravity = GravityUnits(Info);
        return speed == 0f && gravity == 0f;
    }
}

public readonly record struct ProjectileCollision(
    bool Hit,
    Vector3 Position,
    string? ReceiverKey = null,
    string? WeaponKey = null,
    ActorIdentityKind ActorKind = ActorIdentityKind.Other,
    Vector3 Normal = default,
    bool HitWater = false);

public enum ActorIdentityKind
{
    Other,
    Player,
    Npc,
}

public sealed class ProjectileField
{
    private sealed class Live
    {
        public Live(ProjectileFlight flight, Action<ProjectileFlight, ProjectileOutcome> onDone)
        {
            Flight = flight ?? throw new ArgumentNullException(nameof(flight));
            OnDone = onDone ?? throw new ArgumentNullException(nameof(onDone));
        }

        public ProjectileFlight Flight { get; }

        public Action<ProjectileFlight, ProjectileOutcome> OnDone { get; }

        public bool Active { get; set; } = true;
    }

    private readonly List<Live> _live = [];
    private readonly List<Live> _stepBuffer = [];
    private bool _advancing;

    public int Count => _live.Count;

    public bool TryGetFlight(int index, out ProjectileFlight flight)
    {
        if ((uint)index >= (uint)_live.Count) { flight = null!; return false; }
        flight = _live[index].Flight;
        return true;
    }

    public ProjectileFlight? FlightAt(int index) => TryGetFlight(index, out var flight) ? flight : null;

    public void Launch(ProjectileInfo info, Vector3 origin, Vector3 direction, Action<ProjectileFlight, ProjectileOutcome> onDone)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(onDone);
        var flight = new ProjectileFlight(info);
        flight.Launch(origin, direction);
        _live.Add(new Live(flight, onDone));
    }

    public bool TryImpact(int index, Vector3 at, out ProjectileFlight flight, out ProjectileOutcome outcome)
    {
        if (!TryGetFlight(index, out flight)) { outcome = ProjectileOutcome.Flying; return false; }
        var live = _live[index];
        outcome = flight.ImpactAt(at);
        if (outcome == ProjectileOutcome.Flying) return true;
        RemoveLive(live);
        live.OnDone(flight, outcome);
        return true;
    }

    public int Advance(double seconds) => Advance(seconds, null);

    public int Advance(double seconds, Func<ProjectileFlight, Vector3, Vector3, ProjectileCollision?>? collide)
    {
        if (_live.Count == 0) return 0;
        var finished = 0;
        bool useShared = !_advancing;
        var buffer = useShared ? _stepBuffer : new List<Live>(_live.Count);
        buffer.Clear();
        buffer.AddRange(_live);
        if (useShared) _advancing = true;
        try
        {
            for (var i = buffer.Count - 1; i >= 0; i--)
            {
                if (AdvanceLive(buffer[i], seconds, collide)) finished++;
            }
        }
        finally
        {
            buffer.Clear();
            if (useShared) _advancing = false;
        }
        return finished;
    }

    private bool AdvanceLive(Live live, double seconds, Func<ProjectileFlight, Vector3, Vector3, ProjectileCollision?>? collide)
    {
        if (!live.Active) return false;
        var wasResting = live.Flight.Resting;
        var from = live.Flight.Position;
        var distanceBefore = live.Flight.DistanceTraveled;
        var outcome = live.Flight.Advance(seconds);
        var segmentEnd = ClampSegmentEndToRange(live.Flight, from, distanceBefore);
        if (!wasResting && collide is not null
            && collide(live.Flight, from, segmentEnd) is { } hit && hit.Hit)
        {
            if (hit.HitWater && live.Flight.Info.ExtinguishInWater) outcome = live.Flight.Extinguish();
            else if (outcome == ProjectileOutcome.Exploded) live.Flight.ClampPosition(hit.Position);
            else if (live.Flight.Info.IsLobber && live.Flight.Info.HasTimedExplosion && hit.Normal.LengthSquared() > 0f)
                outcome = live.Flight.BounceAt(hit.Position, hit.Normal);
            else outcome = live.Flight.ImpactAt(hit.Position);
        }
        if (outcome == ProjectileOutcome.Flying) return false;
        RemoveLive(live);
        live.OnDone(live.Flight, outcome);
        return true;
    }

    private static Vector3 ClampSegmentEndToRange(ProjectileFlight flight, Vector3 from, float distanceBefore)
    {
        var to = flight.Position;
        var range = flight.Info.Range;
        if (range <= 0f || !float.IsFinite(range) || flight.DistanceTraveled <= range) return to;
        var delta = to - from;
        var stepLength = delta.Length();
        if (!float.IsFinite(stepLength) || stepLength <= 0f) return from;
        var remaining = MathF.Max(0f, range - distanceBefore);
        if (remaining >= stepLength) return to;
        return from + delta * (remaining / stepLength);
    }

    private void RemoveLive(Live live)
    {
        live.Active = false;
        _live.Remove(live);
    }

    public void Clear()
    {
        for (var i = 0; i < _live.Count; i++) _live[i].Active = false;
        _live.Clear();
    }
}
}
