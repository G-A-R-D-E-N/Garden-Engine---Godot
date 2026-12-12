using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public class CreatureBehaviorDiscoveryTests
{
    [Theory]
    [InlineData("meshes/actors/quadrupedbeast/characterassets/skeleton.hkx", "meshes/actors/quadrupedbeast")]
    [InlineData("Meshes\\Actors\\FlyingMnstr\\CharacterAssets\\SkySkeleton.hkx", "meshes/actors/flyingmnstr")]
    [InlineData("meshes/actors/frameunit/geometries/skeleton.hkx", "meshes/actors/frameunit")]
    public void ActorRootComesFromAnySkeletonPath(string skeleton, string expected) =>
        Assert.Equal(expected, CreatureBehaviorDiscovery.ActorRootOf(skeleton));

    [Theory]
    [InlineData("")]
    [InlineData("meshes/creatures/beast/skeleton.hkx")]
    [InlineData("skeleton.hkx")]
    public void NoActorSegmentMeansNoRoot(string skeleton) =>
        Assert.Null(CreatureBehaviorDiscovery.ActorRootOf(skeleton));

    [Fact]
    public void BehaviorEntriesAreListedFromTheActorsOwnBehaviorFolderOnly()
    {
        string[] paths =
        [
            "meshes/actors/beastx/behaviors/rootbehavior.hkx",
            "Meshes\\Actors\\BeastX\\Behaviors\\Extra.HKX",
            "meshes/actors/beastx/behaviors/rootbehavior.hkx",
            "meshes/actors/beastx/animations/walk.hkx",
            "meshes/actors/other/behaviors/other.hkx",
        ];
        var entries = CreatureBehaviorDiscovery.BehaviorEntriesOf("meshes/actors/beastx/characterassets/skeleton.hkx", paths);
        Assert.Equal(["meshes/actors/beastx/behaviors/extra.hkx", "meshes/actors/beastx/behaviors/rootbehavior.hkx"], entries);
    }

    [Fact]
    public void HumanSkeletonIsNotClaimedAsCreatureDiscovery()
    {
        string[] paths = ["meshes/actors/character/behaviors/mtbehavior.hkx"];
        Assert.Empty(CreatureBehaviorDiscovery.SourcesFor("meshes/actors/character/characterassets/skeleton.hkx", paths));
    }

    [Fact]
    public void SourcesCarrySupplementDefaultRoles()
    {
        var sources = CreatureBehaviorDiscovery.SourcesFor("meshes/actors/beastx/characterassets/skeleton.hkx", ["meshes/actors/beastx/behaviors/rootbehavior.hkx"]);
        var source = Assert.Single(sources);
        Assert.Equal("meshes/actors/beastx/behaviors/rootbehavior.hkx", source.Entry);
        Assert.Equal("meshes/actors/beastx", source.AnimationRoot);
        Assert.True(source.Supplement);
        Assert.Contains("walk", source.Roles);
        Assert.Contains("run", source.Roles);
        Assert.Contains(CreatureBehaviorDiscovery.TurnLeftRole, source.Roles);
    }
}

public class RootMotionArcTests
{
    private static RootMotionArc Arc() => RootMotionArc.Create(2f,
        [new RootMotionSample(0f, 0f, 0f, 1f), new RootMotionSample(0f, 0f, 1f, 0f), new RootMotionSample(0f, 0f, 2f, 0f), new RootMotionSample(1f, 0f, 0f, 0f)])!;

    [Fact]
    public void TotalPlanarDistanceSumsEverySample() => Assert.Equal(4f, Arc().TotalPlanarDistance, 5);

    [Fact]
    public void AFullSpanDisplacementSumsEverySample()
    {
        var displacement = Arc().Displacement(0f, 1f);
        Assert.Equal(1f, displacement.X, 5);
        Assert.Equal(3f, displacement.Z, 5);
    }

    [Fact]
    public void APartialSpanWeightsStraddledSamples()
    {
        Assert.Equal(1f, Arc().PlanarDistance(0.25f, 0.25f), 5);
        Assert.Equal(0.5f, Arc().PlanarDistance(0.125f, 0.25f), 5);
    }

    [Fact]
    public void FoldingAcrossZeroIndexesWrapsIntoTheArc() => Assert.Equal(1f, Arc().PlanarDistance(-0.25f, 0.25f), 5);

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void InvalidLengthsAreRejected(float length) =>
        Assert.Null(RootMotionArc.Create(length, [new RootMotionSample(0f, 0f, 0f, 1f)]));

