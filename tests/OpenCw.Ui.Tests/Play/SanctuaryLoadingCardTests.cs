using OpenCommonwealth;
using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SanctuaryLoadingCardTests
{
    private sealed class FakeCard : ILoadingCard
    {
        public string Text { get; set; } = "";
        public bool TextVisible { get; set; } = true;
        public float ShadeAlpha { get; set; } = 1f;
        public bool Visible { get; set; }
    }

    [Fact]
    public void FailureMessageIsReadableAfterRevealHidTheLabelAndFadedTheShade()
    {
        var card = new FakeCard { TextVisible = false, ShadeAlpha = 0f, Visible = false };

        LoadingCardMessage.Show(card, "STARTUP FAILED\nQuit and restart the game to try again.");

        Assert.True(card.Visible);
        Assert.True(card.TextVisible);
        Assert.Equal(1f, card.ShadeAlpha);
        Assert.StartsWith("STARTUP FAILED", card.Text);
    }

    [Fact]
    public void ScriptedLockLevelOverridesTheRecordAndIsDroppedWhenItMatchesAgain()
    {
        var levels = ScriptedLockLevels.Begin();
        levels.Set("000502:Base.esm", 50, recordLevel: 25);
        Assert.True(levels.TryGet("000502:BASE.esm", out var scripted));
        Assert.Equal(50, scripted);
        Assert.Same(levels, ScriptedLockLevels.Current);

        levels.Set("000502:Base.esm", 25, recordLevel: 25);
        Assert.False(levels.TryGet("000502:Base.esm", out _));

        levels.Set("000502:Base.esm", 75, recordLevel: 25);
        levels.Clear("000502:Base.esm");
        Assert.False(levels.TryGet("000502:Base.esm", out _));
    }

    [Fact]
    public void BeginningANewSessionDiscardsEarlierScriptedLockLevels()
    {
        ScriptedLockLevels.Begin().Set("000502:Base.esm", 50, recordLevel: null);
        Assert.False(ScriptedLockLevels.Begin().TryGet("000502:Base.esm", out _));
    }
}
