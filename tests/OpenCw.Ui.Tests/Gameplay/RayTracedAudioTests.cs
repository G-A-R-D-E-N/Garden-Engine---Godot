using System;
using System.Collections.Generic;
using System.Numerics;
using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class RayTracedAudioTests
{
    [Fact]
    public void MaterialTableOrdersTransmissionLossAndCutoffPhysically()
    {
        var glass = AcousticMaterialTable.Get(AcousticMaterialKind.Glass);
        var wood = AcousticMaterialTable.Get(AcousticMaterialKind.WoodThin);
        var concrete = AcousticMaterialTable.Get(AcousticMaterialKind.Concrete);
        var steel = AcousticMaterialTable.Get(AcousticMaterialKind.MetalThick);

        Assert.True(glass.TransmissionLossDb > wood.TransmissionLossDb);
        Assert.True(wood.TransmissionLossDb > concrete.TransmissionLossDb);
        Assert.True(concrete.TransmissionLossDb > steel.TransmissionLossDb);

        Assert.True(glass.TransmissionCutoffHz > wood.TransmissionCutoffHz);
        Assert.True(wood.TransmissionCutoffHz > concrete.TransmissionCutoffHz);
        Assert.True(concrete.TransmissionCutoffHz > steel.TransmissionCutoffHz);
        Assert.True(steel.Reflectivity > AcousticMaterialTable.Get(AcousticMaterialKind.Carpet).Reflectivity);
    }

    [Fact]
    public void MaterialTagResolverMapsPhysicalSurfaceTokensWithoutSubstringOrPlaceNameFalsePositives()
    {
        Assert.Equal(AcousticMaterialKind.Concrete, AcousticMaterialTable.ResolveByTag("MaterialConcreteWall".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Concrete, AcousticMaterialTable.ResolveByTag("VaultConcreteWall".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Glass, AcousticMaterialTable.ResolveByTag("WindowGlassPane01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.WoodThin, AcousticMaterialTable.ResolveByTag("WoodThinPanel01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.WoodThick, AcousticMaterialTable.ResolveByTag("TimberBeamWall".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.MetalThin, AcousticMaterialTable.ResolveByTag("CorrugatedTinRoof".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.MetalThin, AcousticMaterialTable.ResolveByTag("Metal_Thin_Panel".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.MetalThick, AcousticMaterialTable.ResolveByTag("BulkheadSteel01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Earth, AcousticMaterialTable.ResolveByTag("TerrainCollision".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Foliage, AcousticMaterialTable.ResolveByTag("BushLeaves01".AsSpan()).Kind);

        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("LightingFixture01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("StreetLamp01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("EnvironmentRoot".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("RedRocket01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("OutdoorWall01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("V111Wall01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("SanctuaryHouse01".AsSpan()).Kind);
        Assert.Equal(AcousticMaterialKind.Default, AcousticMaterialTable.ResolveByTag("StadiumWall01".AsSpan()).Kind);
    }

    [Fact]
    public void DynamicReverbCountsUpwardRaysStrictlyByDirectionFlag()
    {
        var mat = AcousticMaterialTable.Get(AcousticMaterialKind.Concrete);
        ReadOnlySpan<AcousticRayHit> hits =
        [
            new AcousticRayHit(Vector3.UnitY, -Vector3.UnitY, 45f, mat, IsSkyMiss: true, IsUpwardRay: true),
            new AcousticRayHit(new Vector3(4f, 0f, 0f), new Vector3(0f, -0.5f, 0f), 4f, mat, IsSkyMiss: false, IsUpwardRay: false),
        ];
        var estimate = RayTracedAcousticsSolver.EvaluateDynamicReverb(hits, 45f);
        Assert.Equal(1f, estimate.OpenSkyRatio, 3);
    }

    [Fact]
    public void MultiWallTransmissionDifferentiatesConcreteWoodAndGlass()
    {
        var glassWall = BuildSingleWallBvh(AcousticMaterialKind.Glass);
        var woodWall = BuildSingleWallBvh(AcousticMaterialKind.WoodThin);
        var concreteWall = BuildSingleWallBvh(AcousticMaterialKind.Concrete);
        var doubleConcrete = BuildDoubleWallBvh(AcousticMaterialKind.Concrete);

        var listener = new Vector3(0f, 1.5f, -4f);
        var source = new Vector3(0f, 1.5f, 4f);

        var glassRes = TraceDirect(glassWall, listener, source);
        var woodRes = TraceDirect(woodWall, listener, source);
        var concreteRes = TraceDirect(concreteWall, listener, source);
        var doubleRes = TraceDirect(doubleConcrete, listener, source);

        Assert.Equal(1, glassRes.HitCount);
        Assert.Equal(1, woodRes.HitCount);
        Assert.Equal(1, concreteRes.HitCount);
        Assert.Equal(2, doubleRes.HitCount);

        Assert.True(glassRes.TransmissionLossDb > woodRes.TransmissionLossDb);
        Assert.True(woodRes.TransmissionLossDb > concreteRes.TransmissionLossDb);
        Assert.True(concreteRes.TransmissionLossDb > doubleRes.TransmissionLossDb);

        Assert.True(glassRes.CutoffHz > woodRes.CutoffHz);
        Assert.True(woodRes.CutoffHz > concreteRes.CutoffHz);
        Assert.True(concreteRes.CutoffHz > doubleRes.CutoffHz);
    }

    [Fact]
    public void OpenDoorwayDiffractionImprovesAudibilityAndSteersApparentSource()
    {
        var solidWall = BuildSingleWallBvh(AcousticMaterialKind.Concrete);
        var doorwayWall = BuildWallWithDoorwayBvh(AcousticMaterialKind.Concrete, doorwayCenterX: 1.8f, doorwayHalfWidth: 0.7f);

        var listener = new Vector3(0f, 1.5f, -3f);
        var source = new Vector3(0f, 1.5f, 3f);

        var solidSol = EvaluateFullEmitter(solidWall, listener, source);
        var doorwaySol = EvaluateFullEmitter(doorwayWall, listener, source);

        Assert.Equal(0f, solidSol.DiffractionWeight01, 3);
        Assert.True(doorwaySol.DiffractionWeight01 > 0.25f);
        Assert.True(doorwaySol.EffectiveVolumeOffsetDb > solidSol.EffectiveVolumeOffsetDb + 2f);
        Assert.True(doorwaySol.EffectiveCutoffHz > solidSol.EffectiveCutoffHz);
        Assert.True(doorwaySol.ApparentSourcePosition.X > 0.35f);
    }

    [Fact]
    public void CornerDiffractionBendsAroundLShapedHallway()
    {
        var tris = new List<AcousticTriangle>();
        AcousticBvh.AddBox(tris, new Vector3(-6f, 0f, -0.25f), new Vector3(1.1f, 3.5f, 0.25f), AcousticMaterialKind.Concrete);
        var bvh = new AcousticBvh(tris);

        var listener = new Vector3(-1f, 1.5f, -2.5f);
        var source = new Vector3(-1f, 1.5f, 2.5f);

        var sol = EvaluateFullEmitter(bvh, listener, source);

        Assert.True(sol.WallHits >= 1);
        Assert.True(sol.DiffractionWeight01 > 0.2f);
        Assert.True(sol.ApparentSourcePosition.X > source.X);
    }

    [Fact]
    public void EarlyReflectionsAndRt60DistinguishMetalBunkerBrickAlleyTinRoofAndOpenField()
    {
        var bunker = BuildEnclosedRoomBvh(4f, 3f, 4f, AcousticMaterialKind.MetalThick);
        var alley = BuildBrickAlleyBvh(width: 6f, height: 12f, length: 30f);
        var tinOverhang = BuildTinRoofOverhangBvh(roofHeight: 2.6f, halfSpan: 5f);
        var openField = BuildOpenFieldBvh();

        var center = new Vector3(0f, 1.5f, 0f);
        var bunkerEnv = TraceRoom(bunker, center, out var bunkerEarly);
        var alleyEnv = TraceRoom(alley, center, out var alleyEarly);
        var overhangEnv = TraceRoom(tinOverhang, center, out var overhangEarly);
        var fieldEnv = TraceRoom(openField, center, out var fieldEarly);

        Assert.True(bunkerEnv.OpenSkyRatio < 0.05f);
        Assert.True(fieldEnv.OpenSkyRatio > 0.85f);
        Assert.True(alleyEnv.OpenSkyRatio > bunkerEnv.OpenSkyRatio && alleyEnv.OpenSkyRatio < fieldEnv.OpenSkyRatio);
        Assert.True(bunkerEnv.Rt60Seconds > fieldEnv.Rt60Seconds + 0.3f);
        Assert.True(bunkerEnv.Reverb.Wet > fieldEnv.Reverb.Wet + 0.1f);
        Assert.True(bunkerEarly.ActiveTapCount >= 2);
        Assert.True(bunkerEarly.Tap0.LevelDb > fieldEarly.Tap0.LevelDb + 6f);
        Assert.True(bunkerEarly.Feedback0LowPassHz > 6000f);
        Assert.True(alleyEarly.ActiveTapCount >= 1);
        Assert.True(overhangEarly.ActiveTapCount >= 1);
        Assert.True(overhangEnv.ShelterFactor > fieldEnv.ShelterFactor + 0.25f);
    }

    [Fact]
    public void InteriorToExteriorTransitionSmoothsCleanlyWithoutJumpsOrNans()
    {
        var bunker = BuildEnclosedRoomBvh(6f, 3.2f, 6f, AcousticMaterialKind.Concrete);
        var field = BuildOpenFieldBvh();
        var interiorRoom = TraceRoom(bunker, new Vector3(0f, 1.5f, 0f), out var interiorEarly);
        var exteriorRoom = TraceRoom(field, new Vector3(0f, 1.5f, 0f), out var exteriorEarly);

        var curRev = interiorRoom.Reverb;
        var tgtRev = exteriorRoom.Reverb;
        var curEarly = interiorEarly;
        float prevWet = curRev.Wet;
        for (int step = 0; step < 30; step++)
        {
            curRev = RayTracedAcousticsSolver.SmoothReverb(in curRev, in tgtRev, 1f / 60f, 0.18f);
            curEarly = RayTracedAcousticsSolver.SmoothEarlyReflections(in curEarly, in exteriorEarly, 1f / 60f, 0.18f);
            Assert.True(float.IsFinite(curRev.Wet) && float.IsFinite(curRev.RoomSize) && float.IsFinite(curRev.PredelayMs));
            Assert.True(MathF.Abs(curRev.Wet - prevWet) < 0.05f);
            prevWet = curRev.Wet;
        }
        Assert.True(curRev.Wet < interiorRoom.Reverb.Wet);
    }

    [Fact]
    public void AspcBlendPreservesArtisticOverrideAndWeatherShelterMufflesUnderRoof()
    {
        var bunker = BuildEnclosedRoomBvh(8f, 4f, 8f, AcousticMaterialKind.Concrete);
        var room = TraceRoom(bunker, new Vector3(0f, 1.5f, 0f), out _);
        var aspc = new ReverbMix(0.85f, 0.25f, 0.90f, 0.40f, 1f, 35f);

        var blended = RayTracedAcousticsSolver.BlendWithAcousticSpace(in room, aspc, aspcIsInterior: true);

        Assert.InRange(blended.RoomSize, MathF.Min(room.Reverb.RoomSize, aspc.RoomSize), MathF.Max(room.Reverb.RoomSize, aspc.RoomSize));
        Assert.InRange(blended.Wet, MathF.Min(room.Reverb.Wet, aspc.Wet), MathF.Max(room.Reverb.Wet, aspc.Wet));

        float openRainDb = RayTracedAcousticsSolver.EvaluateWeatherShelterAttenuationDb(1f, 1f, isInterior: false);
        float overhangRainDb = RayTracedAcousticsSolver.EvaluateWeatherShelterAttenuationDb(0.45f, 0.0f, isInterior: false);
        float interiorRainDb = RayTracedAcousticsSolver.EvaluateWeatherShelterAttenuationDb(0.05f, 0.0f, isInterior: true);

        Assert.Equal(0f, openRainDb, 3);
        Assert.True(overhangRainDb < -6f);
        Assert.True(interiorRainDb < overhangRainDb);
    }

    [Fact]
    public void PrioritySchedulerRespectsTierRatesAndMovementCache()
    {
        var budget = AudioSpatialPolicy.BudgetFor(SpatialAudioQuality.Medium);
        var p0 = new Vector3(0f, 1.5f, 0f);
        var pSmall = new Vector3(0.05f, 1.5f, 0f);
        var pMoved = new Vector3(0.5f, 1.5f, 0f);

        var same = new AudioRayTraceSnapshot(p0, p0, p0, p0, true);
        var smallMove = new AudioRayTraceSnapshot(pSmall, p0, p0, p0, true);
        var bigMove = new AudioRayTraceSnapshot(pMoved, p0, p0, p0, true);

        Assert.True(AudioRayScheduler.NeedsTrace(AudioRayPriority.Tier1Critical, 0.05f, in same, in budget));
        Assert.False(AudioRayScheduler.NeedsTrace(AudioRayPriority.Tier3Ambient, 0.4f, in smallMove, in budget));
        Assert.True(AudioRayScheduler.NeedsTrace(AudioRayPriority.Tier3Ambient, 0.4f, in bigMove, in budget));
        Assert.True(AudioRayScheduler.PriorityScore(AudioRayPriority.Tier1Critical, 0.05f, 8f, in budget)
            > AudioRayScheduler.PriorityScore(AudioRayPriority.Tier3Ambient, 0.5f, 8f, in budget));
    }

    [Fact]
    public void DenseUrbanBvhAndSolverWorkloadHasZeroSteadyAllocations()
    {
        var bvh = BuildDenseBostonBlockBvh();
        var budget = AudioSpatialPolicy.BudgetFor(SpatialAudioQuality.Medium);
        var emitterPos = new Vector3[48];
        var emitterPrio = new AudioRayPriority[48];
        for (int i = 0; i < emitterPos.Length; i++)
        {
            float angle = i * (MathF.PI * 2f / emitterPos.Length);
            float radius = 4f + (i % 6) * 5f;
            emitterPos[i] = new Vector3(MathF.Cos(angle) * radius, 1.5f, MathF.Sin(angle) * radius);
            emitterPrio[i] = i < 6 ? AudioRayPriority.Tier1Critical : i < 20 ? AudioRayPriority.Tier2Standard : AudioRayPriority.Tier3Ambient;
        }

        var envHits = new AcousticRayHit[32];
        var envSecond = new AcousticRayHit[32];
        var directHits = new AcousticRayHit[6];
        var diffPaths = new DiffractionPath[4];
        var dirs = RayTracedAcousticsSolver.EnvironmentRayDirections;
        int cursor = 0;

        for (int warm = 0; warm < 20; warm++)
            RunOneBenchFrame(bvh, new Vector3(warm * 0.1f, 1.6f, 0f), emitterPos, emitterPrio, envHits, envSecond, directHits, diffPaths, dirs, in budget, ref cursor);

        const int Frames = 120;
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < Frames; f++)
        {
            var listener = new Vector3(MathF.Sin(f * 0.05f) * 3f, 1.6f, f * 0.08f);
            RunOneBenchFrame(bvh, listener, emitterPos, emitterPrio, envHits, envSecond, directHits, diffPaths, dirs, in budget, ref cursor);
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, allocAfter - allocBefore);
    }

    private static void RunOneBenchFrame(
        AcousticBvh bvh,
        Vector3 listener,
        Vector3[] emitterPos,
        AudioRayPriority[] emitterPrio,
        AcousticRayHit[] envHits,
        AcousticRayHit[] envSecond,
        AcousticRayHit[] directHits,
        DiffractionPath[] diffPaths,
        ReadOnlySpan<Vector3> dirs,
        in AudioRayBudget budget,
        ref int cursor)
    {
        for (int i = 0; i < budget.EnvironmentRaysPerFrame; i++)
        {
            int slot = cursor++ & 31;
            var dir = dirs[slot];
            if (bvh.TraceClosest(listener, dir, 0.05f, 45f, out var hit))
                envHits[slot] = hit;
            else
                envHits[slot] = new AcousticRayHit(dir, -dir, 45f, AcousticMaterialTable.Get(AcousticMaterialKind.Default), true);
        }
        _ = RayTracedAcousticsSolver.EvaluateDynamicReverb(envHits, 45f);
        _ = RayTracedAcousticsSolver.EvaluateEarlyReflections(Vector3.UnitX, envHits, envSecond.AsSpan(0, 4), listener);

        int raysBudget = budget.MaxEmitterRaysPerFrame;
        int used = 0;
        for (int e = 0; e < emitterPos.Length && used < raysBudget; e++)
        {
            if (emitterPrio[e] == AudioRayPriority.Tier3Ambient && ((e + cursor) & 3) != 0) continue;
            int hits = bvh.TraceAllHits(listener, emitterPos[e], directHits.AsSpan(0, budget.MaxWallPenetrations));
            used += hits + 1;
            int diffs = 0;
            if (hits > 0)
            {
                diffs = bvh.ProbeDiffractionPaths(listener, emitterPos[e], directHits[0].Point, 1.5f, diffPaths.AsSpan(0, 2));
                used += diffs * 2;
            }
            var input = new EmitterTraceInput(listener, emitterPos[e], 5000f, -24f, OcclusionProfile.Default);
            _ = RayTracedAcousticsSolver.EvaluateEmitter(in input, directHits.AsSpan(0, hits), diffPaths.AsSpan(0, diffs));
        }
    }

    private static DirectTransmissionResult TraceDirect(AcousticBvh bvh, Vector3 listener, Vector3 source)
    {
        Span<AcousticRayHit> hits = stackalloc AcousticRayHit[6];
        int count = bvh.TraceAllHits(listener, source, hits);
        return RayTracedAcousticsSolver.EvaluateDirectTransmission(hits[..count], 5000f, -24f, OcclusionProfile.Default);
    }

    private static EmitterAcousticSolution EvaluateFullEmitter(AcousticBvh bvh, Vector3 listener, Vector3 source)
    {
        Span<AcousticRayHit> hits = stackalloc AcousticRayHit[6];
        int count = bvh.TraceAllHits(listener, source, hits);
        Span<DiffractionPath> paths = stackalloc DiffractionPath[4];
        int diffCount = count > 0 ? bvh.ProbeDiffractionPaths(listener, source, hits[0].Point, 1.75f, paths) : 0;
        var input = new EmitterTraceInput(listener, source, 5000f, -24f, OcclusionProfile.Default);
        return RayTracedAcousticsSolver.EvaluateEmitter(in input, hits[..count], paths[..diffCount]);
    }

    private static DynamicRoomEstimate TraceRoom(AcousticBvh bvh, Vector3 origin, out EarlyReflectionFrame early)
    {
        var dirs = RayTracedAcousticsSolver.EnvironmentRayDirections;
        var hits = new AcousticRayHit[dirs.Length];
        for (int i = 0; i < dirs.Length; i++)
        {
            if (bvh.TraceClosest(origin, dirs[i], 0.05f, 45f, out var hit))
                hits[i] = hit;
            else
                hits[i] = new AcousticRayHit(dirs[i], -dirs[i], 45f, AcousticMaterialTable.Get(AcousticMaterialKind.Default), true, dirs[i].Y > 0.12f);
        }
        early = RayTracedAcousticsSolver.EvaluateEarlyReflections(Vector3.UnitX, hits, ReadOnlySpan<AcousticRayHit>.Empty, origin);
        return RayTracedAcousticsSolver.EvaluateDynamicReverb(hits, 45f);
    }

    private static AcousticBvh BuildSingleWallBvh(AcousticMaterialKind material)
    {
        var tris = new List<AcousticTriangle>();
        AcousticBvh.AddBox(tris, new Vector3(-10f, 0f, -0.15f), new Vector3(10f, 6f, 0.15f), material);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildDoubleWallBvh(AcousticMaterialKind material)
    {
        var tris = new List<AcousticTriangle>();
        AcousticBvh.AddBox(tris, new Vector3(-10f, 0f, -1.0f), new Vector3(10f, 6f, -0.8f), material);
        AcousticBvh.AddBox(tris, new Vector3(-10f, 0f, 0.8f), new Vector3(10f, 6f, 1.0f), material);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildWallWithDoorwayBvh(AcousticMaterialKind material, float doorwayCenterX, float doorwayHalfWidth)
    {
        var tris = new List<AcousticTriangle>();
        float leftEdge = doorwayCenterX - doorwayHalfWidth;
        float rightEdge = doorwayCenterX + doorwayHalfWidth;
        AcousticBvh.AddBox(tris, new Vector3(-10f, 0f, -0.15f), new Vector3(leftEdge, 6f, 0.15f), material);
        AcousticBvh.AddBox(tris, new Vector3(rightEdge, 0f, -0.15f), new Vector3(10f, 6f, 0.15f), material);
        AcousticBvh.AddBox(tris, new Vector3(leftEdge, 2.5f, -0.15f), new Vector3(rightEdge, 6f, 0.15f), material);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildEnclosedRoomBvh(float width, float height, float depth, AcousticMaterialKind material)
    {
        var tris = new List<AcousticTriangle>();
        float hx = width * 0.5f, hz = depth * 0.5f;
        AcousticBvh.AddBox(tris, new Vector3(-hx - 0.2f, 0f, -hz), new Vector3(-hx, height, hz), material);
        AcousticBvh.AddBox(tris, new Vector3(hx, 0f, -hz), new Vector3(hx + 0.2f, height, hz), material);
        AcousticBvh.AddBox(tris, new Vector3(-hx, 0f, -hz - 0.2f), new Vector3(hx, height, -hz), material);
        AcousticBvh.AddBox(tris, new Vector3(-hx, 0f, hz), new Vector3(hx, height, hz + 0.2f), material);
        AcousticBvh.AddBox(tris, new Vector3(-hx, -0.2f, -hz), new Vector3(hx, 0f, hz), material);
        AcousticBvh.AddBox(tris, new Vector3(-hx, height, -hz), new Vector3(hx, height + 0.2f, hz), material);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildBrickAlleyBvh(float width, float height, float length)
    {
        var tris = new List<AcousticTriangle>();
        float hx = width * 0.5f, hz = length * 0.5f;
        AcousticBvh.AddBox(tris, new Vector3(-hx - 0.3f, 0f, -hz), new Vector3(-hx, height, hz), AcousticMaterialKind.Brick);
        AcousticBvh.AddBox(tris, new Vector3(hx, 0f, -hz), new Vector3(hx + 0.3f, height, hz), AcousticMaterialKind.Brick);
        AcousticBvh.AddBox(tris, new Vector3(-hx, -0.2f, -hz), new Vector3(hx, 0f, hz), AcousticMaterialKind.Concrete);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildTinRoofOverhangBvh(float roofHeight, float halfSpan)
    {
        var tris = new List<AcousticTriangle>();
        AcousticBvh.AddBox(tris, new Vector3(-halfSpan, roofHeight, -halfSpan), new Vector3(halfSpan, roofHeight + 0.1f, halfSpan), AcousticMaterialKind.MetalThin);
        AcousticBvh.AddBox(tris, new Vector3(-30f, -0.2f, -30f), new Vector3(30f, 0f, 30f), AcousticMaterialKind.Earth);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildOpenFieldBvh()
    {
        var tris = new List<AcousticTriangle>();
        AcousticBvh.AddBox(tris, new Vector3(-60f, -0.2f, -60f), new Vector3(60f, 0f, 60f), AcousticMaterialKind.Earth);
        return new AcousticBvh(tris);
    }

    private static AcousticBvh BuildDenseBostonBlockBvh()
    {
        var tris = new List<AcousticTriangle>();
        AcousticBvh.AddBox(tris, new Vector3(-80f, -0.2f, -80f), new Vector3(80f, 0f, 80f), AcousticMaterialKind.Concrete);
        for (int gx = -2; gx <= 2; gx++)
        {
            for (int gz = -2; gz <= 2; gz++)
            {
                if (gx == 0 && gz == 0) continue;
                float cx = gx * 14f;
                float cz = gz * 14f;
                var mat = ((gx + gz) & 1) == 0 ? AcousticMaterialKind.Brick : AcousticMaterialKind.Concrete;
                AcousticBvh.AddBox(tris, new Vector3(cx - 4.5f, 0f, cz - 4.5f), new Vector3(cx + 4.5f, 14f, cz + 4.5f), mat);
            }
        }
        return new AcousticBvh(tris);
    }
}
