using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests
{

public sealed class MenuAudioPauseTests
{
    private const uint Immediate = MenuAudioPause.ImmediateFlag;
    private const uint Fade = MenuAudioPause.FadeFlag;
    private const uint Start = MenuAudioPause.StartMenuFlag;

    [Theory]
    [InlineData("dialogue")]
    [InlineData("vats_menu")]
    [InlineData("workshop_build_menu")]
    public void MenusThatKeepTheWorldRunningPauseNothing(string id) =>
        Assert.False(MenuAudioPause.From([id]).Any);

    [Fact]
    public void NoMenuPausesNothing() => Assert.False(MenuAudioPause.From([]).Any);

    [Fact]
    public void ThePauseMenuPausesStartMenuSoundsPlayerVoiceAndTheWorld()
    {
        var state = MenuAudioPause.From(["pause_menu"]);
        Assert.Equal(CategoryPause.Immediate, state.Rule(Start, false));
        Assert.Equal(CategoryPause.Immediate, state.Rule(0, true));
        Assert.Equal(CategoryPause.Fade, state.Rule(Fade, false));
    }

    [Fact]
    public void AContainerLetsThePlayerKeepTalking()
    {
        var state = MenuAudioPause.From(["container_menu"]);
        Assert.Equal(CategoryPause.None, state.Rule(Immediate, true));
        Assert.Equal(CategoryPause.Immediate, state.Rule(Immediate | Fade, false));
        Assert.Equal(CategoryPause.None, state.Rule(0, false));
        Assert.Equal(CategoryPause.None, state.Rule(Start, false));
    }

    [Fact]
    public void ThePipBoyStopsThePlayerVoice() =>
        Assert.Equal(CategoryPause.Immediate, MenuAudioPause.From(["pipboy"]).Rule(0, true));

    [Fact]
    public void AStartMenuOnlyCategoryIgnoresOtherMenus() =>
        Assert.Equal(CategoryPause.None, MenuAudioPause.From(["pipboy"]).Rule(Start | Immediate, false));
}

}
