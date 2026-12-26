using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public readonly record struct LagCompensatedPose(
    string ActorRefKey,
    double TimestampMs,
    EngineVector3 Position,
    double YawRad,
    double Radius,
    double Height);

public sealed class CombatLagCompensator
{
    public const double DefaultHistoryWindowMs = 250.0;
    public const double DefaultMaxRewindMs = 200.0;
    public const int DefaultMaxSamplesPerActor = 32;

    private const double MinDimension = 0.01;
    private const double Epsilon = 1e-9;

    private readonly object _gate = new();
    private readonly Dictionary<string, ActorRingBuffer> _actors = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _maxSamplesPerActor;

    public CombatLagCompensator(
        double historyWindowMs = DefaultHistoryWindowMs,
        double maxRewindMs = DefaultMaxRewindMs,
        int maxSamplesPerActor = DefaultMaxSamplesPerActor)
    {
        HistoryWindowMs = historyWindowMs > 0.0 ? historyWindowMs : DefaultHistoryWindowMs;
        MaxRewindMs = maxRewindMs >= 0.0 ? Math.Min(maxRewindMs, HistoryWindowMs) : DefaultMaxRewindMs;
        _maxSamplesPerActor = Math.Max(2, maxSamplesPerActor);
    }

    public double HistoryWindowMs { get; }

    public double MaxRewindMs { get; }

    public int TrackedActorCount
    {
        get
        {
            lock (_gate)
            {
                return _actors.Count;
            }
        }
    }

    public void RecordPose(
        string actorRefKey,
        double serverTimeMs,
        EngineVector3 position,
        double yawRad,
        double radius,
        double height)
    {
        var key = NormalizeKey(actorRefKey);
        if (key.Length == 0 || !IsFinite(serverTimeMs) || !IsFiniteVector(position) || !IsFinite(yawRad))
        {
            return;
        }

        var safeRadius = IsFinite(radius) && radius >= MinDimension ? radius : MinDimension;
        var safeHeight = IsFinite(height) && height >= MinDimension ? height : MinDimension;
        var sample = new LagCompensatedPose(key, serverTimeMs, position, yawRad, safeRadius, safeHeight);

        lock (_gate)
        {
            if (!_actors.TryGetValue(key, out var buffer))
            {
                buffer = new ActorRingBuffer(_maxSamplesPerActor);
                _actors[key] = buffer;
            }

            buffer.Add(sample, serverTimeMs - HistoryWindowMs);
        }
    }

    public bool TryRewindPose(
        string actorRefKey,
        double clientTargetTimeMs,
        double currentServerTimeMs,
        out LagCompensatedPose pose)
    {
        pose = default;
        var key = NormalizeKey(actorRefKey);
        if (key.Length == 0 || !IsFinite(clientTargetTimeMs) || !IsFinite(currentServerTimeMs))
        {
            return false;
        }

        var minAllowedTime = currentServerTimeMs - MaxRewindMs;
        var clampedTime = Math.Clamp(clientTargetTimeMs, minAllowedTime, currentServerTimeMs);

        lock (_gate)
        {
            if (!_actors.TryGetValue(key, out var buffer) || buffer.Count == 0)
            {
                return false;
            }

            return buffer.TrySampleAt(clampedTime, out pose);
        }
    }

