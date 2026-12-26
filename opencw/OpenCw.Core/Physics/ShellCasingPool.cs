using System;
using System.Collections.Generic;
using System.Numerics;

namespace OpenCommonwealth.Services.Physics;

public struct ShellCasingEntry
{
    public int Id { get; set; }
    public Vector3 Position { get; set; }
    public Vector3 Velocity { get; set; }
    public Vector3 AngularVelocity { get; set; }
    public float AgeSeconds { get; set; }
    public float MaxLifetimeSeconds { get; set; }
    public float FirstPersonFade { get; set; }
    public bool IsFirstPerson { get; set; }
    public bool Active { get; set; }
}

public sealed class ShellCasingPool
{
    public const int DefaultMaxCount = 64;
    public const float DefaultLifetimeSeconds = 5.0f;
    public const float DefaultMaxDistanceMeters = 35.0f;
    public const float DefaultMaxVelocityMps = 25.0f;
    public const float DefaultFirstPersonFadeStartSeconds = 3.5f;

    private readonly ShellCasingEntry[] _slots;
    private readonly Random _rng;
    private int _writeCursor;
    private int _nextId = 1;

    public int Capacity => _slots.Length;
    public float LifetimeSeconds { get; }
    public float MaxDistanceMeters { get; }
    public float MaxVelocityMps { get; }
    public float FirstPersonFadeStartSeconds { get; }
    public int ActiveCount { get; private set; }
    public int EvictedCount { get; private set; }
    public int ExpiredCount { get; private set; }
    public int CulledCount { get; private set; }

