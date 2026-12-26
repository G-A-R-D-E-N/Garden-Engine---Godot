using System.Linq;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class DialogueSubtitleTintTests
{
    [Fact]
    public void DialogueSubtitleUntintedPathMatchesHudSubtitleTextPath()
    {
        var expected = SubtitleArt.Clip + "/SubtitleText_tf";
        Assert.Equal(expected, DialogueArt.SubtitleTextPath);
        Assert.Contains(DialogueArt.SubtitleTextPath, DialogueArt.SubtitleFields);

        var bindings = DialogueArt.Subtitles(true, "Preston Garvey", "Another settlement needs our help.");
        Assert.Equal("Another settlement needs our help.", bindings.Text[DialogueArt.SubtitleTextPath]);
    }

    [Theory]
    [InlineData(SpeechTint.Yellow, SpeechTintPalette.YellowRgb)]
    [InlineData(SpeechTint.Orange, SpeechTintPalette.OrangeRgb)]
    [InlineData(SpeechTint.Red, SpeechTintPalette.RedRgb)]
    public void PersuasionSpeechTintAppliesOnceWithoutDoublingInSwfHintRgb(SpeechTint tint, uint expectedRgb)
    {
        var choice = new DialogueChoice("Give me more caps.", Challenge: DialogueChallenge.Medium) { SpeechTint = tint };
        var session = new DialogueSession(new DialogueNode("npc", "Trudy", "", [choice]));

        var bindings = DialogueArt.Build(session, controller: false);

        Assert.Equal(expectedRgb, bindings.SpeechTint[DialogueArt.ButtonPath(0) + "/textField_tf"]);
        Assert.Equal(expectedRgb, bindings.SpeechTint[DialogueArt.ButtonPath(0) + "/IconHolderInstance"]);
        Assert.Equal(SpeechBandColours.Rgb(SpeechBand.None), DialogueArt.HintRgb(choice));
        Assert.Equal(SpeechBandColours.Rgb(SpeechBand.None), Assert.Single(bindings.Hints).Rgb);

        const double hudR = 0.07;
        const double hudG = 1.0;
        const double hudB = 0.13;
        var (compR, compG, compB) = DialogueArt.CompensateSpeechRgb(expectedRgb, hudR, hudG, hudB);
        Assert.Equal(((expectedRgb >> 16) & 0xFF) / 255.0, compR * hudR, 6);
        Assert.Equal(((expectedRgb >> 8) & 0xFF) / 255.0, compG * hudG, 6);
        Assert.Equal((expectedRgb & 0xFF) / 255.0, compB * hudB, 6);
    }

    [Fact]
    public void UntintedDialogueChoiceFallsBackToSpeechBandColor()
    {
        var choice = new DialogueChoice("Sure thing.", Challenge: DialogueChallenge.Easy);
        var session = new DialogueSession(new DialogueNode("npc", "Trudy", "", [choice]));

        var bindings = DialogueArt.Build(session, controller: false);

        Assert.Empty(bindings.SpeechTint);
        Assert.Equal(SpeechBandColours.Rgb(choice.Band), DialogueArt.HintRgb(choice));
        Assert.Equal(SpeechBandColours.Rgb(choice.Band), Assert.Single(bindings.Hints).Rgb);
    }
}
