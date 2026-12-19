using OpenCommonwealth.Services.Papyrus.Natives;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class PlaceableFormsTests
{
    [Theory]
    [InlineData("NPC_", PlacedFormKind.Actor, "Actor")]
    [InlineData("LVLN", PlacedFormKind.LeveledActor, "Actor")]
    [InlineData("LVLI", PlacedFormKind.LeveledItem, "ObjectReference")]
    [InlineData("WEAP", PlacedFormKind.Item, "ObjectReference")]
    [InlineData("ARMO", PlacedFormKind.Item, "ObjectReference")]
    [InlineData("MISC", PlacedFormKind.Item, "ObjectReference")]
    [InlineData("STAT", PlacedFormKind.Object, "ObjectReference")]
    [InlineData("ACTI", PlacedFormKind.Object, "ObjectReference")]
    [InlineData("EXPL", PlacedFormKind.Object, "ObjectReference")]
    public void EveryWorldFormTypeCanBePlaced(string signature, PlacedFormKind kind, string scriptType)
    {
        Assert.Equal(kind, PlaceableForms.KindOf(signature));
        Assert.Equal(scriptType, PlaceableForms.ScriptType(kind));
    }

    [Theory]
    [InlineData("KYWD")]
    [InlineData("QUST")]
    [InlineData(null)]
    public void FormsWithNoWorldObjectAreStillRefused(string? signature) =>
        Assert.Null(PlaceableForms.KindOf(signature));
}
