using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Navigation;

public readonly record struct NavTileCoord(int X, int Z) : IComparable<NavTileCoord>
{
    public int CompareTo(NavTileCoord other)
    {
        int cmp = X.CompareTo(other.X);
        return cmp != 0 ? cmp : Z.CompareTo(other.Z);
    }
}

public readonly record struct NavAabb(float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ)
{
    public float SizeX => MathF.Max(0f, MaxX - MinX);
    public float SizeY => MathF.Max(0f, MaxY - MinY);
    public float SizeZ => MathF.Max(0f, MaxZ - MinZ);
    public float CenterX => (MinX + MaxX) * 0.5f;
    public float CenterY => (MinY + MaxY) * 0.5f;
    public float CenterZ => (MinZ + MaxZ) * 0.5f;
    public float FootprintArea => SizeX * SizeZ;

    public static NavAabb FromPoints(float ax, float ay, float az, float bx, float by, float bz) =>
        new(MathF.Min(ax, bx), MathF.Min(ay, by), MathF.Min(az, bz),
            MathF.Max(ax, bx), MathF.Max(ay, by), MathF.Max(az, bz));

    public NavAabb Expand(float horizontalMargin, float verticalMargin = 0f) =>
        new(MinX - horizontalMargin, MinY - verticalMargin, MinZ - horizontalMargin,
            MaxX + horizontalMargin, MaxY + verticalMargin, MaxZ + horizontalMargin);

    public NavAabb Merge(NavAabb other) =>
        new(MathF.Min(MinX, other.MinX), MathF.Min(MinY, other.MinY), MathF.Min(MinZ, other.MinZ),
            MathF.Max(MaxX, other.MaxX), MathF.Max(MaxY, other.MaxY), MathF.Max(MaxZ, other.MaxZ));

    public bool Intersects(NavAabb other) =>
        MinX <= other.MaxX && MaxX >= other.MinX
        && MinY <= other.MaxY && MaxY >= other.MinY
        && MinZ <= other.MaxZ && MaxZ >= other.MinZ;

    public bool IntersectsXz(NavAabb other) =>
        MinX <= other.MaxX && MaxX >= other.MinX
        && MinZ <= other.MaxZ && MaxZ >= other.MinZ;

    public bool ContainsXz(float x, float z) =>
        x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

    public bool IntersectsSegment(NavPoint3 a, NavPoint3 b)
    {
        float tMin = 0f;
        float tMax = 1f;
        if (!ClipAxis(a.X, b.X - a.X, MinX, MaxX, ref tMin, ref tMax)) return false;
        if (!ClipAxis(a.Y, b.Y - a.Y, MinY, MaxY, ref tMin, ref tMax)) return false;
        if (!ClipAxis(a.Z, b.Z - a.Z, MinZ, MaxZ, ref tMin, ref tMax)) return false;
        return tMax >= tMin;
    }

    private static bool ClipAxis(float origin, float delta, float min, float max, ref float tMin, ref float tMax)
    {
        if (MathF.Abs(delta) < 1e-6f)
            return origin >= min && origin <= max;
        float inv = 1f / delta;
        float t0 = (min - origin) * inv;
        float t1 = (max - origin) * inv;
        if (t0 > t1) (t0, t1) = (t1, t0);
        if (t0 > tMin) tMin = t0;
        if (t1 < tMax) tMax = t1;
        return tMax >= tMin;
    }
}

public enum NavEditKind
{
    ObstacleAdded,
    ObstacleRemoved,
    StructureAdded,
    StructureRemoved,
    StaticScrapped,
    CellFallback,
}

public enum NavUpdateMode
{
    None,
    ObstacleCut,
    TileRebake,
}

public enum NavBakePriority
{
    ImmediateNearPlayer = 0,
    ActiveWalkers = 1,
    BackgroundFallback = 2,
}

public readonly record struct NavObstacleFootprint(
    string Token,
    string CellKey,
    NavAabb Bounds,
    float YawRadians,
    bool CarvesNavmesh);

public sealed record NavEditEvent(
    string Token,
    string CellKey,
    NavEditKind Kind,
    NavAabb Bounds,
    float YawRadians = 0f);

public readonly record struct NavTileBakeJob(
    NavTileCoord Tile,
    string CellKey,
    NavAabb Bounds,
    NavAabb PaddedBounds,
    NavBakePriority Priority,
    long Revision);