    public bool ValidateRayHit(
        EngineVector3 rayOrigin,
        EngineVector3 rayDir,
        double maxRange,
        LagCompensatedPose target,
        out double hitDistance)
    {
        hitDistance = 0.0;
        if (!IsFiniteVector(rayOrigin) || !IsFiniteVector(rayDir) || !IsFinite(maxRange) || maxRange <= 0.0)
        {
            return false;
        }

        var dirLen = rayDir.Length;
        if (dirLen <= Epsilon || !IsFinite(dirLen))
        {
            return false;
        }

        var dir = new EngineVector3(rayDir.X / dirLen, rayDir.Y / dirLen, rayDir.Z / dirLen);
        var radius = Math.Max(MinDimension, target.Radius);
        var height = Math.Max(MinDimension, target.Height);

        double bottomCenterY;
        double topCenterY;
        if (height <= radius * 2.0)
        {
            var midY = target.Position.Y + (height * 0.5);
            bottomCenterY = midY;
            topCenterY = midY;
        }
        else
        {
            bottomCenterY = target.Position.Y + radius;
            topCenterY = target.Position.Y + height - radius;
        }

        var bottomCenter = new EngineVector3(target.Position.X, bottomCenterY, target.Position.Z);
        var topCenter = new EngineVector3(target.Position.X, topCenterY, target.Position.Z);

        if (DistancePointToVerticalSegmentSquared(rayOrigin, target.Position.X, target.Position.Z, bottomCenterY, topCenterY) <= radius * radius)
        {
            hitDistance = 0.0;
            return true;
        }

        var bestT = double.PositiveInfinity;

        if (topCenterY > bottomCenterY)
        {
            var ox = rayOrigin.X - target.Position.X;
            var oz = rayOrigin.Z - target.Position.Z;
            var a = (dir.X * dir.X) + (dir.Z * dir.Z);
            if (a > Epsilon)
            {
                var b = 2.0 * ((ox * dir.X) + (oz * dir.Z));
                var c = (ox * ox) + (oz * oz) - (radius * radius);
                var disc = (b * b) - (4.0 * a * c);
                if (disc >= 0.0)
                {
                    var sqrtDisc = Math.Sqrt(disc);
                    var inv2A = 0.5 / a;
                    var t0 = (-b - sqrtDisc) * inv2A;
                    var t1 = (-b + sqrtDisc) * inv2A;

                    if (t0 >= 0.0 && t0 <= maxRange)
                    {
                        var y0 = rayOrigin.Y + (t0 * dir.Y);
                        if (y0 >= bottomCenterY && y0 <= topCenterY && t0 < bestT)
                        {
                            bestT = t0;
                        }
                    }

                    if (t1 >= 0.0 && t1 <= maxRange)
                    {
                        var y1 = rayOrigin.Y + (t1 * dir.Y);
                        if (y1 >= bottomCenterY && y1 <= topCenterY && t1 < bestT)
                        {
                            bestT = t1;
                        }
                    }
                }
            }
        }

        if (TryIntersectSphere(rayOrigin, dir, maxRange, bottomCenter, radius, out var tBottom) && tBottom < bestT)
        {
            bestT = tBottom;
        }

        if (topCenterY > bottomCenterY &&
            TryIntersectSphere(rayOrigin, dir, maxRange, topCenter, radius, out var tTop) &&
            tTop < bestT)
        {
            bestT = tTop;
        }

        if (double.IsPositiveInfinity(bestT))
        {
            return false;
        }

        hitDistance = bestT;
        return true;
    }

    public bool RemoveActor(string actorRefKey)
    {
        var key = NormalizeKey(actorRefKey);
        if (key.Length == 0)
        {
            return false;
        }

        lock (_gate)
        {
            return _actors.Remove(key);
        }
    }

