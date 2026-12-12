namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Numerics;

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

    public bool IsMissile => Kind.Type == 1;

    public bool HasTimedExplosion => Kind.ExplosionKey is not null && Impact.ExplosionTimer > 0;

    public bool HasDetonation => Kind.ExplosionKey is not null;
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

    public const float GravityUnitsPerSecondSquared = 9.81f * WorldScale.Fo4UnitsPerMeter;

    public void Launch(Vector3 origin, Vector3 direction)
    {
        Position = origin;
        var len = direction.Length();
        var dir = len > 0 && float.IsFinite(len) ? direction / len : new Vector3(0, 0, -1);
        var speed = float.IsFinite(Info.Speed) && Info.Speed > 0 ? Info.Speed : 0f;
        Velocity = dir * speed;
        _elapsed = 0;
        _distance = 0;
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
        float.IsFinite(info.Gravity) ? info.Gravity : 0f;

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
    ActorIdentityKind ActorKind = ActorIdentityKind.Other);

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
    }

    private readonly List<Live> _live = [];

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
        outcome = flight.ImpactAt(at);
        if (outcome == ProjectileOutcome.Flying) return true;
        Complete(index);
        return true;
    }

    public int Advance(double seconds) => Advance(seconds, null);

    public int Advance(double seconds, Func<ProjectileFlight, Vector3, Vector3, ProjectileCollision?>? collide)
    {
        var finished = 0;
        for (var i = _live.Count - 1; i >= 0; i--)
        {
            if (AdvanceLive(i, seconds, collide)) finished++;
        }
        return finished;
    }

    private bool AdvanceLive(int index, double seconds, Func<ProjectileFlight, Vector3, Vector3, ProjectileCollision?>? collide)
    {
        var live = _live[index];
        var from = live.Flight.Position;
        var outcome = live.Flight.Advance(seconds);
        if (outcome == ProjectileOutcome.Flying && !live.Flight.Resting && collide is not null
            && collide(live.Flight, from, live.Flight.Position) is { } hit && hit.Hit)
        {
            outcome = live.Flight.ImpactAt(hit.Position);
        }
        if (outcome == ProjectileOutcome.Flying) return false;
        Complete(index);
        live.OnDone(live.Flight, outcome);
        return true;
    }

    private void Complete(int index)
    {
        _live.RemoveAt(index);
    }

    public void Clear() => _live.Clear();
}
}
