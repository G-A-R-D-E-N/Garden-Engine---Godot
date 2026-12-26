using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests.Play;

public sealed class RecordDoorwayRowsTests
{
    [Fact]
    public void GlobalValuesReadOnlyGlobRecordValue()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "GLOB", "fTest").Scalars[GlobalValues.ValuePath] = "2.5";
        reader.Add("000101:Test.esm", "NPC_", "x").Scalars[GlobalValues.ValuePath] = "9";
        Assert.Equal(2.5, GlobalValues.Value(reader, "000100:Test.esm"));
        Assert.Null(GlobalValues.Value(reader, "000101:Test.esm"));
        Assert.Null(GlobalValues.Value(reader, "000102:Test.esm"));
    }

    [Fact]
    public void PlacedRefPositionReadsAllThreeAxes()
    {
        var reader = new FakeRecordReader();
        var placed = reader.Add("000200:Test.esm", "REFR");
        placed.Scalars["REFR\\PositionX"] = "10";
        placed.Scalars["REFR\\PositionY"] = "20";
        placed.Scalars["REFR\\PositionZ"] = "30";
        Assert.Equal((10d, 20d, 30d), PlacedRefPosition.Read(reader, "000200:Test.esm"));
        var partial = reader.Add("000201:Test.esm", "ACHR");
        partial.Scalars["ACHR\\PositionX"] = "1";
        Assert.Null(PlacedRefPosition.Read(reader, "000201:Test.esm"));
    }

    [Fact]
    public void KeywordLabelsFallBackToKeywordAndNeutral()
    {
        var reader = new FakeRecordReader();
        reader.Add("000300:Test.esm", "KYWD", "AnimArchetypeFriendly");
        Assert.Equal("AnimArchetypeFriendly", KeywordLabels.Label(reader, "000300:Test.esm"));
        Assert.Equal("000301:Test.esm", KeywordLabels.Label(reader, "000301:Test.esm"));
        Assert.Equal("Neutral", KeywordLabels.Label(reader, null));
        Assert.Equal("Neutral", KeywordLabels.Label(reader, "  "));
    }

    [Fact]
    public void SignatureAndNameRoundTripThroughFakeReader()
    {
        var reader = new FakeRecordReader();
        reader.Add("000100:Test.esm", "QUST", "MQ101", "Main Quest");
        Assert.Equal("QUST", reader.Signature("000100:Test.esm"));
        Assert.Equal("Main Quest", reader.Name("000100:Test.esm"));
        Assert.Equal("MQ101", reader.EditorId("000100:Test.esm"));
        Assert.Equal("000100:Test.esm", reader.FindEditorId("MQ101", "QUST"));
        Assert.Contains("000100:Test.esm", reader.Winners("QUST"));
    }
}
