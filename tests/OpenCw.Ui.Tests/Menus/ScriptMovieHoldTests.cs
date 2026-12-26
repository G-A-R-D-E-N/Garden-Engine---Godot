using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using Xunit;

namespace OpenCw.Ui.Tests.Menus;

public sealed class ScriptMovieHoldTests
{
    [Fact]
    public void MuteFlagsPickTheirOwnBusesAndSpareTheMovie()
    {
        Assert.Empty(ScriptMovieHold.MutedBuses(false, false));
        Assert.Equal([AudioBusNames.Music, AudioBusNames.PipBoy], ScriptMovieHold.MutedBuses(false, true));
        var all = ScriptMovieHold.MutedBuses(true, true).ToList();
        Assert.Contains(AudioBusNames.Effects, all);
        Assert.Contains(AudioBusNames.Voice, all);
        Assert.Contains(AudioBusNames.Voice2D, all);
        Assert.DoesNotContain(AudioBusNames.Movie, all);
        Assert.DoesNotContain(AudioBusNames.Master, all);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, false, true)]
    public void PauseIsRestoredForWhoeverStillHoldsIt(bool paused, bool menuBefore, bool menuNow, bool expected) =>
        Assert.Equal(expected, ScriptMovieHold.PausedAfter(paused, menuBefore, menuNow));

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, true, false)]
    public void PauseRestoreSkipsInvalidOrExitingTreesAndActiveHolds(
        bool treeValid, bool rootInsideTree, bool otherHoldActive, bool expected) =>
        Assert.Equal(expected, ScriptMovieHold.ShouldRestorePause(treeValid, rootInsideTree, otherHoldActive));
}
