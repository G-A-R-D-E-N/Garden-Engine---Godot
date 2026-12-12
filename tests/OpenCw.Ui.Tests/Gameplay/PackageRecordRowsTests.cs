using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PackageRecordRowsTests
{
    private const string Pack = "000100:Test.esm";
    private const string Npc = "000200:Test.esm";
    private const string Glob = "000300:Test.esm";
    private const string Glob2 = "000400:Test.esm";

    private static RecordCondition Row(ushort function, byte flags, FormKey? global, FormKey? param1) =>
        new(new RadicleCondition(flags, 0, function, 0, 0, 0, 0, 0, 0, null, null), global, param1, null, null);

    private static ushort Function(string name) =>
        Radicle.Interop.ConditionFunctions.Id(name)!.Value;

    [Fact]
    public void IsPackageMatchesOnlyPackRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add(Pack, "PACK");
        reader.Add(Npc, "NPC_");

        Assert.True(PackageRecordRows.IsPackage(reader, Pack));
        Assert.False(PackageRecordRows.IsPackage(reader, Npc));
        Assert.False(PackageRecordRows.IsPackage(reader, "000999:Test.esm"));
    }

    [Fact]
    public void HasRecordMatchesOnlyWinningRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add(Npc, "NPC_");

        Assert.True(PackageRecordRows.HasRecord(reader, Npc));
        Assert.False(PackageRecordRows.HasRecord(reader, Pack));
    }

    [Fact]
    public void PlayerBaseKeyResolvesThePlayerEditorIdOnlyForNpcRecords()
    {
        var reader = new FakeRecordReader();
        reader.Add(Pack, "PACK", "Player");
        reader.Add(Npc, "NPC_", "Player");

        Assert.Equal(FakeRecordReader.Key(Npc), PackageRecordRows.PlayerBaseKey(reader));
    }

    [Fact]
    public void PackageConditionsComeFromTheReader()
    {
        var reader = new FakeRecordReader();
        var row = Row(Function("GetLevel"), 0, null, null);
        reader.Add(Pack, "PACK").Rows = [row];

        Assert.Equal([row], PackageRecordRows.PackageConditions(reader, Pack));
        Assert.Null(PackageRecordRows.PackageConditions(reader, Npc));
    }

    [Fact]
    public void ConditionGlobalsCollectsGetGlobalValueParamsAndFlaggedComparisonGlobals()
    {
        var rows = new[]
        {
            Row(Function("GetGlobalValue"), 0, null, FakeRecordReader.Key(Glob)),
            Row(Function("GetLevel"), 0x04, FakeRecordReader.Key(Glob2), null),
            Row(Function("GetLevel"), 0, FakeRecordReader.Key(Glob), null),
            Row(Function("GetGlobalValue"), 0, null, FakeRecordReader.Key(Glob)),
        };

        var expected = new[] { FakeRecordReader.Key(Glob), FakeRecordReader.Key(Glob2) }
            .OrderBy(key => key.ToString()).ToArray();
        Assert.Equal(expected, PackageRecordRows.ConditionGlobals(rows).OrderBy(key => key.ToString()).ToArray());
    }
}