    public ShellCasingPool(
        int capacity = DefaultMaxCount,
        float lifetimeSeconds = DefaultLifetimeSeconds,
        float maxDistanceMeters = DefaultMaxDistanceMeters,
        float maxVelocityMps = DefaultMaxVelocityMps,
        float firstPersonFadeStartSeconds = DefaultFirstPersonFadeStartSeconds,
        int seed = 1337)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Pool capacity must be positive.");
        _slots = new ShellCasingEntry[capacity];
        LifetimeSeconds = float.IsFinite(lifetimeSeconds) && lifetimeSeconds > 0f
            ? lifetimeSeconds : DefaultLifetimeSeconds;
        MaxDistanceMeters = float.IsFinite(maxDistanceMeters) && maxDistanceMeters > 0f
            ? maxDistanceMeters : DefaultMaxDistanceMeters;
        MaxVelocityMps = float.IsFinite(maxVelocityMps) && maxVelocityMps > 0f
            ? maxVelocityMps : DefaultMaxVelocityMps;
        FirstPersonFadeStartSeconds = float.IsFinite(firstPersonFadeStartSeconds) && firstPersonFadeStartSeconds >= 0f
            ? MathF.Min(firstPersonFadeStartSeconds, LifetimeSeconds)
            : MathF.Min(DefaultFirstPersonFadeStartSeconds, LifetimeSeconds);
        _rng = new Random(seed);
    }

    public int Spawn(
        Vector3 origin,
        Vector3 emitterVelocity,
        Vector3 ejectionDirection,
        float minSpeed = 2.0f,
        float maxSpeed = 4.2f,
        float spinMinRadPerSec = 8.0f,
        float spinMaxRadPerSec = 18.0f,
        bool isFirstPerson = false,
        float? lifetimeOverrideSeconds = null)
    {
        int slot = _writeCursor;
        _writeCursor = (_writeCursor + 1) % _slots.Length;

        if (_slots[slot].Active)
            EvictedCount++;
        else
            ActiveCount++;

        Vector3 dir = ejectionDirection.LengthSquared() > 1e-8f && IsFinite(ejectionDirection)
            ? Vector3.Normalize(ejectionDirection)
            : Vector3.UnitX;
        Vector3 jitter = new(
            (float)(_rng.NextDouble() * 2.0 - 1.0) * 0.18f,
            (float)(_rng.NextDouble() * 2.0 - 1.0) * 0.18f,
            (float)(_rng.NextDouble() * 2.0 - 1.0) * 0.18f);
        Vector3 perturbed = dir + jitter;
        if (perturbed.LengthSquared() > 1e-8f)
            dir = Vector3.Normalize(perturbed);

        float safeMin = float.IsFinite(minSpeed) ? MathF.Max(0f, minSpeed) : 0f;
        float safeMax = float.IsFinite(maxSpeed) ? MathF.Max(safeMin, maxSpeed) : safeMin;
        float speed = safeMin + (float)_rng.NextDouble() * (safeMax - safeMin);

        Vector3 baseVel = IsFinite(emitterVelocity) ? emitterVelocity : Vector3.Zero;
        Vector3 totalVel = ClampSpeed(baseVel + dir * speed, MaxVelocityMps);

        float sMin = float.IsFinite(spinMinRadPerSec) ? spinMinRadPerSec : 0f;
        float sMax = float.IsFinite(spinMaxRadPerSec) ? MathF.Max(sMin, spinMaxRadPerSec) : sMin;
        Vector3 angularVel = new(
            SampleSignedRange(sMin, sMax),
            SampleSignedRange(sMin, sMax),
            SampleSignedRange(sMin, sMax));

        float life = lifetimeOverrideSeconds is { } ov && float.IsFinite(ov) && ov > 0f
            ? ov : LifetimeSeconds;

        _slots[slot] = new ShellCasingEntry
        {
            Id = _nextId++,
            Position = IsFinite(origin) ? origin : Vector3.Zero,
            Velocity = totalVel,
            AngularVelocity = angularVel,
            AgeSeconds = 0f,
            MaxLifetimeSeconds = life,
            FirstPersonFade = 1f,
            IsFirstPerson = isFirstPerson,
            Active = true,
        };
        return slot;
    }

    public void Tick(float dt, Vector3 listenerOrigin, Vector3 gravity)
    {
        if (!float.IsFinite(dt) || dt <= 0f)
            return;
        Vector3 safeOrigin = IsFinite(listenerOrigin) ? listenerOrigin : Vector3.Zero;
        Vector3 safeGravity = IsFinite(gravity) ? gravity : Vector3.Zero;
        float maxDistSq = MaxDistanceMeters * MaxDistanceMeters;

        for (int i = 0; i < _slots.Length; i++)
        {
            ref var entry = ref _slots[i];
            if (!entry.Active)
                continue;

            entry.AgeSeconds += dt;
            if (entry.AgeSeconds >= entry.MaxLifetimeSeconds)
            {
                entry.Active = false;
                entry.FirstPersonFade = 0f;
                ActiveCount--;
                ExpiredCount++;
                continue;
            }

            entry.Velocity = ClampSpeed(entry.Velocity + safeGravity * dt, MaxVelocityMps);
            entry.Position += entry.Velocity * dt;

            if (Vector3.DistanceSquared(entry.Position, safeOrigin) > maxDistSq)
            {
                entry.Active = false;
                entry.FirstPersonFade = 0f;
                ActiveCount--;
                CulledCount++;
                continue;
            }

            entry.FirstPersonFade = ComputeFirstPersonFade(
                entry.AgeSeconds,
                entry.MaxLifetimeSeconds,
                FirstPersonFadeStartSeconds,
                entry.IsFirstPerson);
        }
    }

    public bool TryGet(int slotIndex, out ShellCasingEntry entry)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Length || !_slots[slotIndex].Active)
        {
            entry = default;
            return false;
        }
        entry = _slots[slotIndex];
        return true;
    }

    public void CopyActive(List<ShellCasingEntry> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        for (int i = 0; i < _slots.Length; i++)
            if (_slots[i].Active)
                destination.Add(_slots[i]);
    }

    public void Clear()
    {
        Array.Clear(_slots, 0, _slots.Length);
        _writeCursor = 0;
        ActiveCount = 0;
    }

    public static Vector3 ClampSpeed(Vector3 velocity, float maxSpeed)
    {
        if (!IsFinite(velocity) || !float.IsFinite(maxSpeed) || maxSpeed <= 0f)
            return Vector3.Zero;
        float speedSq = velocity.LengthSquared();
        if (speedSq <= maxSpeed * maxSpeed)
            return velocity;
        return velocity * (maxSpeed / MathF.Sqrt(speedSq));
    }

    public static float ComputeFirstPersonFade(
        float ageSeconds,
        float maxLifetimeSeconds,
        float fadeStartSeconds,
        bool isFirstPerson)
    {
        if (!isFirstPerson)
            return 1f;
        if (!float.IsFinite(ageSeconds) || !float.IsFinite(maxLifetimeSeconds) || maxLifetimeSeconds <= 0f)
            return 0f;
        if (ageSeconds >= maxLifetimeSeconds)
            return 0f;
        float start = float.IsFinite(fadeStartSeconds) ? Math.Clamp(fadeStartSeconds, 0f, maxLifetimeSeconds) : 0f;
        if (ageSeconds <= start)
            return 1f;
        float span = maxLifetimeSeconds - start;
        if (span <= 1e-6f)
            return 0f;
        return Math.Clamp(1f - (ageSeconds - start) / span, 0f, 1f);
    }

    private float SampleSignedRange(float minMag, float maxMag)
    {
        float mag = minMag + (float)_rng.NextDouble() * (maxMag - minMag);
        return _rng.Next(2) == 0 ? -mag : mag;
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
