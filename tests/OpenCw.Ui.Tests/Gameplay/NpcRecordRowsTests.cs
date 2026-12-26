using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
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

    [Fact]
    public void ObjectTemplateWeaponsReadOmodIncludesByCountAndIndex()
    {
        static string Id(uint local) => $"{local:X6}:Test.esm";
        var reader = new FakeRecordReader();
        var placed = reader.Add(Id(1), "NPC_");
        placed.Lists["NPC_\\ObjectTemplateIncludeCount"] = ["1"];
        placed.Lists["NPC_\\ObjectTemplateDefault"] = ["1"];
        placed.Lists["NPC_\\ObjectTemplateParentCombinationIndex"] = ["-1"];
        placed.Lists["NPC_\\ObjectTemplateIncludeMod"] = ["10"];
        placed.Lists["NPC_\\ObjectTemplateIncludeDontUseAll"] = ["0"];
        placed.RawForms[10] = Id(10);
        var root = reader.Add(Id(10), "OMOD");
        root.Scalars["OMOD\\IncludeCount"] = "2";
        root.Lists["OMOD\\IncludeMod"] = ["11", "12"];
        root.Lists["OMOD\\IncludeDontUseAll"] = ["0", "0"];
        root.RawForms[11] = Id(11);
        root.RawForms[12] = Id(12);
        var empty = reader.Add(Id(11), "OMOD");
        empty.Scalars["OMOD\\IncludeCount"] = "0";
        empty.Lists["OMOD\\IncludeMod"] = ["13"];
        empty.Lists["OMOD\\IncludeDontUseAll"] = ["0"];
        empty.RawForms[13] = Id(13);
        foreach (var (mod, weapon) in new[] { (12u, 100u), (13u, 101u) })
        {
            reader.Add(Id(weapon), "WEAP");
            reader.Add(Id(mod), "OMOD").OmodRows = [new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, 1, weapon, 1, 0f, new FormKey("Test.esm", weapon))];
        }
        var reads = new List<string>();
        string? Element(string id, string path, int index)
        {
            reads.Add($"{id} {path} {index}");
            return reader.List(id, path)?[index];
        }

        Assert.Equal([Id(100)], ObjectTemplateWeapons.Read(reader, Id(1), Id(9), 0, Element));
        Assert.Equal([$"{Id(10)} OMOD\\IncludeMod 0", $"{Id(10)} OMOD\\IncludeDontUseAll 0", $"{Id(10)} OMOD\\IncludeMod 1", $"{Id(10)} OMOD\\IncludeDontUseAll 1"], reads);
    }
}
