using System;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestStartupBinaryCodecTests
{
    private static QuestStartupDatabase BuildRichDatabase()
    {
        var nestedValue = new QuestStartupValue(42, null, null, null, null, null, null, null);
        var structMember = new QuestStartupMember("Count", 3, nestedValue);
        var structVal = new QuestStartupValue(
            null, null, null, null, null, null, 1u, null,
            Elements: null,
            Structs: [new QuestStartupStruct([structMember])]);
        var arrayVal = new QuestStartupValue(
            null, null, null, null, null, null, 2u, null,
            Elements:
            [
                new QuestStartupValue(null, BitConverter.SingleToInt32Bits(1.5f), null, null, null, null, null, null),
                new QuestStartupValue(null, null, true, "hello", 0x1234u, 2, null, "001234:Fallout4.esm"),
            ]);
        var propA = new QuestStartupProperty("MQ101Script", "StructProp", 7, 1, structVal, Alias: -1);
        var propB = new QuestStartupProperty("QF_MQ101", "ArrayProp", 11, 2, arrayVal, Alias: -1);
        var propC = new QuestStartupProperty("AliasScript", "AliasObj", 1, 0,
            new QuestStartupValue(null, null, null, null, 0x55u, 4, null, "000055:Fallout4.esm"), Alias: 4);

        var meta = new QuestStartupMetadata(
            ScriptProperties: [propA],
            FragmentScript: "QF_MQ101",
            FragmentProperties: [propB],
            Fragments: [new QuestStartupFragment(10, 0, "QF_MQ101", "Fragment_0")],
            Aliases: [0, 4],
            AliasScripts: [new QuestStartupAliasScript(4, "AliasScript")],
            AliasProperties: [propC]);

        var input1 = new QuestStartupInput(
            Quest: "01ED86:Fallout4.esm",
            StartGameEnabled: true,
            Scripts: ["MQ101Script"],
            Fragments: 1,
            Aliases: 2,
            Plugin: "Fallout4.esm",
            Unsupported: null,
            Metadata: meta,
            Stages: [new QuestStartupStage(0, true, 0), new QuestStartupStage(10, false, 1)]);

        var emptyMeta = new QuestStartupMetadata(
            [], "", [], [], [], [], []);
        var input2 = new QuestStartupInput(
            Quest: "000800:DLCRobot.esm",
            StartGameEnabled: false,
            Scripts: [],
            Fragments: 0,
            Aliases: 0,
            Plugin: "DLCRobot.esm",
            Unsupported: ["unsupported-reason"],
            Metadata: emptyMeta,
            Stages: null);

        return new QuestStartupDatabase(QuestStartupDatabase.CurrentFormatVersion, [input1, input2]);
    }

    [Fact]
    public void BinaryCodecRoundTripsAllQuestStartupFieldsWithJsonParity()
    {
        var original = BuildRichDatabase();
        const string fingerprint = "sha256-abc123";

        var bytes = QuestStartupBinaryCodec.Encode(original, fingerprint);
        var decoded = QuestStartupBinaryCodec.TryDecode(bytes, fingerprint);

        Assert.NotNull(decoded);
        Assert.Equal(original.ToJson(), decoded!.ToJson());
    }

    [Fact]
    public void BinaryCodecRejectsWrongFingerprintAndCorruptPayloads()
    {
        var original = BuildRichDatabase();
        var bytes = QuestStartupBinaryCodec.Encode(original, "fp-good");

        Assert.Null(QuestStartupBinaryCodec.TryDecode(bytes, "fp-stale"));

        var flipped = bytes.ToArray();
        flipped[10] ^= 0xFF;
        Assert.Null(QuestStartupBinaryCodec.TryDecode(flipped, "fp-good"));

        Assert.Null(QuestStartupBinaryCodec.TryDecode(bytes.AsSpan(0, 12), "fp-good"));
        Assert.Null(QuestStartupBinaryCodec.TryDecode(ReadOnlySpan<byte>.Empty, "fp-good"));
    }

    [Fact]
    public void DecodeOrParseUsesAMatchingBinaryAndParsesJsonWhenTheBinaryIsMissingStaleOrCorrupt()
    {
        var original = BuildRichDatabase();
        var json = original.ToJson();
        var binary = QuestStartupBinaryCodec.Encode(original, "fp-v1");
        var jsonReads = 0;
        string ReadJson()
        {
            jsonReads++;
            return json;
        }

        Assert.Equal(json, QuestStartupBinaryCodec.DecodeOrParse(binary, "fp-v1", ReadJson).ToJson());
        Assert.Equal(0, jsonReads);

        Assert.Equal(json, QuestStartupBinaryCodec.DecodeOrParse(null, "fp-v1", ReadJson).ToJson());
        Assert.Equal(1, jsonReads);

        Assert.Equal(json, QuestStartupBinaryCodec.DecodeOrParse(binary, "fp-v2", ReadJson).ToJson());
        Assert.Equal(2, jsonReads);

        Assert.Equal(json, QuestStartupBinaryCodec.DecodeOrParse([1, 2, 3, 4], "fp-v1", ReadJson).ToJson());
        Assert.Equal(3, jsonReads);
    }
}
