using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Navigation;

public readonly record struct NavSpatialEntry<T>(
    T Item,
    float X,
    float Y,
    float Z,
    float RadiusMeters = 0.5f,
    float Weight = 1.0f);

public sealed class NavSpatialHash<T>
{
    public const float DefaultCellSizeMeters = 4.0f;
    public const float MinCellSizeMeters = 0.5f;
    public const float MaxCellSizeMeters = 64.0f;
    public const float MaxRadiusMeters = MaxCellSizeMeters;
    public const float MaxQueryRadiusMeters = MaxCellSizeMeters * 4.0f;
    public const int MaxRetainedBuckets = 1024;

    private readonly float _cellSize;
    private readonly float _invCellSize;
    private readonly Dictionary<long, List<NavSpatialEntry<T>>> _buckets = new();
    private readonly List<List<NavSpatialEntry<T>>> _activeLists = new();
    private float _maxStoredRadius;

    public NavSpatialHash(float cellSizeMeters = DefaultCellSizeMeters)
    {
        _cellSize = float.IsFinite(cellSizeMeters)
            ? Math.Clamp(cellSizeMeters, MinCellSizeMeters, MaxCellSizeMeters)
            : DefaultCellSizeMeters;
        _invCellSize = 1.0f / _cellSize;
    }

    public float CellSizeMeters => _cellSize;
    public int Count { get; private set; }
    public int RetainedBucketCount => _buckets.Count;

    public void Clear()
    {
        if (_buckets.Count > MaxRetainedBuckets)
        {
            _buckets.Clear();
        }
        else
        {
            for (int i = 0; i < _activeLists.Count; i++)
                _activeLists[i].Clear();
        }
        _activeLists.Clear();
        Count = 0;
        _maxStoredRadius = 0f;
    }

    public void Add(T item, float x, float y, float z, float radiusMeters = 0.5f, float weight = 1.0f)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return;
        if (!TryCellOf(x, out int cx) || !TryCellOf(z, out int cz)) return;
        float clampedRadius = float.IsFinite(radiusMeters) && radiusMeters > 0f
            ? MathF.Min(radiusMeters, MaxRadiusMeters)
            : 0f;
        float clampedWeight = float.IsFinite(weight) && weight > 0f ? weight : 1.0f;
        long key = PackCell(cx, cz);
        if (!_buckets.TryGetValue(key, out var list))
        {
            list = new List<NavSpatialEntry<T>>(4);
            _buckets[key] = list;
        }
        if (list.Count == 0) _activeLists.Add(list);
        list.Add(new NavSpatialEntry<T>(item, x, y, z, clampedRadius, clampedWeight));
        if (clampedRadius > _maxStoredRadius) _maxStoredRadius = clampedRadius;
        Count++;
    }

    public int QueryRadius(
        float x,
        float y,
        float z,
        float radiusMeters,
        float maxVerticalGapMeters,
        List<NavSpatialEntry<T>> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        if (Count == 0 || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)
            || !float.IsFinite(radiusMeters) || radiusMeters < 0f)
            return 0;

        float boundedRadius = MathF.Min(radiusMeters, MaxQueryRadiusMeters);
        float verticalLimit = float.IsFinite(maxVerticalGapMeters) && maxVerticalGapMeters >= 0f
            ? maxVerticalGapMeters
            : float.PositiveInfinity;
        float searchExtent = boundedRadius + _maxStoredRadius;
        if (!TryCellOf(x - searchExtent, out int minCx)
            || !TryCellOf(x + searchExtent, out int maxCx)
            || !TryCellOf(z - searchExtent, out int minCz)
            || !TryCellOf(z + searchExtent, out int maxCz))
            return 0;

        for (int cx = minCx; cx <= maxCx; cx++)
        {
            for (int cz = minCz; cz <= maxCz; cz++)
            {
                if (!_buckets.TryGetValue(PackCell(cx, cz), out var list) || list.Count == 0)
                    continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    if (MathF.Abs(entry.Y - y) > verticalLimit) continue;
                    float combined = boundedRadius + entry.RadiusMeters;
                    float dx = entry.X - x;
                    float dz = entry.Z - z;
                    if (dx * dx + dz * dz <= combined * combined)
                        results.Add(entry);
                }
            }
        }
        return results.Count;
    }

    private bool TryCellOf(float coord, out int cell)
    {
        double scaled = Math.Floor((double)coord * _invCellSize);
        if (!double.IsFinite(scaled) || scaled < int.MinValue + 2 || scaled > int.MaxValue - 2)
        {
            cell = 0;
            return false;
        }
        cell = (int)scaled;
        return true;
    }

    private static long PackCell(int cx, int cz) => ((long)cx << 32) | (uint)cz;
}

public static class NavCrowdSolver
{
    public const float DefaultMaxVerticalGapMeters = 1.8f;
    public const float DefaultPersonalPaddingMeters = 0.25f;

