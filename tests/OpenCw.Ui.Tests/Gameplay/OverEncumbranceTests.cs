using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class OverEncumbranceTests
{
    private static readonly FormKey StrongBack = new("Synthetic.esp", 0x200);

    private sealed class Source(bool runs) : IBarterPerkSource
    {
        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => runs ? [new HeldPerk(StrongBack, 1)] : [];

        public PerkEntryPointsRecord? EntryPoints(FormKey perk) => new(StrongBack,
            [new PerkEntryPointEffect(0, 0, PlayerPerkValues.RunWhileOverEncumbered, 1, 1, 1f, [], ActorValue: null)]);

        public IRecipeFacts? Facts(BarterActor actor) => null;
    }

    [Theory]
    [InlineData(211.0, 210.0, false, true)]
    [InlineData(211.0, 210.0, true, false)]
    [InlineData(210.0, 210.0, false, false)]
    [InlineData(211.0, null, false, false)]
    [InlineData(null, 210.0, false, false)]
    public void Only_a_known_load_over_the_limit_without_the_perk_stops_running(double? weight, double? capacity, bool perk, bool blocked) =>
        Assert.Equal(blocked, OverEncumbrance.BlocksRunning(weight, capacity, () => new Source(perk)));

    [Theory]
    [InlineData(211.0, 210.0, true)]
    [InlineData(210.0, 210.0, false)]
    [InlineData(211.0, null, false)]
    [InlineData(0.1, 0.0, true)]
    [InlineData(0.0, 0.0, false)]
    [InlineData(10.0, -1.0, false)]
    public void A_load_over_the_limit_stops_sprinting_even_with_the_perk(double? weight, double? capacity, bool sprintStopped) =>
        Assert.Equal(sprintStopped, OverEncumbrance.Overloaded(weight, capacity));

    [Theory]
    [InlineData("survival")]
    [InlineData("normal")]
    public void Running_is_blocked_the_same_at_every_difficulty(string choice)
    {
        var before = GameDifficulty.Current;
        try
        {
            GameDifficulty.Set(choice);
            Assert.True(OverEncumbrance.BlocksRunning(211.0, 210.0, () => new Source(false)));
            Assert.False(OverEncumbrance.BlocksRunning(211.0, 210.0, () => new Source(true)));
        }
        finally { GameDifficulty.SetIndex(before); }
    }

    [Fact]
    public void The_over_loaded_message_is_the_games_own_setting()
    {
        var records = new FakeRecordReader();
        Assert.Null(OverEncumbrance.Notice(records));

        records.Add("Synthetic.esp:000300", "GMST", OverEncumbrance.NoticeSetting).Scalars["GMST\\StringValue"] = "from the records";
        Assert.Equal("from the records", OverEncumbrance.Notice(records));
    }

    private sealed class Items(params ItemRecord[] rows) : IItemRecords
    {
        public ItemRecord? Find(string id) => rows.FirstOrDefault(row => row.Id == id);
    }

    private sealed class LighterArmorMods : IObjectModRecords
    {
        private static readonly OmodPropertyEntry Lighter = new((byte)OmodValueType.Float, FunctionType: 1, Property: ArmorProperty.Weight,
            Value1: BitConverter.SingleToUInt32Bits(-0.5f), Value2: 0u, Step: 0f, Value1Form: null);

        public IReadOnlyList<OmodPropertyEntry>? Properties(string modKey) => null;

        public OmodModProperties? Mod(string modKey) => modKey == "Lighter" ? new OmodModProperties(ObjectModMath.ArmorFormType, [Lighter]) : null;
    }

    [Fact]
    public void Burden_weight_of_ammo_follows_the_difficulty()
    {
        GameDifficulty.Configure(["very_easy", "easy", "normal", "hard", "very_hard", "survival"], "normal", 5);
        var rows = new Items(new ItemRecord("Round", "AMMO", "Round", 1, 0.5));
        var reading = new CarryWeightReading(() => new[] { new ItemEntry("Round", ItemState.Plain, 10) }, () => rows);
        try
        {
            Assert.Equal<double?>(0.0, reading.Weight);
            GameDifficulty.Set("survival");
            Assert.Equal<double?>(5.0, reading.Weight);
        }
        finally
        {
            GameDifficulty.Set("normal");
        }
    }

    [Fact]
    public void Burden_weight_counts_the_modded_weight_of_the_instance()
    {
        var rows = new Items(new ItemRecord("Vest", "ARMO", "Vest", 0, 10));
        var reading = new CarryWeightReading(() => new[] { new ItemEntry("Vest", new ItemState(new[] { "Lighter" }), 1) }, () => rows, new LighterArmorMods());
        Assert.Equal<double?>(5.0, reading.Weight);
    }
}