public static class NavEditClassifier
{
    public const float MinStructuralAreaSqMeters = 1.0f;
    public const float MinStructuralHeightMeters = 0.35f;

    public static NavUpdateMode Classify(NavEditKind kind, NavAabb bounds) => kind switch
    {
        NavEditKind.StructureAdded or NavEditKind.StructureRemoved or NavEditKind.StaticScrapped or NavEditKind.CellFallback
            => NavUpdateMode.TileRebake,
        NavEditKind.ObstacleAdded or NavEditKind.ObstacleRemoved
            => bounds.FootprintArea >= MinStructuralAreaSqMeters && bounds.SizeY >= MinStructuralHeightMeters
                ? NavUpdateMode.TileRebake
                : NavUpdateMode.ObstacleCut,
        _ => NavUpdateMode.None,
    };
}

public static class NavTileGrid
{
    public const float DefaultTileSizeMeters = 16.0f;
    public const float MinTileSizeMeters = 16.0f;
    public const float MaxTileSizeMeters = 32.0f;
    public const float DefaultBorderPaddingMeters = 1.5f;

    public static float ClampTileSize(float tileSizeMeters) =>
        Math.Clamp(tileSizeMeters, MinTileSizeMeters, MaxTileSizeMeters);

    public static NavTileCoord TileOf(float x, float z, float tileSizeMeters = DefaultTileSizeMeters)
    {
        float size = ClampTileSize(tileSizeMeters);
        return new NavTileCoord((int)MathF.Floor(x / size), (int)MathF.Floor(z / size));
    }

    public static NavAabb TileBounds(NavTileCoord tile, float minY, float maxY, float tileSizeMeters = DefaultTileSizeMeters, float paddingMeters = 0f)
    {
        float size = ClampTileSize(tileSizeMeters);
        float minX = tile.X * size;
        float minZ = tile.Z * size;
        var box = new NavAabb(minX, minY, minZ, minX + size, maxY, minZ + size);
        return paddingMeters > 0f ? box.Expand(paddingMeters, 0f) : box;
    }

    public static IReadOnlyList<NavTileCoord> TilesOverlapping(
        NavAabb bounds,
        float tileSizeMeters = DefaultTileSizeMeters,
        float paddingMeters = DefaultBorderPaddingMeters)
    {
        float size = ClampTileSize(tileSizeMeters);
        var expanded = paddingMeters > 0f ? bounds.Expand(paddingMeters, 0f) : bounds;
        int minX = (int)MathF.Floor(expanded.MinX / size);
        int maxX = (int)MathF.Floor(expanded.MaxX / size);
        int minZ = (int)MathF.Floor(expanded.MinZ / size);
        int maxZ = (int)MathF.Floor(expanded.MaxZ / size);
        var tiles = new List<NavTileCoord>((maxX - minX + 1) * (maxZ - minZ + 1));
        for (int tx = minX; tx <= maxX; tx++)
        {
            for (int tz = minZ; tz <= maxZ; tz++)
                tiles.Add(new NavTileCoord(tx, tz));
        }
        return tiles;
    }
}

public sealed class NavObstacleRegistry
{
    private readonly Dictionary<string, NavObstacleFootprint> _byToken = new(StringComparer.Ordinal);

    public int Count => _byToken.Count;

    public void Register(NavObstacleFootprint footprint)
    {
        if (string.IsNullOrWhiteSpace(footprint.Token)) return;
        _byToken[footprint.Token] = footprint;
    }

    public bool Unregister(string token) =>
        !string.IsNullOrWhiteSpace(token) && _byToken.Remove(token);

    public bool TryGet(string token, out NavObstacleFootprint footprint) =>
        _byToken.TryGetValue(token, out footprint);

