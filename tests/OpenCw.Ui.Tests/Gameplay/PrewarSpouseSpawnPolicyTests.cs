using System.Text;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PrewarSpouseSpawnPolicyTests
{
    private const string QuestKey = "000123:Test.esm";
    private const string FemaleRef = "0A7D38:Test.esm";
    private const string MaleRef = "0A7D37:Test.esm";

    [Fact]
    public void ResolveFindsSpouseRefsByAliasNameNotFormId()
    {
        var reader = ReaderWithSpouses();
        var refs = PrewarSpouseSpawnPolicy.Resolve(reader);
        Assert.Equal(QuestKey, refs.QuestKey);
        Assert.Equal(FemaleRef, refs.FemaleRefKey);
        Assert.Equal(MaleRef, refs.MaleRefKey);
        Assert.Equal(FemaleRef, PrewarSpouseSpawnPolicy.ActiveSpouseRef(refs, playerIsFemale: false));
        Assert.Equal(MaleRef, PrewarSpouseSpawnPolicy.ActiveSpouseRef(refs, playerIsFemale: true));
    }

    [Fact]
    public void ResolveFailsClosedWhenQuestMissing()
    {
        var refs = PrewarSpouseSpawnPolicy.Resolve(new FakeRecordReader());
        Assert.Null(refs.QuestKey);
        Assert.Null(refs.FemaleRefKey);
        Assert.Null(refs.MaleRefKey);
        Assert.Equal(new PrewarSpouseRefs(null, null, null), PrewarSpouseSpawnPolicy.Resolve(null));
    }

    [Fact]
    public void ResolveQuestRequiresQuestSignature()
    {
        var reader = new FakeRecordReader();
        reader.Add(QuestKey, "NPC_", "MQ101");
        var refs = PrewarSpouseSpawnPolicy.ResolveQuest(reader, QuestKey);
        Assert.Null(refs.QuestKey);
        Assert.Null(refs.FemaleRefKey);
    }

    [Fact]
    public void ResolveIgnoresAliasesWithoutForcedReference()
    {
        var reader = new FakeRecordReader();
        var quest = reader.Add(QuestKey, "QUST", "MQ101");
        quest.QuestAliasRows.Add(new QuestAliasRef(2, OpeningActorKeys.FemaleSpouseAliasName, null));
        quest.QuestAliasRows.Add(new QuestAliasRef(3, OpeningActorKeys.MaleSpouseAliasName, "000000:Test.esm"));
        var refs = PrewarSpouseSpawnPolicy.Resolve(reader);
        Assert.Equal(QuestKey, refs.QuestKey);
        Assert.Null(refs.FemaleRefKey);
        Assert.Null(refs.MaleRefKey);
    }

    [Fact]
    public void ResolveFallsBackToDisplayRowsWhenAliasTableEmpty()
    {
        var reader = new FakeRecordReader();
        var quest = reader.Add(QuestKey, "QUST", "MQ101");
        quest.Aliases.Add(new AliasDisplay(FemaleRef, OpeningActorKeys.FemaleSpouseAliasName));
        var refs = PrewarSpouseSpawnPolicy.Resolve(reader);
        Assert.Equal(FemaleRef, refs.FemaleRefKey);
        Assert.Null(refs.MaleRefKey);
    }

    [Fact]
    public void ResolveFallsBackToDisplayRowsWhenDisplayIsAFormKeyWithTheAliasEditorId()
    {
        var reader = new FakeRecordReader();
        var quest = reader.Add(QuestKey, "QUST", "MQ101");
        reader.Add("000090:Test.esm", "GLOB", OpeningActorKeys.FemaleSpouseAliasName);
        quest.Aliases.Add(new AliasDisplay(FemaleRef, "000090:Test.esm"));
        var refs = PrewarSpouseSpawnPolicy.Resolve(reader);
        Assert.Equal(FemaleRef, refs.FemaleRefKey);
        Assert.Null(refs.MaleRefKey);
    }

    [Fact]
    public void QuestAliasRowsParserKeepsFirstNameAndForcedRefAcrossAliases()
    {
        var subrecords = new (string Signature, byte[] Bytes)[]
        {
            ("ALST", BitConverter.GetBytes(2u)),
            ("ALID", Encoding.ASCII.GetBytes("MQ101PlayerSpouseFemale\0")),
            ("ALID", Encoding.ASCII.GetBytes("IgnoredSecond\0")),
            ("ALFR", BitConverter.GetBytes(0xA7D38u)),
            ("ALFR", BitConverter.GetBytes(0x111u)),
            ("ALLS", BitConverter.GetBytes(3u)),
            ("ALFR", BitConverter.GetBytes(0xA7D37u)),
            ("ALID", Encoding.ASCII.GetBytes("MQ101PlayerSpouseMale\0")),
        };
        FormKey? Resolve(uint raw) => raw is 0xA7D38 or 0xA7D37 ? new FormKey("Test.esm", raw) : null;

        Assert.Equal(
            new[]
            {
                new QuestAliasRef(2, "MQ101PlayerSpouseFemale", FemaleRef),
                new QuestAliasRef(3, "MQ101PlayerSpouseMale", MaleRef),
            },
            RadicleRecordReader.QuestAliasRows(subrecords, Resolve));
    }

    [Fact]
    public void ResolveCachesResultPerRecordReaderInstance()
    {
        var reader = ReaderWithSpouses();
        var first = PrewarSpouseSpawnPolicy.Resolve(reader);
        int callsAfterFirst = reader.SignatureCalls;
        Assert.True(callsAfterFirst > 0);

        var second = PrewarSpouseSpawnPolicy.Resolve(reader);
        Assert.Same(first, second);
        Assert.Equal(callsAfterFirst, reader.SignatureCalls);
    }

    private static FakeRecordReader ReaderWithSpouses()
    {
        var reader = new FakeRecordReader();
        var quest = reader.Add(QuestKey, "QUST", "MQ101");
        quest.QuestAliasRows.Add(new QuestAliasRef(1, "MQ101Player", null));
        quest.QuestAliasRows.Add(new QuestAliasRef(2, OpeningActorKeys.FemaleSpouseAliasName, FemaleRef));
        quest.QuestAliasRows.Add(new QuestAliasRef(3, OpeningActorKeys.MaleSpouseAliasName, MaleRef));
        return reader;
    }
}
