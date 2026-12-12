using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavSpatialHashTests
{
    [Fact]
    public void QueryRadiusHandlesNegativeCellSeamsAndExcludesDistantEntries()
    {
        var hash = new NavSpatialHash<string>(4.0f);
        hash.Add("west", -0.4f, 0f, -0.3f, 0.5f);
        hash.Add("east", 0.6f, 0f, 0.4f, 0.5f);
        hash.Add("far", 12.0f, 0f, 12.0f, 0.5f);
        hash.Add("bad", float.NaN, 0f, 0f, 0.5f);

        Assert.Equal(3, hash.Count);

        var results = new List<NavSpatialEntry<string>>();
        int found = hash.QueryRadius(0f, 0f, 0f, 1.0f, 2.0f, results);
        Assert.Equal(2, found);
        Assert.Contains(results, e => e.Item == "west");
        Assert.Contains(results, e => e.Item == "east");
        Assert.DoesNotContain(results, e => e.Item == "far");
    }

    [Fact]
    public void QueryRadiusAndCrowdSolverIsolateStackedFloors()
    {
        var hash = new NavSpatialHash<int>(4.0f);
        hash.Add(1, 0f, 0f, 0f, 0.5f);
        hash.Add(2, 0.4f, 3.5f, 0f, 0.5f);
        hash.Add(3, 0.5f, 0.1f, 0f, 0.5f);

        var results = new List<NavSpatialEntry<int>>();
        hash.QueryRadius(0f, 0f, 0f, 1.5f, NavCrowdSolver.DefaultMaxVerticalGapMeters, results);
        Assert.Equal(2, results.Count);
        Assert.Contains(results, e => e.Item == 1);
        Assert.Contains(results, e => e.Item == 3);
        Assert.DoesNotContain(results, e => e.Item == 2);

        var (px, pz) = NavCrowdSolver.ComputeSeparation(1, 0f, 0f, 0f, 0.5f, results, 2.0f);
        Assert.True(px < -0.1f);
        Assert.InRange(pz, -1e-4f, 1e-4f);
    }

    [Fact]
    public void CrowdSolverClampsExcessPushAndSeparatesCoincidentActorsSymmetrically()
    {
        var sameSide = new List<NavSpatialEntry<int>>
        {
            new(1, 0f, 0f, 0f, 0.5f, 1.0f),
            new(2, 0.3f, 0f, 0f, 0.5f, 2.0f),
            new(3, 0.4f, 0f, 0f, 0.5f, 2.0f),
        };
        var (px, pz) = NavCrowdSolver.ComputeSeparation(1, 0f, 0f, 0f, 0.5f, sameSide, 1.5f);
        Assert.InRange(px, -1.5001f, -1.4999f);
        Assert.InRange(pz, -1e-4f, 1e-4f);

        var coincident = new List<NavSpatialEntry<int>>
        {
            new(1, 2f, 0f, 2f, 0.5f, 1.0f),
            new(9, 2f, 0f, 2f, 0.5f, 1.0f),
        };
        var (ax, az) = NavCrowdSolver.ComputeSeparation(1, 2f, 0f, 2f, 0.5f, coincident, 1.0f);
        var (bx, bz) = NavCrowdSolver.ComputeSeparation(9, 2f, 0f, 2f, 0.5f, coincident, 1.0f);
        Assert.InRange(ax + bx, -1e-5f, 1e-5f);
        Assert.InRange(az + bz, -1e-5f, 1e-5f);
        Assert.True(MathF.Abs(ax) > 0.5f);
    }

    [Fact]
    public void SpatialHashClampsHugeRadiiRejectsOverflowCoordsAndPrunesExcessBuckets()
    {
        var hash = new NavSpatialHash<int>(4.0f);
        hash.Add(1, 0f, 0f, 0f, 1e9f);
        hash.Add(2, 1e20f, 0f, 0f, 1.0f);
        Assert.Equal(1, hash.Count);

        var results = new List<NavSpatialEntry<int>>();
        int found = hash.QueryRadius(0f, 0f, 0f, 1e9f, 2.0f, results);
        Assert.Equal(1, found);
        Assert.Equal(0, hash.QueryRadius(1e20f, 0f, 0f, 5f, 2.0f, results));

        hash.Clear();
        for (int i = 0; i < NavSpatialHash<int>.MaxRetainedBuckets + 32; i++)
            hash.Add(i, i * 8f, 0f, 0f, 0.5f);
        Assert.True(hash.RetainedBucketCount > NavSpatialHash<int>.MaxRetainedBuckets);
        hash.Clear();
        Assert.Equal(0, hash.RetainedBucketCount);
    }

    [Fact]
    public void DoorSpatialCacheTracksDirtyStateRevisionsAndClearReuse()
    {
        var cache = new NavDoorSpatialCache<string>(6.0f);
        Assert.True(cache.IsDirty);
        Assert.Equal(0, cache.Revision);

        cache.BeginRebuild();
        cache.AddDoor("door_a", 10f, 0f, 10f, 1.5f);
        cache.AddDoor("door_b", 10f, 4.0f, 10f, 1.5f);
        cache.FinishRebuild();

        Assert.False(cache.IsDirty);
        Assert.Equal(1, cache.Revision);
        Assert.Equal(2, cache.Count);

        var hits = new List<NavSpatialEntry<string>>();
        cache.QueryDoorsNear(10.5f, 0.2f, 10.2f, 1.0f, hits);
        Assert.Single(hits);
        Assert.Equal("door_a", hits[0].Item);

        cache.MarkDirty();
        Assert.True(cache.IsDirty);
        cache.BeginRebuild();
        cache.AddDoor("door_c", -5f, 0f, -5f, 1.5f);
        cache.FinishRebuild();
        Assert.Equal(2, cache.Revision);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void SpatialHashMatchesBruteForceAtSettlementScale()
    {
        var rng = new Random(42);
        const int actorCount = 200;
        var actors = new NavSpatialEntry<int>[actorCount];
        var hash = new NavSpatialHash<int>(4.0f);

        for (int i = 0; i < actorCount; i++)
        {
            float x = (float)(rng.NextDouble() * 80.0 - 40.0);
            float y = (i % 3) * 3.0f;
            float z = (float)(rng.NextDouble() * 80.0 - 40.0);
            actors[i] = new NavSpatialEntry<int>(i, x, y, z, 0.45f, 1.0f);
            hash.Add(i, x, y, z, 0.45f, 1.0f);
        }

        var results = new List<NavSpatialEntry<int>>(16);
        for (int i = 0; i < actorCount; i++)
        {
            var a = actors[i];
            hash.QueryRadius(a.X, a.Y, a.Z, 2.0f, 1.5f, results);
            int expected = 0;
            for (int j = 0; j < actorCount; j++)
            {
                var b = actors[j];
                if (MathF.Abs(b.Y - a.Y) > 1.5f) continue;
                float combined = 2.0f + b.RadiusMeters;
                float dx = b.X - a.X;
                float dz = b.Z - a.Z;
                if (dx * dx + dz * dz <= combined * combined) expected++;
            }
            Assert.Equal(expected, results.Count);
        }
    }
}
