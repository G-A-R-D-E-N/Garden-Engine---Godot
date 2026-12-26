using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class CollectionAliasFillTests
{
    private const string Quest = "000100:Fallout4.esm";
    private const string Keyword = "000200:Fallout4.esm";

    private static CollectionCondition Equal(string function, byte flags = 0) =>
        new(new ConditionRule(flags, BitConverter.SingleToUInt32Bits(1f), 1, 0, 0), function, Keyword);

    [Fact]
    public void MembersPassEveryConditionAndKeepAStableOrderUnderTheMaximum()
    {
        var fill = new CollectionFillDef(Quest, 3, 0, [Equal("HasKeyword"), Equal("LocationHasKeyword")]);
        bool? Holds(CollectionCondition condition, string reference) => reference != "000003:A.esm" || condition.Function == "HasKeyword";
        string[] candidates = ["000002:A.esm", "000003:A.esm", "000001:A.esm", "000002:A.esm"];

        Assert.Equal(["000001:A.esm", "000002:A.esm"], CollectionAliasFills.Select(fill, candidates, Holds));
        Assert.Equal(["000001:A.esm"], CollectionAliasFills.Select(fill with { Max = 1 }, candidates, Holds));
        Assert.Empty(CollectionAliasFills.Select(fill, candidates, (_, _) => null));
    }

    [Fact]
    public void OnlyARequiredKeywordRowNarrowsTheSearch()
    {
        Assert.Null(CollectionAliasFills.Anchor([Equal("LocationHasKeyword")]));
        Assert.Null(CollectionAliasFills.Anchor([Equal("LocationHasKeyword", 1), Equal("HasKeyword")]));
        Assert.Equal("HasKeyword", CollectionAliasFills.Anchor([Equal("LocationHasKeyword"), Equal("HasKeyword")])!.Function);
    }

    [Fact]
    public void AFilledCollectionStaysFilledThroughRemoveAllAndASave()
    {
        var aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        aliases.FillCollection(Quest, 3, ["000001:A.esm", "000002:A.esm"]);
        aliases.ClearMembers(Quest, 3);
        var restored = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        restored.Restore([], aliases.CaptureCollections());

        restored.FillCollection(Quest, 3, ["000001:A.esm"]);

        Assert.True(restored.IsCollectionFilled(Quest, 3));
        Assert.Empty(restored.Members(Quest, 3));
    }

    [Fact]
    public void ACreatedCollectionWaitsForItsAnchorAndThenPlacesItsCountOnce()
    {
        var aliases = new QuestAliasResolver(_ => Array.Empty<AliasFillDef>(), _ => null);
        var marker = new CollectionFillDef(Quest, 1, 1, [], SourceAlias: 0, RefType: Keyword, Single: true);
        var attackers = new CollectionFillDef(Quest, 4, 2, [], SourceAlias: 1, Create: Keyword);
        var placed = 0;
        string? Place(string anchor) => anchor == "000001:A.esm" ? $"Dynamic:{placed++:X8}" : null;

        Assert.False(aliases.Fill(attackers, () => null, Place));
        Assert.False(aliases.IsCollectionFilled(Quest, 4));
        Assert.True(aliases.Fill(marker, () => ["000001:A.esm", "000002:A.esm"], Place));
        Assert.True(aliases.Fill(attackers, () => null, Place));
        Assert.True(aliases.Fill(attackers, () => null, Place));

        Assert.Equal(2, placed);
        Assert.Equal(["Dynamic:00000000", "Dynamic:00000001"], aliases.Members(Quest, 4));
    }
}
