using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class NpcRecordRowsTests
{
    const string NpcId = "000010:Fallout4.esm";
    const string RaceId = "00000A:Fallout4.esm";
    const string CrimeId = "000030:Fallout4.esm";
    const string FactionId = "000040:Fallout4.esm";
    const string KeywordId = "000050:Fallout4.esm";

    static FakeRecordReader Records()
    {
        var reader = new FakeRecordReader();
        var npc = reader.Add(NpcId, "NPC_");
        npc.Scalars[NpcRecordRows.TemplateFlagsPath] = "5";
        npc.Scalars[NpcRecordRows.RacePath] = RaceId;
        npc.Scalars[NpcRecordRows.CrimeFactionPath] = CrimeId;
        npc.Lists["NPC_\\Faction"] = [FactionId];
        npc.Lists["NPC_\\FactionRank"] = ["3"];
        npc.Links["KWDA"] = [KeywordId];
        return reader;
    }

    [Fact]
    public void DoorwayReaderAnswersRowsForAnNpc()
    {
        var reader = Records();
        Assert.Equal((uint?)5, NpcRecordRows.TemplateFlags(reader, NpcId));
        Assert.Equal(RaceId, NpcRecordRows.Race(reader, NpcId));
        Assert.True(NpcRecordRows.TryOwnCrimeFaction(reader, NpcId, out var crime));
        Assert.Equal(CrimeId, crime);
        Assert.Equal(3, NpcRecordRows.Factions(reader, NpcId)![FactionId]);
        Assert.Equal(new[] { KeywordId }, NpcRecordRows.Keywords(reader, NpcId));
    }

    [Fact]
    public void DoorwayReaderRefusesNonNpcRows()
    {
        var reader = Records();
        reader.Add("000011:Fallout4.esm", "RACE");
        Assert.Null(NpcRecordRows.TemplateFlags(reader, "000011:Fallout4.esm"));
        Assert.Null(NpcRecordRows.Race(reader, "000011:Fallout4.esm"));
        Assert.Null(NpcRecordRows.Factions(reader, "000011:Fallout4.esm"));
        Assert.False(NpcRecordRows.TryOwnCrimeFaction(reader, "000011:Fallout4.esm", out _));
    }

    [Fact]
    public void DoorwayReaderKeepsMissingRowsUnknown()
    {
        var reader = new FakeRecordReader();
        reader.Add(NpcId, "NPC_");
        Assert.Null(NpcRecordRows.TemplateFlags(reader, NpcId));
        Assert.Null(NpcRecordRows.Race(reader, NpcId));
        Assert.True(NpcRecordRows.TryOwnCrimeFaction(reader, NpcId, out var crime));
        Assert.Null(crime);
        Assert.Null(NpcRecordRows.Factions(reader, NpcId));
        Assert.Empty(NpcRecordRows.Keywords(reader, NpcId)!);
        Assert.Null(NpcRecordRows.Keywords(reader, "000099:Fallout4.esm"));
    }

    [Fact]
    public void DoorwayReaderRejectsMalformedLists()
    {
        var reader = Records();
        reader.Records[NpcId].Lists["NPC_\\FactionRank"] = ["x"];
        Assert.Null(NpcRecordRows.Factions(reader, NpcId));
    }

    [Fact]
    public void RowsResolveThePlayerBaseThroughTheReader()
    {
        var reader = Records();
        reader.Add("000007:Fallout4.esm", "NPC_", "Player");
        Assert.Equal("000007:Fallout4.esm", reader.FindEditorId(PlayerIdentity.BaseEditorId, NpcRecordRows.Signature));
    }
}
