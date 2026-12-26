using System;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Placement;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class TvAndSpouseSpawnTests
{
    private const string TvRefKey = "04D1C6:Fallout4.esm";

    private static AnimationClip Clip(string animation, string node, int cycle, params AnimationKey[] keys) =>
        NifAnimationClips.From([Sequence(animation, node, cycle)],
            _ => keys.Select(key => new Radicle.Interop.NifAnimTextKeyInfo { Time = key.Time, Text = key.Text }).ToArray(),
            animation) ?? throw new InvalidOperationException("stub clip missing");

    private static Radicle.Interop.NifAnimSequenceInfo Sequence(string name, string node, int cycle) => new()
    {
        Block = 1,
        Name = name,
        Weight = 1f,
        TextKeysRef = 5,
        Cycle = (uint)cycle,
        Frequency = 1f,
        StartTime = 0f,
        StopTime = 12f,
        ManagerRef = -1,
        AccumRoot = "",
        Controlled = [new Radicle.Interop.NifAnimControlled { NodeName = node, ControllerType = "NiTransformController", InterpolatorId = "", InterpolatorRef = -1, ControllerRef = -1, Priority = 0 }],
    };

    private sealed class StubTvClips(AnimationClip clip) : IAnimationClips
    {
        public AnimationClip? Find(string refKey, string animation) =>
            string.Equals(refKey, TvRefKey, StringComparison.OrdinalIgnoreCase) ? clip : null;
    }

    [Fact]
    public void PrewarTvComClipEmitsComEndKeyAtCompletion()
    {
        var clip = Clip("com", TelevisionPlaybackPlan.CommercialMeshName, 0, new AnimationKey(12f, "comEnd"));

        Assert.Equal("com", clip.Name);
        Assert.True(clip.Seconds > 0f);
        var key = Assert.Single(clip.Keys);
        Assert.Equal("comEnd", key.Text);
        Assert.Equal(clip.Seconds, key.Time);
        Assert.Equal(TelevisionScreenMode.Commercial, TelevisionPlaybackPlan.ModeForClip(clip));
    }

    [Theory]
    [InlineData("anything", TelevisionPlaybackPlan.CommercialMeshName, TelevisionScreenMode.Commercial, TelevisionPlaybackPlan.CommercialMeshName)]
    [InlineData("anything", TelevisionPlaybackPlan.NewsAnchorMeshName, TelevisionScreenMode.NewsAnchor, TelevisionPlaybackPlan.NewsAnchorMeshName)]
    [InlineData("anything", TelevisionPlaybackPlan.FinaleMeshName, TelevisionScreenMode.Finale, TelevisionPlaybackPlan.FinaleMeshName)]
    [InlineData("anything", TelevisionPlaybackPlan.NoiseMeshName, TelevisionScreenMode.StaticNoise, TelevisionPlaybackPlan.NoiseMeshName)]
    public void TelevisionModesComeFromControlledNodesNotNames(string animation, string node, TelevisionScreenMode expectedMode, string expectedMesh)
    {
        var clip = Clip(animation, node, 0);

        Assert.Equal(expectedMode, TelevisionPlaybackPlan.ModeForClip(clip));
        Assert.Equal(expectedMesh, TelevisionPlaybackPlan.SampleFlipbook(expectedMode, 0.0).MeshName);
    }

    [Fact]
    public void StaticNameWithoutNoiseNodeIsNotStatic()
    {
        var clip = Clip("STATIC", TelevisionPlaybackPlan.CommercialMeshName, 1);

        Assert.Equal(TelevisionScreenMode.Commercial, TelevisionPlaybackPlan.ModeForClip(clip));
        Assert.True(clip.Loops);
    }

    [Fact]
    public void FlipbookAdvancesAcrossEightBySixteenGrid()
    {
        var frame0 = TelevisionPlaybackPlan.SampleFlipbook(TelevisionScreenMode.NewsAnchor, 0.0);
        var frame1 = TelevisionPlaybackPlan.SampleFlipbook(TelevisionScreenMode.NewsAnchor, 1.0 / TelevisionPlaybackPlan.FlipbookFps);
        var frame8 = TelevisionPlaybackPlan.SampleFlipbook(TelevisionScreenMode.NewsAnchor, 8.0 / TelevisionPlaybackPlan.FlipbookFps);

        Assert.Equal(0f, frame0.OffsetU, 4);
        Assert.Equal(0f, frame0.OffsetV, 4);
        Assert.Equal(0.125f, frame1.OffsetU, 4);
        Assert.Equal(0f, frame1.OffsetV, 4);
        Assert.Equal(0f, frame8.OffsetU, 4);
        Assert.Equal(0.0625f, frame8.OffsetV, 4);
    }

    [Fact]
    public void ReferenceAnimationsAdvancesPrewarTvComClipAndEmitsComEnd()
    {
        var animations = new ReferenceAnimations(new StubTvClips(Clip("com", TelevisionPlaybackPlan.CommercialMeshName, 0, new AnimationKey(12f, "comEnd"))));

        Assert.True(animations.Play(TvRefKey, "com"));
        var mid = animations.Advance(5.0);
        Assert.Empty(mid.Events);

        var end = animations.Advance(7.5);
        Assert.Contains(end.Events, e => e.RefKey == TvRefKey && e.Name == "comEnd");
        Assert.Equal(0, animations.Playing);
    }

    [Fact]
    public void StaticClipResolvesAndLoopsIndefinitely()
    {
        var clip = Clip("STATIC", TelevisionPlaybackPlan.NoiseMeshName, TelevisionPlaybackPlan.LoopCycle);
        Assert.True(clip.Loops);
        Assert.Equal(TelevisionScreenMode.StaticNoise, TelevisionPlaybackPlan.ModeForClip(clip));

        var animations = new ReferenceAnimations(new StubTvClips(clip));
        Assert.True(animations.Play(TvRefKey, "STATIC"));
        var stepped = animations.Advance(30.0);
        Assert.Equal(1, animations.Playing);
        Assert.DoesNotContain(stepped.Events, e => e.Name == "done");
    }

    [Fact]
    public void ComLoopClipLoopsInsteadOfEnding()
    {
        var clip = Clip("comLoop01", TelevisionPlaybackPlan.CommercialMeshName, TelevisionPlaybackPlan.LoopCycle);
        Assert.True(clip.Loops);
        var animations = new ReferenceAnimations(new StubTvClips(clip));
        Assert.True(animations.Play(TvRefKey, "comLoop01"));
        animations.Advance(30.0);
        Assert.Equal(1, animations.Playing);
    }

    [Fact]
    public void ADisabledActorIsDespawnedOnceAndThenLeftAlone()
    {
        Assert.Equal(SpawnSyncAction.Despawn, NpcSpawnSyncPlan.Decide(appliedEnabled: true, hasPuppet: true, isQueued: false, targetEnabled: false));
        Assert.Equal(SpawnSyncAction.None, NpcSpawnSyncPlan.Decide(appliedEnabled: false, hasPuppet: false, isQueued: false, targetEnabled: false));
    }
}