    [Fact]
    public void EmptyNullAndNonFiniteSamplesAreRejected()
    {
        Assert.Null(RootMotionArc.Create(1f, []));
        Assert.Null(RootMotionArc.Create(1f, null!));
        Assert.Null(RootMotionArc.Create(1f, [new RootMotionSample(float.NaN, 0f, 0f, 0f)]));
    }

    [Fact]
    public void NonPositiveOrNonFiniteSpansMoveNothing()
    {
        var arc = Arc();
        Assert.Equal(0f, arc.PlanarDistance(0.5f, 0f), 5);
        Assert.Equal(0f, arc.PlanarDistance(float.NaN, 0.5f), 5);
        Assert.Equal(arc.TotalPlanarDistance, arc.PlanarDistance(0f, 5f), 5);
    }

    [Fact]
    public void IdentityAndYawSamplesReportTheirAngles()
    {
        Assert.Equal(0f, new RootMotionSample(0f, 0f, 0f, 1f).YawRadians(), 5);
        Assert.Equal(MathF.PI / 2f, new RootMotionSample(0f, MathF.Sqrt(0.5f), 0f, MathF.Sqrt(0.5f)).YawRadians(), 4);
    }
}

public class RootBoneLookupTests
{
    [Fact]
    public void TheParentlessBoneIsTheRootWhateverItIsCalled() =>
        Assert.Equal(1, RootBoneLookup.IndexOf(["Spine", "CreatureRoot"], [1, -1]));

    [Fact]
    public void NoParentlessBoneFallsBackToTheFirstBone() =>
        Assert.Equal(0, RootBoneLookup.IndexOf(["A", "B"], [1, 0]));

    [Fact]
    public void EmptyNamesHaveNoRoot() => Assert.Equal(-1, RootBoneLookup.IndexOf([], []));

    [Fact]
    public void AShortParentListDefaultsToTheFirstBone() =>
        Assert.Equal(0, RootBoneLookup.IndexOf(["A", "B"], []));
}

public class RootMotionPackingTests
{
    [Fact]
    public void PackRoundTripsThroughTheArc()
    {
        var samples = new[] { new RootMotionSample(0f, 0f, 0f, 1f), new RootMotionSample(0f, 0f, 1.5f, 0f) };
        var arc = RootMotionPacking.ToArc(RootMotionPacking.FromSamples(samples, 2f));
        Assert.NotNull(arc);
        Assert.Equal(2f, arc!.LengthSeconds, 5);
        Assert.Equal(1.5f, arc.TotalPlanarDistance, 5);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(float.NaN)]
    public void BadLengthsPackToNothing(float length) => Assert.Empty(RootMotionPacking.FromSamples([new RootMotionSample(0f, 0f, 1f, 0f)], length));

    [Fact]
    public void NonFiniteSamplesPackToNothing() =>
        Assert.Empty(RootMotionPacking.FromSamples([new RootMotionSample(float.PositiveInfinity, 0f, 0f, 0f)], 1f));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(6)]
    public void MalformedPacksHaveNoArc(int count) => Assert.Null(RootMotionPacking.ToArc(new float[count]));

    [Fact]
    public void HumanFolderIsRecognisedByPathNotByNameTable() =>
        Assert.True(CreatureBehaviorDiscovery.IsHumanFolder("meshes/actors/character/"));
}

public class RaceMovementSpeedPairTests
{
    [Fact]
    public void ForwardSpdPairsConvertUnitsToMeters()
    {
        var pair = RaceMovementSpeedPairs.Pair("104.9", "314.7");
        Assert.NotNull(pair);
        Assert.Equal(1.499f, pair!.Value.Walk, 2);
        Assert.Equal(4.496f, pair.Value.Run, 2);
    }

    [Theory]
    [InlineData(null, "314.7")]
    [InlineData("104.9", null)]
    [InlineData("bad", "314.7")]
    [InlineData("0", "314.7")]
    [InlineData("-5", "314.7")]
    [InlineData("314.7", "104.9")]
    [InlineData("104.9", "104.9")]
    public void UnusablePairsAreRefused(string? walk, string? run) =>
        Assert.Null(RaceMovementSpeedPairs.Pair(walk, run));
}
