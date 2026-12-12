using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.Services.Worldspace;

// Single source of truth for exterior grid math, shared by the compiler and the streamer.
// FO4 cell = 4096 units. Axis map (project-wide): FO4 (x,y,z) -> Godot (x, z, -y); grid +Y maps
// to Godot -Z. Corner convention lives here and nowhere else -- round-trip checked by
// ToGrid(CellOrigin(g)) == g.
public static class WorldGrid
{
    public const float Fo4ToGodot = WorldScale.Fo4ToGodot;
    public const float CellSizeFo4 = 4096f;

    public const double CellSizeGodot = CellSizeFo4 * (double)WorldScale.Fo4ToGodot;

    // Worldspace-persistent (WRLD TopCell) refs are bucketed into 4x4-cell scenes.
    public const int PersistentBucketSize = 4;

    // Grid cell containing a Godot-space point. Godot -Z is grid +Y.
    public static Vector2I ToGrid(Vector3 godotPos)
    {
        int gx = (int)Math.Floor(godotPos.X / CellSizeGodot);
        int gy = (int)Math.Floor(-godotPos.Z / CellSizeGodot);
        return new Vector2I(gx, gy);
    }

    // Godot-space position of a cell's south-west corner (its FO4 (x*4096, y*4096) origin).
    public static Vector3 CellOrigin(Vector2I grid) =>
        new(grid.X * CellSizeGodot, 0.0, -grid.Y * CellSizeGodot);

    // Chebyshev (chessboard) distance -- the ring metric the streamer loads by.
    public static int Chebyshev(Vector2I a, Vector2I b) =>
        Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    // Floor division, correct for negative grid coordinates (C# / truncates toward zero).
    public static int FloorDiv(int a, int b)
    {
        int q = a / b;
        if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
        return q;
    }

    // 4x4-cell bucket a grid cell belongs to.
    public static Vector2I ToBucket(Vector2I grid) =>
        new(FloorDiv(grid.X, PersistentBucketSize), FloorDiv(grid.Y, PersistentBucketSize));

    // Bucket a raw FO4-unit position belongs to (persistent refs are keyed this way).
    public static Vector2I BucketOfFo4Position(float fo4X, float fo4Y)
    {
        int gx = (int)Math.Floor(fo4X / CellSizeFo4);
        int gy = (int)Math.Floor(fo4Y / CellSizeFo4);
        return ToBucket(new Vector2I(gx, gy));
    }

    // FO4-unit south-west corner of a bucket, used as the bucket scene's local origin.
    public static (float X, float Y) BucketOriginFo4(Vector2I bucket) =>
        (bucket.X * PersistentBucketSize * CellSizeFo4, bucket.Y * PersistentBucketSize * CellSizeFo4);
}

public static class StreamRing
{
    public readonly struct Load
    {
        public Load(Vector2I key, string resPath, int dist)
        {
            Key = key;
            ResPath = resPath;
            Dist = dist;
        }

        public Vector2I Key { get; }
        public string ResPath { get; }
        public int Dist { get; }
    }

    public sealed class Plan
    {
        public List<Load> Queue { get; } = new();
        public List<Vector2I> Keep { get; } = new();
    }

    public static IEnumerable<Vector2I> Ring(Vector2I cell, int radius)
    {
        for (int dy = -radius; dy <= radius; dy++)
        for (int dx = -radius; dx <= radius; dx++)
            yield return new Vector2I(cell.X + dx, cell.Y + dy);
    }

    public static bool Wanted(int dist, int radius) => dist <= radius;

    public static bool Evictable(int dist, int radius, int hysteresis) => dist > radius + hysteresis;

    public static bool Teleports(Vector2I from, Vector2I to, int radius) => WorldGrid.Chebyshev(to, from) > radius;

    public static int BucketSize(int manifestBucketSize) => manifestBucketSize > 0 ? manifestBucketSize : 4;

    public static int BucketDistance(Vector2I bucket, Vector2I cell, int bucketSize)
    {
        int minX = bucket.X * bucketSize, maxX = minX + bucketSize - 1;
        int minY = bucket.Y * bucketSize, maxY = minY + bucketSize - 1;
        int nx = Math.Clamp(cell.X, minX, maxX);
        int ny = Math.Clamp(cell.Y, minY, maxY);
        return Math.Max(Math.Abs(cell.X - nx), Math.Abs(cell.Y - ny));
    }

    public static bool Evicts(Vector2I key, Vector2I cell, bool persistent, int bucketSize, int radius, int hysteresis) =>
        Evictable(persistent ? BucketDistance(key, cell, bucketSize) : WorldGrid.Chebyshev(key, cell), radius, hysteresis);

    public static Plan CellPlan(WorldspaceManifest manifest, Vector2I cell, int radius, ICollection<Vector2I> known)
    {
        var plan = new Plan();
        foreach (var g in Ring(cell, radius))
        {
            if (!manifest.CellsByGrid.TryGetValue(g, out var entry)) continue;
            if (string.IsNullOrEmpty(entry.SceneResPath)) continue;
            if (known.Contains(g)) plan.Keep.Add(g);
            else plan.Queue.Add(new Load(g, entry.SceneResPath!, WorldGrid.Chebyshev(g, cell)));
        }
        return plan;
    }

    public static Plan BucketPlan(WorldspaceManifest manifest, Vector2I cell, int radius, int bucketSize, ICollection<Vector2I> known)
    {
        var plan = new Plan();
        foreach (var p in manifest.PersistentBuckets)
        {
            if (string.IsNullOrEmpty(p.SceneResPath)) continue;
            int dist = BucketDistance(p.BucketCoord, cell, bucketSize);
            if (!Wanted(dist, radius)) continue;
            if (known.Contains(p.BucketCoord)) plan.Keep.Add(p.BucketCoord);
            else plan.Queue.Add(new Load(p.BucketCoord, p.SceneResPath!, dist));
        }
        return plan;
    }
}