    public static (float PushX, float PushZ) ComputeSeparation<T>(
        T self,
        float x,
        float y,
        float z,
        float selfRadiusMeters,
        IReadOnlyList<NavSpatialEntry<T>> neighbours,
        float maxPushSpeed,
        float maxVerticalGapMeters = DefaultMaxVerticalGapMeters,
        float personalPaddingMeters = DefaultPersonalPaddingMeters,
        IEqualityComparer<T>? comparer = null,
        IComparer<T>? orderComparer = null)
    {
        if (neighbours is null || neighbours.Count == 0
            || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)
            || !float.IsFinite(maxPushSpeed) || maxPushSpeed <= 0f)
            return (0f, 0f);

        var eq = comparer ?? EqualityComparer<T>.Default;
        float safeSelfRadius = float.IsFinite(selfRadiusMeters) && selfRadiusMeters > 0f ? selfRadiusMeters : 0.35f;
        float safePadding = float.IsFinite(personalPaddingMeters) && personalPaddingMeters >= 0f ? personalPaddingMeters : 0f;
        float verticalLimit = float.IsFinite(maxVerticalGapMeters) && maxVerticalGapMeters >= 0f
            ? maxVerticalGapMeters
            : DefaultMaxVerticalGapMeters;

        float pushX = 0f;
        float pushZ = 0f;
        for (int i = 0; i < neighbours.Count; i++)
        {
            var other = neighbours[i];
            if (eq.Equals(other.Item, self) || !IsUsableNeighbour(other, y, verticalLimit)) continue;

            float otherRadius = float.IsFinite(other.RadiusMeters) && other.RadiusMeters > 0f ? other.RadiusMeters : 0f;
            float desiredGap = safeSelfRadius + otherRadius + safePadding;
            if (desiredGap <= 1e-4f) continue;

            float dx = x - other.X;
            float dz = z - other.Z;
            float distSq = dx * dx + dz * dz;
            if (distSq >= desiredGap * desiredGap) continue;

            float nx;
            float nz;
            float strength;
            if (distSq < 1e-8f)
            {
                int cmp = CompareItems(self, other.Item, orderComparer);
                nx = cmp < 0 ? 1.0f : -1.0f;
                nz = 0f;
                strength = 1.0f;
            }
            else
            {
                float dist = MathF.Sqrt(distSq);
                nx = dx / dist;
                nz = dz / dist;
                strength = (desiredGap - dist) / desiredGap;
            }

            float weight = float.IsFinite(other.Weight) && other.Weight > 0f ? other.Weight : 1.0f;
            float scale = strength * weight * maxPushSpeed;
            pushX += nx * scale;
            pushZ += nz * scale;
        }

        if (!float.IsFinite(pushX) || !float.IsFinite(pushZ)) return (0f, 0f);
        float totalSq = pushX * pushX + pushZ * pushZ;
        if (totalSq > maxPushSpeed * maxPushSpeed)
        {
            float clamp = maxPushSpeed / MathF.Sqrt(totalSq);
            pushX *= clamp;
            pushZ *= clamp;
        }
        return (pushX, pushZ);
    }

    private static bool IsUsableNeighbour<T>(in NavSpatialEntry<T> other, float y, float verticalLimit) =>
        float.IsFinite(other.X) && float.IsFinite(other.Y) && float.IsFinite(other.Z)
        && MathF.Abs(other.Y - y) <= verticalLimit;

    private static int CompareItems<T>(T a, T b, IComparer<T>? orderComparer)
    {
        if (orderComparer is not null)
            return orderComparer.Compare(a, b);
        if (a is IComparable<T> typed)
            return typed.CompareTo(b);
        if (a is IComparable untyped)
            return untyped.CompareTo(b);
        return string.CompareOrdinal(a?.ToString(), b?.ToString());
    }
}

public sealed class NavDoorSpatialCache<TDoor>
{
    public const float DefaultDoorVerticalGapMeters = 2.5f;

    private readonly NavSpatialHash<TDoor> _hash;

    public NavDoorSpatialCache(float cellSizeMeters = 6.0f)
    {
        _hash = new NavSpatialHash<TDoor>(cellSizeMeters);
    }

    public bool IsDirty { get; private set; } = true;
    public int Revision { get; private set; }
    public int Count => _hash.Count;

    public void MarkDirty() => IsDirty = true;

    public void BeginRebuild() => _hash.Clear();

    public void AddDoor(TDoor door, float x, float y, float z, float triggerRadiusMeters = 1.5f) =>
        _hash.Add(door, x, y, z, triggerRadiusMeters, 1.0f);

    public void FinishRebuild()
    {
        IsDirty = false;
        Revision++;
    }

    public int QueryDoorsNear(
        float x,
        float y,
        float z,
        float reachMeters,
        List<NavSpatialEntry<TDoor>> results,
        float maxVerticalGapMeters = DefaultDoorVerticalGapMeters) =>
        _hash.QueryRadius(x, y, z, reachMeters, maxVerticalGapMeters, results);
}
