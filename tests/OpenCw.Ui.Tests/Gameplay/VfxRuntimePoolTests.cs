using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Vfx;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class VfxRuntimePoolTests
{
    private const string ImpactKey = "00B001:Fallout4.esm";
    private const string ImpactSetKey = "00B002:Fallout4.esm";
    private const string ExplosionKey = "00B003:Fallout4.esm";
    private const string ExplosionFallbackKey = "00B004:Fallout4.esm";
    private const string ProjectileKey = "00B005:Fallout4.esm";

    private static FakeRecordReader BuildReader()
    {
        var reader = new FakeRecordReader();
        var impact = reader.Add(ImpactKey, "IPCT");
        impact.Scalars["IPCT\\Model"] = @"Effects\ImpactConcrete.nif";
        impact.Scalars["IPCT\\EffectDuration"] = "1.75";

        var set = reader.Add(ImpactSetKey, "IPDS");
        set.Scalars["IPDS\\Impact"] = ImpactKey;

        var explosion = reader.Add(ExplosionKey, "EXPL");
        explosion.Scalars["EXPL\\Model"] = @"Effects\ExplosionNuke.nif";

        var fallbackExplosion = reader.Add(ExplosionFallbackKey, "EXPL");
        fallbackExplosion.Scalars["EXPL\\ImpactDataSet"] = ImpactSetKey;

        var proj = reader.Add(ProjectileKey, "PROJ");
        proj.Scalars["PROJ\\MuzzleFlashModel"] = @"Effects\MuzzleFlashLaser.nif";
        proj.Scalars["PROJ\\MuzzleFlashDuration"] = "0.18";
        return reader;
    }

    [Fact]
    public void ParticlePoolEnforcesCapacityEvictsOldestExpiresAndClears()
    {
        var pool = new VfxParticlePool<string>(capacity: 2);
        var scratch = new List<string>();

        Assert.True(pool.TryAdd("a", 1.0, 4.0, out var evicted));
        Assert.Null(evicted);
        Assert.True(pool.TryAdd("b", double.NaN, 3.0, out evicted));
        Assert.Null(evicted);
        Assert.Equal(2, pool.ActiveCount);

        Assert.True(pool.TryAdd("c", 2.0, 4.0, out evicted));
        Assert.Equal("a", evicted);
        Assert.Equal(2, pool.ActiveCount);

        Assert.Equal(0, pool.Advance(double.NaN, scratch));
        Assert.Equal(0, pool.Advance(-1.0, scratch));

        Assert.Equal(1, pool.Advance(2.1, scratch));
        Assert.Single(scratch);
        Assert.Equal("c", scratch[0]);
        Assert.Equal(1, pool.ActiveCount);

        Assert.Equal(1, pool.Clear(scratch));
        Assert.Single(scratch);
        Assert.Equal("b", scratch[0]);
        Assert.Equal(0, pool.ActiveCount);
    }

    [Fact]
    public void ImpactResolverReadsIpctExplAndProjStrictlyViaRecordReader()
    {
        var reader = BuildReader();
        var pos = new EngineVector3(10, 20, 30);
        var norm = new EngineVector3(0, 0, 1);

        var impact = VfxImpactResolver.ForImpact(reader, ImpactKey, pos, norm);
        Assert.NotNull(impact);
        Assert.Equal(@"Effects\ImpactConcrete.nif", impact.ModelPath);
        Assert.Equal(1.75, impact.DurationSeconds);

        var directExpl = VfxImpactResolver.ForExplosion(reader, ExplosionKey, pos);
        Assert.NotNull(directExpl);
        Assert.Equal(@"Effects\ExplosionNuke.nif", directExpl.ModelPath);
        Assert.Equal(VfxImpactResolver.DefaultExplosionDurationSeconds, directExpl.DurationSeconds);

        var fallbackExpl = VfxImpactResolver.ForExplosion(reader, ExplosionFallbackKey, pos);
        Assert.NotNull(fallbackExpl);
        Assert.Equal(@"Effects\ImpactConcrete.nif", fallbackExpl.ModelPath);

        var bad = new EngineVector3(double.NaN, 0, 0);
        Assert.Null(VfxImpactResolver.ForImpact(reader, ImpactKey, bad, norm));
        Assert.Null(VfxImpactResolver.ForExplosion(reader, ExplosionKey, bad));
        Assert.Null(VfxImpactResolver.ForImpact(reader, ExplosionKey, pos, norm));
    }

    [Fact]
    public void ModelLookupCacheRetriesTransientFailuresWarnsOnceAndCachesSuccess()
    {
        var cache = new VfxModelLookupCache();
        int attempts = 0;

        Assert.Null(cache.GetOrResolve("impact|1", hasLoadOrder: false, () =>
        {
            attempts++;
            return ((@"Effects\ImpactConcrete.nif", 1.0), true);
        }));
        Assert.Equal(0, attempts);

        int transientAttempts = 0;
        int warnings = 0;
        Assert.Null(cache.GetOrResolve("expl|flaky", hasLoadOrder: true, () =>
        {
            transientAttempts++;
            if (cache.ShouldWarnFailure("expl|flaky")) warnings++;
            return (null, false);
        }));
        Assert.Null(cache.GetOrResolve("expl|flaky", hasLoadOrder: true, () =>
        {
            transientAttempts++;
            if (cache.ShouldWarnFailure("expl|flaky")) warnings++;
            return (null, false);
        }));
        Assert.Equal(2, transientAttempts);
        Assert.Equal(1, warnings);

        var recovered = cache.GetOrResolve("expl|flaky", hasLoadOrder: true, () =>
        {
            transientAttempts++;
            return ((@"Effects\Recovered.nif", 1.5), true);
        });
        Assert.NotNull(recovered);
        Assert.Equal(@"Effects\Recovered.nif", recovered.Value.ModelPath);
        Assert.Equal(3, transientAttempts);

        var cached = cache.GetOrResolve("expl|flaky", hasLoadOrder: true, () =>
        {
            transientAttempts++;
            return (null, false);
        });
        Assert.Equal(recovered, cached);
        Assert.Equal(3, transientAttempts);

        int emptyAttempts = 0;
        Assert.Null(cache.GetOrResolve("impact|none", hasLoadOrder: true, () =>
        {
            emptyAttempts++;
            return (null, true);
        }));
        Assert.Null(cache.GetOrResolve("impact|none", hasLoadOrder: true, () =>
        {
            emptyAttempts++;
            return ((@"Effects\ShouldNotRun.nif", 1.0), true);
        }));
        Assert.Equal(1, emptyAttempts);
    }

    [Fact]
    public void VfxPlaybackServiceBoundsParticlesPlaysImpactsAndRejectsNan()
    {
        var reader = BuildReader();
        var service = new VfxPlaybackService(maxActiveParticles: 2);
        var pos = new EngineVector3(1, 2, 3);
        var dir = new EngineVector3(0, 1, 0);

        Assert.True(service.PlayParticles(VfxImpactResolver.ForImpact(reader, ImpactKey, pos, dir)!));
        Assert.True(service.PlayParticles(VfxImpactResolver.ForExplosion(reader, ExplosionKey, pos)!));
        Assert.Equal(2, service.ActiveParticles);

        Assert.True(service.PlayParticles(VfxImpactResolver.ForImpact(reader, ImpactKey, pos, dir, defaultDurationSeconds: 0.25)! with { DurationSeconds = 0.25 }));
        Assert.Equal(2, service.ActiveParticles);

        Assert.False(service.PlayParticles(new ParticleEffectEvent(@"Effects\Bad.nif", ImpactKey, null, new EngineVector3(double.PositiveInfinity, 0, 0), dir, 1.0)));
        Assert.Equal(2, service.ActiveParticles);

        Assert.Equal(1, service.Advance(0.5));
        Assert.Equal(1, service.ActiveParticles);
        Assert.Equal(1, service.Advance(4.0));
        Assert.Equal(0, service.ActiveParticles);
    }

    [Fact]
    public void VolumePoolSelectorAppliesHysteresisBucketCapsAndRejectsNan()
    {
        var candidates = new List<VfxVolumeCandidate>
        {
            new("far", 125.0, false, 0),
            new("live_hysteresis", 105.0, true, 0),
            new("nan_entry", double.NaN, true, 0),
            new("stove_b", 20.0, false, 0),
            new("stove_a", 20.0, false, 0),
            new("ind_1", 15.0, false, 1),
            new("ind_2", 30.0, false, 1),
        };
        var selected = new List<string>();

        var cutoff = VfxVolumePoolSelector.SelectClosest(candidates, range: 100.0, keepExtra: 10.0, maxCount: 3, selected);
        Assert.Equal(["ind_1", "stove_a", "stove_b"], selected);
        Assert.Equal(30.0, cutoff);

        cutoff = VfxVolumePoolSelector.SelectClosest(candidates, range: 100.0, keepExtra: 10.0, maxCount: 5, selected);
        Assert.Equal(double.PositiveInfinity, cutoff);
        Assert.Equal("live_hysteresis", selected[^1]);

        cutoff = VfxVolumePoolSelector.SelectClosest(candidates, range: 100.0, keepExtra: 10.0, maxCount: 0, selected);
        Assert.Equal(double.PositiveInfinity, cutoff);
        Assert.Empty(selected);

        VfxVolumePoolSelector.SelectByBucket(candidates, range: 100.0, keepExtra: 10.0, bucket0Max: 2, bucket1Max: 1, selected);
        Assert.Equal(["ind_1", "stove_a", "stove_b"], selected);

        VfxVolumePoolSelector.SelectByBucket(candidates, range: 100.0, keepExtra: 10.0, bucket0Max: 4, bucket1Max: 1, selected);
        Assert.Contains("live_hysteresis", selected);
        Assert.DoesNotContain("far", selected);
        Assert.DoesNotContain("nan_entry", selected);
        Assert.DoesNotContain("ind_2", selected);
    }
}
