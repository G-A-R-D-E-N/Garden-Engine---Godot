using OpenCommonwealth;
using OpenCommonwealth.Services.Navigation;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class NavBuilderAndProfileTests
{
    [Fact]
    public void NavWalkImportProfilePreservesValidDimensionsAndClampsInvalidValues()
    {
        var valid = NavWalkImport.Profile(new PlainNavProfile(0.3f, 1.9f, false));
        Assert.Equal(0.3f, valid.RadiusMeters);
        Assert.Equal(1.9f, valid.HeightMeters);
        Assert.Equal(NavProfile.AllTriangles, valid.Layers);

        var bad = NavWalkImport.Profile(new PlainNavProfile(0f, float.NaN, true));
        Assert.Equal(NavProfile.Biped.RadiusMeters, bad.RadiusMeters);
        Assert.Equal(NavProfile.Biped.HeightMeters, bad.HeightMeters);
        Assert.Equal(NavProfile.LargeAllowed, bad.Layers);

        var tiny = NavWalkImport.Profile(new PlainNavProfile(0.01f, 0.05f, false));
        Assert.Equal(NavProfile.MinRadiusMeters, tiny.RadiusMeters);
        Assert.Equal(NavProfile.MinHeightMeters, tiny.HeightMeters);

        var huge = NavWalkImport.Profile(new PlainNavProfile(99f, 99f, true));
        Assert.Equal(NavProfile.MaxRadiusMeters, huge.RadiusMeters);
        Assert.Equal(NavProfile.MaxHeightMeters, huge.HeightMeters);
    }

    [Fact]
    public void TriangleAreaValidatorRejectsCollinearSliversAndNonFiniteCoords()
    {
        Assert.True(NavTriangleRules.HasValidArea(0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f));
        Assert.True(NavTriangleRules.HasValidArea(0f, 0f, 0f, 0.5f, 0.25f, 0f, 0f, 0.5f, 0.5f));

        Assert.False(NavTriangleRules.HasValidArea(0f, 0f, 0f, 1f, 0f, 0f, 2f, 0f, 0f));
        Assert.False(NavTriangleRules.HasValidArea(0f, 0f, 0f, 0.001f, 0f, 0f, 0f, 0f, 0.001f));
        Assert.False(NavTriangleRules.HasValidArea(float.NaN, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f));
        Assert.False(NavTriangleRules.HasValidArea(0f, float.PositiveInfinity, 0f, 1f, 0f, 0f, 0f, 0f, 1f));
    }

    [Fact]
    public void TriangleCostClassificationMatchesRadicleBitmasksAndPrioritizesWater()
    {
        Assert.Equal(0x0040u, NavTriangleRules.PreferredFlagMask);
        Assert.Equal(0x0200u, NavTriangleRules.WaterFlagMask);

        Assert.Equal(NavTriangleCostKind.Standard, NavTriangleRules.ClassifyCost(0u));
        Assert.Equal(NavTriangleCostKind.Standard, NavTriangleRules.ClassifyCost(0x0008u));
        Assert.Equal(NavTriangleCostKind.Preferred, NavTriangleRules.ClassifyCost(0x0040u));
        Assert.Equal(NavTriangleCostKind.Water, NavTriangleRules.ClassifyCost(0x0200u));
        Assert.Equal(NavTriangleCostKind.Water, NavTriangleRules.ClassifyCost(0x0040u | 0x0200u));

        Assert.True(NavTriangleRules.TravelCostOf(NavTriangleCostKind.Preferred) < NavTriangleRules.TravelCostOf(NavTriangleCostKind.Standard));
        Assert.True(NavTriangleRules.TravelCostOf(NavTriangleCostKind.Standard) < NavTriangleRules.TravelCostOf(NavTriangleCostKind.Water));
    }

    [Fact]
    public void TriangleFlagAlignmentVerifiesVertexOrderAndHandlesSkippedPlaceholders()
    {
        int[] walk = [0, 1, 2, 0, 0, 0, 2, 3, 4];
        (int A, int B, int C, uint Flags)[] matching =
        [
            (0, 1, 2, NavTriangleRules.PreferredFlagMask),
            (5, 6, 7, 0u),
            (2, 3, 4, NavTriangleRules.WaterFlagMask),
        ];
        Assert.True(NavTriangleRules.TryAlignTriangleFlags(walk, matching, out var flags));
        Assert.NotNull(flags);
        Assert.Equal([NavTriangleRules.PreferredFlagMask, 0u, NavTriangleRules.WaterFlagMask], flags!);

        (int A, int B, int C, uint Flags)[] standardOnly =
        [
            (0, 1, 2, 0u),
            (5, 6, 7, 0u),
            (2, 3, 4, 0x0008u),
        ];
        Assert.True(NavTriangleRules.TryAlignTriangleFlags(walk, standardOnly, out var noFlags));
        Assert.Null(noFlags);

        (int A, int B, int C, uint Flags)[] reordered =
        [
            (2, 3, 4, NavTriangleRules.WaterFlagMask),
            (5, 6, 7, 0u),
            (0, 1, 2, NavTriangleRules.PreferredFlagMask),
        ];
        Assert.False(NavTriangleRules.TryAlignTriangleFlags(walk, reordered, out var mismatchFlags));
        Assert.Null(mismatchFlags);

        Assert.False(NavTriangleRules.TryAlignTriangleFlags(walk, matching[..2], out _));
    }

    [Fact]
    public void LinkDirectionClassifierPreservesUpLinksAsReverseDropDownsAndRejectsLethalDrops()
    {
        Assert.Equal(NavLinkDirection.Bidirectional, NavLinkRules.Classify(1.0f, 1.0f));
        Assert.Equal(NavLinkDirection.Bidirectional, NavLinkRules.Classify(1.0f, 1.6f));
        Assert.Equal(NavLinkDirection.Bidirectional, NavLinkRules.Classify(1.6f, 1.0f));

        Assert.Equal(NavLinkDirection.OneWayDropDown, NavLinkRules.Classify(3.0f, 1.0f));
        Assert.Equal(NavLinkDirection.OneWayDropDown, NavLinkRules.Classify(4.0f, 0.0f));

        Assert.Equal(NavLinkDirection.OneWayReverseDropDown, NavLinkRules.Classify(0.0f, 2.0f));
        Assert.Equal(NavLinkDirection.OneWayReverseDropDown, NavLinkRules.Classify(0.0f, 4.0f));

        Assert.Equal(NavLinkDirection.TooHighDrop, NavLinkRules.Classify(6.0f, 0.0f));
        Assert.Equal(NavLinkDirection.TooHighDrop, NavLinkRules.Classify(0.0f, 6.0f));
        Assert.Equal(NavLinkDirection.TooHighDrop, NavLinkRules.Classify(float.NaN, 0.0f));
    }
}
