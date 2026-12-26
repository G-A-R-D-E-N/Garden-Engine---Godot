using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace OpenCommonwealth.Services.Worldspace;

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

    public static int GridRadius(int grids) => grids / 2;

    // Constraint: the centre holds until the focus is a whole cell from the centre cell's middle on either axis.
    public static Vector2I Centre(Vector2I centre, Vector3 focus) =>
        Math.Abs(focus.X / WorldGrid.CellSizeGodot - centre.X - 0.5) >= 1 || Math.Abs(-focus.Z / WorldGrid.CellSizeGodot - centre.Y - 0.5) >= 1
            ? WorldGrid.ToGrid(focus)
            : centre;

    public static IEnumerable<Vector2I> Entering(Vector2I centre, Vector2I next, int radius) =>
        Ring(next, radius).Where(cell => WorldGrid.Chebyshev(cell, centre) > radius);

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
