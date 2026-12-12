using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class CharGenMirrorSpousesTests
{
    [Fact]
    public void DoorwayKeyWinsWhenItNamesALiveReference()
    {
        var records = new FakeRecordReader();
        records.Add("000800:Other.esm", "ACHR", "PlacedSpouse");
        Assert.Equal("000800:Other.esm", CharGenMirrorSpouses.ResolveFemale(records, "000800:Other.esm"));
    }

    [Fact]
    public void DoorwayKeyIsAcceptedWithoutRecordsOnlyWhenItParses()
    {
        Assert.Equal("000123:Any.esm", CharGenMirrorSpouses.ResolveMale(null, "000123:Any.esm"));
        Assert.Null(CharGenMirrorSpouses.ResolveMale(null, "not-a-form-key"));
        Assert.Null(CharGenMirrorSpouses.ResolveMale(null, null));
        Assert.Null(CharGenMirrorSpouses.ResolveMale(null, "   "));
    }

    [Fact]
    public void QuestAliasForcedReferenceWinsOverEditorIdFallback()
    {
        var records = QuestWithSpouseAliases();
        Assert.Equal("000111:Other.esm", CharGenMirrorSpouses.ResolveFemale(records, null));
        Assert.Equal("000222:Other.esm", CharGenMirrorSpouses.ResolveMale(records, null));
    }

    [Fact]
    public void QuestAliasDisplayFormKeyResolvesByItsEditorId()
    {
        var records = new FakeRecordReader();
        records.Add("000090:Other.esm", "GLOB", OpeningActorKeys.FemaleSpouseAliasName);
        var quest = records.Add("000001:Other.esm", "QUST", "CharGenQuest");
        quest.Aliases.Add(new AliasDisplay("000111:Other.esm", "000090:Other.esm"));
        quest.Aliases.Add(new AliasDisplay("000222:Other.esm", OpeningActorKeys.MaleSpouseAliasName));
        Assert.Equal("000111:Other.esm", CharGenMirrorSpouses.ResolveFemale(records, null));
    }

    [Fact]
    public void PlacedReferenceEditorIdIsUsedWhenTheQuestAliasIsAbsent()
    {
        var records = new FakeRecordReader();
        records.Add("000333:Other.esm", "ACHR", OpeningActorKeys.FemaleSpouseAliasName);
        records.Add("000444:Other.esm", "REFR", OpeningActorKeys.MaleSpouseAliasName);
        Assert.Equal("000333:Other.esm", CharGenMirrorSpouses.ResolveFemale(records, null));
        Assert.Equal("000444:Other.esm", CharGenMirrorSpouses.ResolveMale(records, null));
    }

    [Fact]
    public void AbsentRecordsQuestAndEditorIdsFailClosedWithNull()
    {
        var records = new FakeRecordReader();
        Assert.Null(CharGenMirrorSpouses.ResolveFemale(records, null));
        Assert.Null(CharGenMirrorSpouses.ResolveMale(records, null));
        Assert.Null(CharGenMirrorSpouses.ResolveFemale(null, null));
    }

    [Fact]
    public void NonReferenceDoorwayKeysAndEditorIdsAreRejected()
    {
        var records = new FakeRecordReader();
        records.Add("000555:Other.esm", "NPC_", OpeningActorKeys.FemaleSpouseAliasName);
        records.Add("000666:Other.esm", "DOOR");
        Assert.Null(CharGenMirrorSpouses.ResolveFemale(records, "000666:Other.esm"));
        Assert.Null(CharGenMirrorSpouses.ResolveMale(records, "000666:Other.esm"));
    }

    [Fact]
    public void MalformedDoorwayKeyFallsThroughToTheQuestAlias()
    {
        var records = QuestWithSpouseAliases();
        Assert.Equal("000111:Other.esm", CharGenMirrorSpouses.ResolveFemale(records, "not-a-form-key"));
    }

    [Fact]
    public void QuestWithBothSpouseAliasesWinsOverEarlierSingleAliasQuest()
    {
        var records = new FakeRecordReader();
        var unrelated = records.Add("000001:Other.esm", "QUST", "SideQuest");
        unrelated.Aliases.Add(new AliasDisplay("000999:Other.esm", OpeningActorKeys.FemaleSpouseAliasName));
        var opening = records.Add("000002:Other.esm", "QUST", "OpeningQuest");
        opening.Aliases.Add(new AliasDisplay("000111:Other.esm", OpeningActorKeys.FemaleSpouseAliasName));
        opening.Aliases.Add(new AliasDisplay("000222:Other.esm", OpeningActorKeys.MaleSpouseAliasName));
        Assert.Equal("000111:Other.esm", CharGenMirrorSpouses.ResolveFemale(records, null));
        Assert.Equal("000222:Other.esm", CharGenMirrorSpouses.ResolveMale(records, null));
    }

    [Fact]
    public void SingleSpouseAliasQuestsAreNotPairedAcrossQuests()
    {
        var records = new FakeRecordReader();
        var femaleOnly = records.Add("000001:Other.esm", "QUST", "FemaleOnlyQuest");
        femaleOnly.Aliases.Add(new AliasDisplay("000111:Other.esm", OpeningActorKeys.FemaleSpouseAliasName));
        var maleOnly = records.Add("000002:Other.esm", "QUST", "MaleOnlyQuest");
        maleOnly.Aliases.Add(new AliasDisplay("000222:Other.esm", OpeningActorKeys.MaleSpouseAliasName));
        Assert.Null(CharGenMirrorSpouses.ResolveFemale(records, null));
        Assert.Null(CharGenMirrorSpouses.ResolveMale(records, null));
    }

    private static FakeRecordReader QuestWithSpouseAliases()
    {
        var records = new FakeRecordReader();
        var quest = records.Add("000001:Other.esm", "QUST", "CharGenQuest");
        quest.Aliases.Add(new AliasDisplay("000111:Other.esm", OpeningActorKeys.FemaleSpouseAliasName));
        quest.Aliases.Add(new AliasDisplay("000222:Other.esm", OpeningActorKeys.MaleSpouseAliasName));
        return records;
    }
}
