using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class FurnitureRecordQueriesTests
{
    private const string Npc = "000001:Example.esm";
    private const string Race = "000002:Example.esm";
    private const string Furniture = "000003:Example.esm";
    private const string Action = "000004:Example.esm";
    private const string IdleStart = "000005:Example.esm";
    private const string IdleRoot = "000006:Example.esm";
    private const string FemaleKeyword = "000099:Example.esm";

    private static FormKey Key(string id) => FakeRecordReader.Key(id);

    private static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Npc, "NPC_");
        reader.Records[Npc].Links["KWDA"] = ["000010:Example.esm"];
        reader.Add(Race, "RACE");
        reader.Records[Race].Links["KWDA"] = ["000011:Example.esm"];
        reader.Add(Furniture, "FURN");
        reader.Records[Furniture].Links["KWDA"] = ["000012:Example.esm"];
        reader.Add(Action, "AACT", "ActionFurnitureFull");
        reader.Add(FemaleKeyword, "KYWD", FurnitureQueries.FemaleActorKeywordEditorId);
        reader.Add(IdleStart, "IDLE");
        reader.Add(IdleRoot, "IDLE");
        return reader;
    }

    private static FakeFurnitureRecords Records(FakeRecordReader reader) => new(reader);

    private static IReadOnlyList<RecordCondition> FurnitureCondition(string keyword) =>
    [
        new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), 766, 0, 0, 0, 0, 0, 0, null, null),
            null, Key(keyword), null, null),
    ];

    [Fact]
    public void ActorKeywordsUnionNpcAndRaceAndAddFemaleKeyword()
    {
        var records = Records(Reader());
        records.Visuals[Key(Npc)] = new FurnitureActorVisual("skeleton.hkx", Key(Race), true);

        var actor = FurnitureQueries.Actor(records, Npc, 1, 7, false, out var failure);

        Assert.NotNull(actor);
        Assert.Equal("the race does not resolve", failure);
        Assert.Equal("skeleton.hkx", actor.Value.Skeleton);
        Assert.Equal(Key(Race), actor.Value.Race);
        Assert.Contains(Key("000010:Example.esm"), actor.Value.Keywords);
        Assert.Contains(Key("000011:Example.esm"), actor.Value.Keywords);
        Assert.Contains(Key(FemaleKeyword), actor.Value.Keywords);
    }

    [Fact]
    public void ActorKeywordsAddFemaleKeywordForPlayerFemale()
    {
        var records = Records(Reader());
        records.Visuals[Key(Npc)] = new FurnitureActorVisual("skeleton.hkx", Key(Race), false);

        var actor = FurnitureQueries.Actor(records, Npc, 1, 7, true, out _);

        Assert.NotNull(actor);
        Assert.Contains(Key(FemaleKeyword), actor.Value.Keywords);
    }

    [Fact]
    public void ActorReportsEachFailureStage()
    {
        var records = Records(Reader());
        Assert.Null(FurnitureQueries.Actor(records, "not-a-key", 1, 7, false, out var bad));
        Assert.Equal("the NPC record does not resolve", bad);
        Assert.Null(FurnitureQueries.Actor(records, Npc, 1, 7, false, out var missing));
        Assert.Equal("the NPC record does not resolve", missing);

        records.Visuals[Key(Npc)] = new FurnitureActorVisual(null, Key(Race), false);
        Assert.Null(FurnitureQueries.Actor(records, Npc, 1, 7, false, out var noSkeleton));
        Assert.Equal("the NPC has no usable skeleton", noSkeleton);

        records.Visuals[Key(Npc)] = new FurnitureActorVisual("skeleton.hkx", null, false);
        Assert.Null(FurnitureQueries.Actor(records, Npc, 1, 7, false, out var noRace));
        Assert.Equal("the race does not resolve", noRace);

        records.Visuals[Key(Npc)] = new FurnitureActorVisual("skeleton.hkx", Key("000009:Example.esm"), false);
        Assert.Null(FurnitureQueries.Actor(records, Npc, 1, 7, false, out var unknownRace));
        Assert.Equal("the race does not resolve", unknownRace);
    }

    [Fact]
    public void FurnitureKeywordsComeFromTheFurnitureRecord()
    {
        var records = Records(Reader());

        Assert.Equal(new FormKey?[] { Key("000012:Example.esm") }, records.FurnitureKeywords(Key(Furniture)));
        Assert.Null(records.FurnitureKeywords(Key("000009:Example.esm")));
    }

    [Fact]
    public void SyncRulesFollowTheStartIdleChainToTheAction()
    {
        var records = Records(Reader());
        records.Idles.Add(new SyncIdleRow(Key(IdleStart), Key(IdleRoot), "syncIdleStart",
            FurnitureCondition("000012:Example.esm")));
        records.Idles.Add(new SyncIdleRow(Key(IdleRoot), Key(Action), null, []));

        var rules = FurnitureQueries.SyncRules(records);

        Assert.Contains(rules, rule => rule.SequenceEqual(new[] { Key("000012:Example.esm") }));
        Assert.True(FurnitureSyncIdle.Matches(rules, new FormKey?[] { Key("000012:Example.esm") }));
        Assert.False(FurnitureSyncIdle.Matches(rules, new FormKey?[] { Key("000010:Example.esm") }));
    }

    [Fact]
    public void SyncRulesAreEmptyWithoutTheActionRecord()
    {
        var reader = new FakeRecordReader();
        Assert.Empty(FurnitureQueries.SyncRules(Records(reader)));
    }

    [Fact]
    public void NeedsOnlyReadsCurrentFurnitureConditionsComparingToOne()
    {
        var rows = new List<RecordCondition>
        {
            new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), 766, 0, 0, 0, 0, 0, 0, null, null),
                null, Key("000012:Example.esm"), null, null),
            new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), 765, 0, 0, 0, 0, 0, 0, null, null),
                null, Key("000013:Example.esm"), null, null),
            new(new RadicleCondition(32, BitConverter.SingleToUInt32Bits(1f), 766, 0, 0, 0, 0, 0, 0, null, null),
                null, Key("000014:Example.esm"), null, null),
            new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(2f), 766, 0, 0, 0, 0, 0, 0, null, null),
                null, Key("000015:Example.esm"), null, null),
        };

        Assert.Equal(new FormKey?[] { Key("000012:Example.esm"), null, null, null }, FurnitureQueries.Needs(rows));
        Assert.Empty(FurnitureQueries.Needs(null));
    }

    [Fact]
    public void RaceRowsComeThroughTheDoorway()
    {
        var records = Records(Reader());
        var row = new RaceSubgraphRow(Array.Empty<FormKey?>(), new FormKey?[] { Key("000012:Example.esm") },
            null, new[] { @"SinSit\Female" }, 2, 0);
        records.Races[Key(Race)] = ([row], Key("000007:Example.esm"), [Key("000008:Example.esm")]);

        var read = records.Race(Key(Race));

        Assert.Equal(new[] { row }, read.Rows);
        Assert.Equal(Key("000007:Example.esm"), read.Template);
        Assert.Equal(new[] { Key("000008:Example.esm") }, read.Additive);
        Assert.Empty(records.Race(Key("000009:Example.esm")).Rows);
    }

    private sealed class FakeFurnitureRecords : IFurnitureRecords
    {
        private readonly FakeRecordReader _reader;

        public FakeFurnitureRecords(FakeRecordReader reader)
        {
            _reader = reader;
        }

        public Dictionary<FormKey, FurnitureActorVisual> Visuals { get; } = new();

        public List<SyncIdleRow> Idles { get; } = new();

        public Dictionary<FormKey, (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive)> Races { get; } = new();

        public bool Exists(FormKey key) => _reader.Signature(RecordKey.Format(key)) is not null;

        public FurnitureActorVisual? Visual(FormKey npc, ushort level, ulong seed) => Visuals.GetValueOrDefault(npc);

        public IReadOnlyList<FormKey> Keywords(FormKey key) =>
            _reader.KeywordsOf(RecordKey.Format(key)).Select(Key).ToArray();

        public IReadOnlyList<FormKey?>? FurnitureKeywords(FormKey key)
        {
            var id = RecordKey.Format(key);
            return _reader.Signature(id) is null ? null : _reader.KeywordsOf(id).Select(k => (FormKey?)Key(k)).ToArray();
        }

        public (IReadOnlyList<RaceSubgraphRow> Rows, FormKey? Template, IReadOnlyList<FormKey> Additive) Race(FormKey race) =>
            Races.GetValueOrDefault(race, (Array.Empty<RaceSubgraphRow>(), null, Array.Empty<FormKey>()));

        public FormKey? FindEditorId(string editorId, string signature) =>
            _reader.FindEditorId(editorId, signature) is { } id ? Key(id) : null;

        public IReadOnlyList<SyncIdleRow> SyncIdles() => Idles;
    }
}