    public void PruneOlderThan(double cutoffTimeMs)
    {
        if (!IsFinite(cutoffTimeMs))
        {
            return;
        }

        lock (_gate)
        {
            List<string>? emptyKeys = null;
            foreach (var kvp in _actors)
            {
                kvp.Value.PruneOlderThan(cutoffTimeMs, keepLatest: false);
                if (kvp.Value.Count == 0)
                {
                    emptyKeys ??= new List<string>();
                    emptyKeys.Add(kvp.Key);
                }
            }

            if (emptyKeys != null)
            {
                for (var i = 0; i < emptyKeys.Count; i++)
                {
                    _actors.Remove(emptyKeys[i]);
                }
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _actors.Clear();
        }
    }

    private static bool TryIntersectSphere(
        EngineVector3 rayOrigin,
        EngineVector3 rayDir,
        double maxRange,
        EngineVector3 center,
        double radius,
        out double hitT)
    {
        hitT = 0.0;
        var ocX = rayOrigin.X - center.X;
        var ocY = rayOrigin.Y - center.Y;
        var ocZ = rayOrigin.Z - center.Z;
        var b = 2.0 * ((ocX * rayDir.X) + (ocY * rayDir.Y) + (ocZ * rayDir.Z));
        var c = (ocX * ocX) + (ocY * ocY) + (ocZ * ocZ) - (radius * radius);
        var disc = (b * b) - (4.0 * c);
        if (disc < 0.0)
        {
            return false;
        }

        var sqrtDisc = Math.Sqrt(disc);
        var t0 = (-b - sqrtDisc) * 0.5;
        if (t0 >= 0.0 && t0 <= maxRange)
        {
            hitT = t0;
            return true;
        }

        var t1 = (-b + sqrtDisc) * 0.5;
        if (t1 >= 0.0 && t1 <= maxRange)
        {
            hitT = t1;
            return true;
        }

        return false;
    }

    private static double DistancePointToVerticalSegmentSquared(
        EngineVector3 point,
        double segX,
        double segZ,
        double minY,
        double maxY)
    {
        var dx = point.X - segX;
        var dz = point.Z - segZ;
        var clampedY = Math.Clamp(point.Y, minY, maxY);
        var dy = point.Y - clampedY;
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    private static double LerpAngleRad(double from, double to, double t)
    {
        var delta = (to - from) % (Math.PI * 2.0);
        if (delta > Math.PI)
        {
            delta -= Math.PI * 2.0;
        }
        else if (delta < -Math.PI)
        {
            delta += Math.PI * 2.0;
        }

        return from + (delta * t);
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool IsFiniteVector(EngineVector3 value) =>
        IsFinite(value.X) && IsFinite(value.Y) && IsFinite(value.Z);

    private static string NormalizeKey(string? key) =>
        string.IsNullOrWhiteSpace(key) ? string.Empty : key.Trim();

    private sealed class ActorRingBuffer
    {
        private readonly LagCompensatedPose[] _samples;
        private int _head;
        private int _count;

        public ActorRingBuffer(int capacity)
        {
            _samples = new LagCompensatedPose[capacity];
        }

        public int Count => _count;

        public void Add(LagCompensatedPose sample, double pruneCutoffMs)
        {
            if (_count > 0)
            {
                var latestIdx = PhysicalIndex(_count - 1);
                if (sample.TimestampMs < _samples[latestIdx].TimestampMs)
                {
                    return;
                }

                if (sample.TimestampMs == _samples[latestIdx].TimestampMs)
                {
                    _samples[latestIdx] = sample;
                    return;
                }
            }

            if (_count == _samples.Length)
            {
                _samples[_head] = sample;
                _head = (_head + 1) % _samples.Length;
            }
            else
            {
                var insertIdx = PhysicalIndex(_count);
                _samples[insertIdx] = sample;
                _count++;
            }

            PruneOlderThan(pruneCutoffMs, keepLatest: true);
        }

        public void PruneOlderThan(double cutoffTimeMs, bool keepLatest)
        {
            var minKeep = keepLatest ? 1 : 0;
            while (_count > minKeep && _samples[_head].TimestampMs < cutoffTimeMs)
            {
                _head = (_head + 1) % _samples.Length;
                _count--;
            }
        }

        public bool TrySampleAt(double targetTimeMs, out LagCompensatedPose pose)
        {
            if (_count == 0)
            {
                pose = default;
                return false;
            }

            var oldest = _samples[_head];
            if (_count == 1 || targetTimeMs <= oldest.TimestampMs)
            {
                pose = oldest;
                return true;
            }

            var newest = _samples[PhysicalIndex(_count - 1)];
            if (targetTimeMs >= newest.TimestampMs)
            {
                pose = newest;
                return true;
            }

            for (var i = 1; i < _count; i++)
            {
                var next = _samples[PhysicalIndex(i)];
                if (next.TimestampMs >= targetTimeMs)
                {
                    var prev = _samples[PhysicalIndex(i - 1)];
                    var span = next.TimestampMs - prev.TimestampMs;
                    var alpha = span > Epsilon ? Math.Clamp((targetTimeMs - prev.TimestampMs) / span, 0.0, 1.0) : 1.0;
                    pose = new LagCompensatedPose(
                        prev.ActorRefKey,
                        targetTimeMs,
                        prev.Position.Lerp(next.Position, alpha),
                        LerpAngleRad(prev.YawRad, next.YawRad, alpha),
                        prev.Radius + ((next.Radius - prev.Radius) * alpha),
                        prev.Height + ((next.Height - prev.Height) * alpha));
                    return true;
                }
            }

            pose = newest;
            return true;
        }

        private int PhysicalIndex(int logicalIndex) => (_head + logicalIndex) % _samples.Length;
    }
}
