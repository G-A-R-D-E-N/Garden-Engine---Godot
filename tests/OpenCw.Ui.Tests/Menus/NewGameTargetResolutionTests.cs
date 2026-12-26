using OpenCommonwealth.Services.Papyrus.Quest;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class NewGameTargetResolutionTests
{
    [Fact]
    public void WithDiscoveredQuestAppliesResolvedQuestAndMarker()
    {
        var resolved = NewGameConfig.Current.WithDiscoveredQuest("000100:Probe.esm", "000400:Probe.esm");

        Assert.Equal("000100:Probe.esm", resolved.StartingQuest);
        Assert.Equal("000400:Probe.esm", resolved.SpawnMarker);
        Assert.Equal("SanctuaryHillsWorld", resolved.Worldspace);
        Assert.False(string.IsNullOrWhiteSpace(resolved.Scene));
    }

    [Fact]
    public void WithDiscoveredQuestPreservesShippedDefaultsWhenNoneResolve()
    {
        var resolved = NewGameConfig.Current.WithDiscoveredQuest(null, null);

        Assert.Equal(NewGameConfig.Current.StartingQuest, resolved.StartingQuest);
        Assert.Equal(NewGameConfig.Current.SpawnMarker, resolved.SpawnMarker);
    }

    [Fact]
    public void RuntimeConfigShipsNoQuestOrMarkerKeys()
    {
        var config = NewGameConfig.Current;
        Assert.True(string.IsNullOrEmpty(config.StartingQuest));
        Assert.True(string.IsNullOrEmpty(config.SpawnMarker));
        Assert.Equal("SanctuaryHillsWorld", config.Worldspace);
    }
}
