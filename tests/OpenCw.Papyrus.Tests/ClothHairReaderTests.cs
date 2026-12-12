using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Cloth;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;

namespace OpenCommonwealth.Tests.Papyrus;

public sealed class ClothHairReaderTests
{
    private sealed class CountingSource : IRecordSource
    {
        public int EnvironmentReads { get; private set; }

        public RadicleEnvironment Environment
        {
            get
            {
                EnvironmentReads++;
                return null!;
            }
        }

        public StringTables Strings => null!;
    }

    [Fact]
    public void RecordClothAssetSourceReadsThroughTheInjectedArchiveDoorway()
    {
        var reads = new List<string>();
        var source = new CountingSource();
        var assets = new RecordClothAssetSource(source, entry =>
        {
            reads.Add(entry);
            return [7, 8];
        });

        Assert.Same(source, assets.Source);
        Assert.Equal(new byte[] { 7, 8 }, assets.Read("meshes/test.nif"));
        Assert.Null(assets.Read("../meshes/test.nif"));
        Assert.Equal(["meshes/test.nif"], reads);
        Assert.Equal(0, source.EnvironmentReads);
    }

    [Fact]
    public void ActorPresentationServiceCachesReaderResultsAndFallsBackToSinkWithoutReader()
    {
        var calibration = ClothHairChainBuilder.Calibrate(ClothPresets.HeavyCoatWool, null, 0f, "test");
        var chain = new ClothChain(
            "parent",
            ["parent", "tip"],
            [new ClothChainLink(0.25f, 0.5f, 1f, 0.75f)]);
        var visual = new NpcVisual(default, null, null, true, null, null,
            [new NpcVisualPart("meshes/clothes/test/test.nif", 0u, NpcVisualSource.Outfit)], null, []);
        var reader = new RadicleClothHairReader(
            new RecordClothAssetSource(new CountingSource(), _ => null),
            (npc, level, seed) => visual);
        var record = default(Radicle.Interop.Record);
        int resolves = 0;
        var service = new ActorPresentationService(
            clothReader: reader,
            resolveActor: (npcKey, refKey) =>
            {
                resolves++;
                Assert.Equal("npc", npcKey);
                Assert.Equal("ref", refKey);
                return (record, (ushort)3, 42UL);
            });

        Assert.NotNull(service.ClothHairFor("actor", "npc", "ref"));
        Assert.NotNull(service.ClothHairFor("actor", "npc", "ref"));
        Assert.Empty(service.ChainsFor("actor", "npc", "ref"));
        Assert.Empty(service.ChainsFor("actor", "npc", "ref"));
        Assert.Equal(3, resolves);

        var sink = new SinkStub(calibration, [chain]);
        var fallback = new ActorPresentationService(sink);
        Assert.Same(calibration, fallback.ClothHairFor("actor", "npc", "ref"));
        Assert.Same(chain, Assert.Single(fallback.ChainsFor("actor", "npc", "ref")));
        Assert.Equal(1, sink.CalibrationCalls);
        Assert.Equal(1, sink.ChainCalls);
    }

    private sealed class SinkStub : IActorPresentationService
    {
        private readonly ClothHairCalibration _calibration;
        private readonly ClothChain[] _chains;

        public SinkStub(ClothHairCalibration calibration, ClothChain[] chains)
        {
            _calibration = calibration;
            _chains = chains;
        }
        public int CalibrationCalls { get; private set; }
        public int ChainCalls { get; private set; }

        public ClothHairCalibration? ClothHairFor(string actorRefKey, string npcKey, string refKey)
        {
            CalibrationCalls++;
            return _calibration;
        }

        public ClothChain[] ChainsFor(string actorRefKey, string npcKey, string refKey)
        {
            ChainCalls++;
            return _chains;
        }

        public bool PlayIdleAnimation(string actorRefKey, string idleKey) => false;
        public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) => false;
        public bool SendAnimationEvent(string refKey, string eventName) => false;
        public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => false;
        public bool ClearLookAtTarget(string actorRefKey) => false;
        public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => false;
        public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => false;
        public bool ClearExpressionOverride(string actorRefKey) => false;
        public bool AttachHeadPart(string actorRefKey, string headPartKey) => false;
        public bool UpdateBodyPreset(string actorRefKey, string presetJson) => false;
    }
}
