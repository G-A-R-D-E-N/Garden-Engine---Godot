namespace OpenCommonwealth.Tests.Hlod
{
using System;
using System.Linq;
using OpenCommonwealth.Services.Hlod;
using Xunit;

public class ObjectTreeLodTests
{
    private static readonly ObjectTreeLodPolicy Policy = new(
        new[] { 1000.0, 2000.0, 4000.0 }, new[] { 800.0, 1600.0 }, 0, 0.1, 0.05, true);

    [Fact]
    public void TierSelectionsFollowDistancesAndCullBeyondLast()
    {
        Assert.Equal(0, Policy.TierFor(ObjectTreeLodKind.Object, 500, 3));
        Assert.Equal(0, Policy.TierFor(ObjectTreeLodKind.Object, 1000, 3));
        Assert.Equal(1, Policy.TierFor(ObjectTreeLodKind.Object, 1001, 3));
        Assert.Equal(2, Policy.TierFor(ObjectTreeLodKind.Object, 3000, 3));
        Assert.Equal(-1, Policy.TierFor(ObjectTreeLodKind.Object, 5000, 3));
        Assert.Equal(2, Policy.TierFor(ObjectTreeLodKind.Object, 5000, 2));
        Assert.Equal(0, Policy.TierFor(ObjectTreeLodKind.Object, 5000, 0));
        Assert.Equal(1, Policy.TierFor(ObjectTreeLodKind.Tree, 1000, 2));
        Assert.Equal(-1, Policy.TierFor(ObjectTreeLodKind.Tree, 2000, 2));
    }

    [Fact]
    public void EvaluateCrossFadesInsideTheFadeBandOnly()
    {
        var before = Policy.Evaluate(ObjectTreeLodKind.Object, 850, 3);
        Assert.Equal(0, before.Tier);
        Assert.Equal(0, before.Fade);
        var mid = Policy.Evaluate(ObjectTreeLodKind.Object, 950, 3);
        Assert.Equal(0, mid.Tier);
        Assert.Equal(1, mid.NextTier);
        Assert.True(mid.CrossFades);
        Assert.Equal(0.5, mid.Fade, 9);
        Assert.Equal(0.5, mid.CurrentOpacity, 9);
        Assert.Equal(0.5, mid.NextOpacity, 9);
        var after = Policy.Evaluate(ObjectTreeLodKind.Object, 1001, 3);
        Assert.Equal(1, after.Tier);
        Assert.Equal(0, after.Fade);
        var culled = Policy.Evaluate(ObjectTreeLodKind.Object, 5000, 3);
        Assert.True(culled.IsCulled);
        Assert.Equal(0, culled.CurrentOpacity);
    }

    [Fact]
    public void HysteresisSticksNearATransition()
    {
        Assert.Equal(0, Policy.TierFor(ObjectTreeLodKind.Object, 1040, 3, previousTier: 0));
        Assert.Equal(1, Policy.TierFor(ObjectTreeLodKind.Object, 1060, 3, previousTier: 0));
        Assert.Equal(1, Policy.TierFor(ObjectTreeLodKind.Object, 960, 3, previousTier: 1));
        Assert.Equal(0, Policy.TierFor(ObjectTreeLodKind.Object, 940, 3, previousTier: 1));
    }

    [Fact]
    public void IniParsingReadsLodSectionAndIgnoresOtherSections()
    {
        var parsed = ObjectTreeLodPolicy.ParseIni(new[]
        {
            "[General]", "fObjectLOD0=9999", "[LOD]",
            "fObjectLOD0=1000", "fObjectLOD1=2000",
            "fTreeLOD0=800", "fTreeLOD01=1600",
            "fLODFadeOutWidth=250", "fLODFadeOutMult=0.25",
            "[Display]", "fTreeLOD0=1",
        });
        Assert.Equal(new[] { 1000.0, 2000.0 }, parsed.ObjectBoundariesFo4.ToArray());
        Assert.Equal(new[] { 800.0, 1600.0 }, parsed.TreeBoundariesFo4.ToArray());
        Assert.Equal(250, parsed.FadeWidthFo4);
        Assert.Equal(0.25, parsed.FadeFraction);
        Assert.Equal(250, parsed.FadeWidthAt(1000));
    }

    [Fact]
    public void NormalizeDropsNonPositiveDuplicatesAndSorts()
    {
        var normalized = ObjectTreeLodPolicy.Normalize(new[] { 2000.0, 0, -5, 1000.0, 1000.0, double.NaN, 3000.0 });
        Assert.Equal(new[] { 1000.0, 2000.0, 3000.0 }, normalized.ToArray());
        Assert.Empty(ObjectTreeLodPolicy.Normalize(null));
        Assert.Empty(ObjectTreeLodPolicy.Empty.ObjectBoundariesFo4);
    }

    [Fact]
    public void EvaluateStickyTierHoldsWithoutSpuriousFade()
    {
        var decision = Policy.Evaluate(ObjectTreeLodKind.Object, 1020, 3, previousTier: 0);
        Assert.Equal(0, decision.Tier);
        Assert.Equal(1, Policy.TierFor(ObjectTreeLodKind.Object, 1020, 3));
        Assert.Equal(0, decision.Fade);
        var approaching = Policy.Evaluate(ObjectTreeLodKind.Object, 950, 3, previousTier: 0);
        Assert.Equal(0, approaching.Tier);
        Assert.True(approaching.CrossFades);
    }

    [Fact]
    public void IniFadeKeysWithLodSuffixStayDistances()
    {
        var parsed = ObjectTreeLodPolicy.ParseIni(new[]
        {
            "[LOD]", "fFadeOutLODMult=0.2", "uGridsToLoad=5",
        });
        Assert.Equal(0.2, parsed.FadeFraction);
        Assert.Equal(0, parsed.FadeWidthFo4);
    }

    [Fact]
    public void ScaleMultipliesBoundariesAndFadeWidth()
    {
        var scaled = Policy.Scale(2);
        Assert.Equal(new[] { 2000.0, 4000.0, 8000.0 }, scaled.ObjectBoundariesFo4.ToArray());
        Assert.Equal(new[] { 1600.0, 3200.0 }, scaled.TreeBoundariesFo4.ToArray());
        Assert.Equal(200, scaled.FadeWidthAt(2000));
        Assert.Same(Policy, Policy.Scale(0));
    }
}
}