    public IReadOnlyList<NavObstacleFootprint> InCell(string cellKey)
    {
        var list = new List<NavObstacleFootprint>();
        foreach (var item in _byToken.Values)
            if (string.Equals(item.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) list.Add(item);
        return list;
    }

    public IReadOnlyList<string> RemoveCell(string cellKey)
    {
        var removed = new List<string>();
        foreach (var kvp in _byToken)
            if (string.Equals(kvp.Value.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) removed.Add(kvp.Key);
        foreach (var token in removed) _byToken.Remove(token);
        return removed;
    }

    public void Clear() => _byToken.Clear();
}

public sealed class NavDirtyScheduler
{
    public const double DefaultDebounceSeconds = 0.25;
    public const int DefaultMaxConcurrentBakes = 2;
    public const int DefaultMaxCachedTiles = 128;
    public const float DefaultNearPlayerRadiusMeters = 48.0f;

    private sealed class PendingTile
    {
        public required string CellKey;
        public NavAabb Bounds;
        public NavBakePriority Priority;
        public double ReadyAtSeconds;
        public long Revision;
    }

    private sealed class CachedTile
    {
        public required string CellKey;
        public long Revision;
        public double LastTouchedSeconds;
    }

    private readonly Dictionary<NavTileCoord, PendingTile> _pending = [];
    private readonly Dictionary<NavTileCoord, (string CellKey, long Revision)> _inFlight = [];
    private readonly Dictionary<NavTileCoord, CachedTile> _cached = [];
    private long _nextRevision;

    public float TileSizeMeters { get; }
    public float BorderPaddingMeters { get; }
    public double DebounceSeconds { get; }
    public int MaxConcurrentBakes { get; }
    public int MaxCachedTiles { get; }
    public float NearPlayerRadiusMeters { get; }

    public int PendingCount => _pending.Count;
    public int InFlightCount => _inFlight.Count;
    public int CachedCount => _cached.Count;

    public NavDirtyScheduler(
        float tileSizeMeters = NavTileGrid.DefaultTileSizeMeters,
        float borderPaddingMeters = NavTileGrid.DefaultBorderPaddingMeters,
        double debounceSeconds = DefaultDebounceSeconds,
        int maxConcurrentBakes = DefaultMaxConcurrentBakes,
        int maxCachedTiles = DefaultMaxCachedTiles,
        float nearPlayerRadiusMeters = DefaultNearPlayerRadiusMeters)
    {
        TileSizeMeters = NavTileGrid.ClampTileSize(tileSizeMeters);
        BorderPaddingMeters = MathF.Max(0.25f, borderPaddingMeters);
        DebounceSeconds = Math.Max(0.0, debounceSeconds);
        MaxConcurrentBakes = Math.Max(1, maxConcurrentBakes);
        MaxCachedTiles = Math.Max(1, maxCachedTiles);
        NearPlayerRadiusMeters = MathF.Max(TileSizeMeters, nearPlayerRadiusMeters);
    }

    public void MarkDirty(NavTileCoord tile, string cellKey, NavAabb bounds, double nowSeconds, NavBakePriority priority)
    {
        var tileBounds = NavTileGrid.TileBounds(tile, bounds.MinY, bounds.MaxY, TileSizeMeters);
        long rev = ++_nextRevision;
        double readyAt = nowSeconds + DebounceSeconds;
        if (_pending.TryGetValue(tile, out var existing))
        {
            existing.CellKey = cellKey;
            existing.Bounds = existing.Bounds.Merge(tileBounds);
            if (priority < existing.Priority) existing.Priority = priority;
            existing.ReadyAtSeconds = readyAt;
            existing.Revision = rev;
            return;
        }
        _pending[tile] = new PendingTile
        {
            CellKey = cellKey,
            Bounds = tileBounds,
            Priority = priority,
            ReadyAtSeconds = readyAt,
            Revision = rev,
        };
    }

    public int MarkBoundsDirty(string cellKey, NavAabb bounds, double nowSeconds, NavBakePriority priority)
    {
        var tiles = NavTileGrid.TilesOverlapping(bounds, TileSizeMeters, BorderPaddingMeters);
        foreach (var tile in tiles) MarkDirty(tile, cellKey, bounds, nowSeconds, priority);
        return tiles.Count;
    }

    public IReadOnlyList<NavTileBakeJob> DequeueReady(
        double nowSeconds,
        float playerX,
        float playerZ,
        IReadOnlyList<NavAabb>? walkerPathBounds = null)
    {
        int slots = MaxConcurrentBakes - _inFlight.Count;
        if (slots <= 0 || _pending.Count == 0) return Array.Empty<NavTileBakeJob>();

        float nearSq = NearPlayerRadiusMeters * NearPlayerRadiusMeters;
        var candidates = new List<(NavTileCoord Tile, PendingTile State, NavBakePriority EffectivePriority, float DistSq)>();
        foreach (var (tile, state) in _pending)
        {
            if (state.ReadyAtSeconds > nowSeconds || _inFlight.ContainsKey(tile)) continue;
            float dx = state.Bounds.CenterX - playerX;
            float dz = state.Bounds.CenterZ - playerZ;
            float distSq = dx * dx + dz * dz;
            var effective = state.Priority;
            if (distSq <= nearSq)
            {
                effective = NavBakePriority.ImmediateNearPlayer;
            }
            else if (effective > NavBakePriority.ActiveWalkers && walkerPathBounds is not null)
            {
                for (int i = 0; i < walkerPathBounds.Count; i++)
                {
                    if (state.Bounds.IntersectsXz(walkerPathBounds[i]))
                    {
                        effective = NavBakePriority.ActiveWalkers;
                        break;
                    }
                }
            }
            candidates.Add((tile, state, effective, distSq));
        }
        if (candidates.Count == 0) return Array.Empty<NavTileBakeJob>();

        candidates.Sort((a, b) =>
        {
            int cmp = a.EffectivePriority.CompareTo(b.EffectivePriority);
            if (cmp != 0) return cmp;
            cmp = a.DistSq.CompareTo(b.DistSq);
            return cmp != 0 ? cmp : a.Tile.CompareTo(b.Tile);
        });

        int take = Math.Min(slots, candidates.Count);
        var jobs = new List<NavTileBakeJob>(take);
        for (int i = 0; i < take; i++)
        {
            var c = candidates[i];
            _pending.Remove(c.Tile);
            _inFlight[c.Tile] = (c.State.CellKey, c.State.Revision);
            jobs.Add(new NavTileBakeJob(
                c.Tile,
                c.State.CellKey,
                c.State.Bounds,
                c.State.Bounds.Expand(BorderPaddingMeters, 1.0f),
                c.EffectivePriority,
                c.State.Revision));
        }
        return jobs;
    }

    public IReadOnlyList<NavTileCoord> CompleteBake(NavTileCoord tile, long revision, double nowSeconds, out bool stale)
    {
        stale = false;
        if (!_inFlight.TryGetValue(tile, out var flight))
        {
            stale = true;
            return Array.Empty<NavTileCoord>();
        }
        _inFlight.Remove(tile);
        if (flight.Revision != revision || _pending.ContainsKey(tile))
            stale = flight.Revision != revision;

        _cached[tile] = new CachedTile { CellKey = flight.CellKey, Revision = revision, LastTouchedSeconds = nowSeconds };
        if (_cached.Count <= MaxCachedTiles) return Array.Empty<NavTileCoord>();

        int toEvict = _cached.Count - MaxCachedTiles;
        var ordered = new List<(NavTileCoord Tile, double Touched)>(_cached.Count);
        foreach (var (coord, entry) in _cached)
            if (coord != tile) ordered.Add((coord, entry.LastTouchedSeconds));
        ordered.Sort((a, b) =>
        {
            int cmp = a.Touched.CompareTo(b.Touched);
            return cmp != 0 ? cmp : a.Tile.CompareTo(b.Tile);
        });
        var evicted = new List<NavTileCoord>(toEvict);
        for (int i = 0; i < toEvict && i < ordered.Count; i++)
        {
            _cached.Remove(ordered[i].Tile);
            evicted.Add(ordered[i].Tile);
        }
        return evicted;
    }

    public void CancelBake(NavTileCoord tile) => _inFlight.Remove(tile);

    public IReadOnlyList<NavTileCoord> EvictCell(string cellKey)
    {
        var pendingDrop = new List<NavTileCoord>();
        foreach (var (tile, state) in _pending)
            if (string.Equals(state.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) pendingDrop.Add(tile);
        foreach (var tile in pendingDrop) _pending.Remove(tile);

        var flightDrop = new List<NavTileCoord>();
        foreach (var (tile, state) in _inFlight)
            if (string.Equals(state.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) flightDrop.Add(tile);
        foreach (var tile in flightDrop) _inFlight.Remove(tile);

        var evicted = new List<NavTileCoord>();
        foreach (var (tile, state) in _cached)
            if (string.Equals(state.CellKey, cellKey, StringComparison.OrdinalIgnoreCase)) evicted.Add(tile);
        foreach (var tile in evicted) _cached.Remove(tile);
        return evicted;
    }
}

public static class NavEditEvents
{
    public static event Action<NavEditEvent>? Changed;

    public static void Publish(NavEditEvent edit) => Changed?.Invoke(edit);
}
