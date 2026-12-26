namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Services.Papyrus.Natives;
using Xunit;

public sealed class ChargenSpecialNameTests
{
    [Theory]
    [InlineData("Piper", null, "Piper")]
    [InlineData("Piper", "Older", "Piper")]
    [InlineData(null, "Older", "Older")]
    [InlineData(" ", "Older", "Older")]
    [InlineData(null, null, null)]
    public void SpecialMenuOpensWithTheCurrentCharacterName(string? character, string? creatorResult, string? expected)
    {
        var context = new ChargenHostContext { MoveTo = (_, _, _) => true, Log = _ => { }, CharacterName = character };
        var chargen = new ChargenNativeAdapters(null!, null!, context);
        if (creatorResult is not null) chargen.RecordCharGenResult(new CharGenResult("female", creatorResult, "preset_default", true));
        string? offered = "not opened";
        chargen.OpenSpecialMenu = (name, _) => { offered = name; return false; };

        chargen.TriggerSpecialMenu();

        Assert.Equal(expected, offered);
        Assert.Equal(expected, chargen.LastSpecialResult?.PlayerName);
    }
}
