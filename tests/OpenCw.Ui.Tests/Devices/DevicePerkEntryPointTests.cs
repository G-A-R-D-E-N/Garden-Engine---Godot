using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests;

public sealed class DevicePerkEntryPointTests
{
    private static readonly FormKey Rank1 = new("Synthetic.esp", 0x200);
    private static readonly FormKey Rank2 = new("Synthetic.esp", 0x201);
    private static readonly FormKey Rank3 = new("Synthetic.esp", 0x202);
    private static readonly FormKey Rank4 = new("Synthetic.esp", 0x204);
    private static readonly FormKey Booster = new("Synthetic.esp", 0x203);

    private sealed class Source : IBarterPerkSource
    {
        public List<HeldPerk> Player { get; } = new();
        public Dictionary<FormKey, PerkEntryPointsRecord> Records { get; } = new();
        public FakeFacts PlayerFacts { get; } = new();
        public HashSet<FormKey> Unreadable { get; } = new();
        public long ReadFailures { get; private set; }

        public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? Player : [];

        public PerkEntryPointsRecord? EntryPoints(FormKey perk)
        {
            if (!Unreadable.Contains(perk)) return Records.GetValueOrDefault(perk);
            ReadFailures++;
            return null;
        }

        public IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? PlayerFacts : null;
    }

    private sealed class FakeFacts : IRecipeFacts
    {
        public HashSet<FormKey> Perks { get; } = new();
        public double? Level => null;
        public bool? HasPerk(FormKey perk) => Perks.Contains(perk);
        public bool? HasKeyword(FormKey keyword) => null;
        public double? Global(FormKey global) => null;
        public int ItemCount(FormKey item) => 0;
    }

    private static PerkEntryPointEffect Set(byte entry, float value, params PerkEntryPointTab[] tabs) =>
        new(0, 0, entry, PerkEntryPointEvaluator.SetValue, 1, value, tabs, ActorValue: null);

    private static PerkEntryPointTab Without(FormKey perk) => new(0, [
        new RecipeCondition(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(0f), RadicleConditionFunctions.Id("HasPerk")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, perk, null, null),
    ]);

    private static PerkEntryPointTab WithKeyword(FormKey keyword) => new(0, [
        new RecipeCondition(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), RadicleConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, keyword, null, null),
    ]);

    private static FakeRecordReader PerkChain(params FormKey[] ranks)
    {
        var reader = new FakeRecordReader();
        for (var i = 0; i < ranks.Length; i++)
        {
            var record = reader.Add(RecordKey.Format(ranks[i]), "PERK");
            if (i + 1 < ranks.Length) record.Scalars["PERK\\NextPerk"] = RecordKey.Format(ranks[i + 1]);
        }
        return reader;
    }

    private static Source Chain(byte entry, int held)
    {
        var source = new Source();
        var ranks = new (FormKey Perk, float Value, FormKey? Next)[] { (Rank1, 1, Rank2), (Rank2, 2, Rank3), (Rank3, 3, null), (Rank4, 3, null) };
        for (var i = 0; i < ranks.Length; i++)
        {
            var (perk, value, next) = ranks[i];
            source.Records[perk] = new PerkEntryPointsRecord(perk, [next is { } following ? Set(entry, value, Without(following)) : Set(entry, value)]);
            if (i >= held) continue;
            source.Player.Add(new HeldPerk(perk, 1));
            source.PlayerFacts.Perks.Add(perk);
        }
        return source;
    }

    [Theory]
    [InlineData(0, -1.0)]
    [InlineData(1, 1.0)]
    [InlineData(2, 2.0)]
    [InlineData(3, 3.0)]
    [InlineData(4, 3.0)]
    public void Lockpick_reach_comes_from_the_held_perks_entry_points(int held, double reach)
    {
        var tiers = new EntryPointPerkTiers(Chain(PlayerPerkValues.PlayerGateLockpick, held));

        Assert.Equal(reach, tiers.LockpickReach("p"));
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, false)]
    [InlineData(2, 2, true)]
    [InlineData(2, 3, false)]
    [InlineData(3, 3, true)]
    public void Hacking_gate_follows_its_own_entry_point(int held, int hackLevel, bool allowed)
    {
        var tiers = new EntryPointPerkTiers(Chain(PlayerPerkValues.PlayerGateHacking, held));

        Assert.Equal((allowed, false), (DevicePerkGates.HackingGate("p", hackLevel, tiers).Allowed, DevicePerkGates.HackingGate("p", hackLevel, tiers).Incomplete));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Lockpick_ranks_count_the_held_perks_that_carry_the_gate_entry_point(int held)
    {
        var source = Chain(PlayerPerkValues.PlayerGateLockpick, held);
        source.Player.Add(new HeldPerk(Booster, 1));
        source.Records[Booster] = new PerkEntryPointsRecord(Booster, [Set(PlayerPerkValues.LockpickSweetSpot, 9)]);

        Assert.Equal(held, new EntryPointPerkTiers(source).LockpickRanks());
        Assert.Equal(0, new EntryPointPerkTiers(null).LockpickRanks());
    }

    [Fact]
    public void An_unreadable_qualifying_perk_is_incomplete_evidence_not_a_denial()
    {
        var source = Chain(PlayerPerkValues.PlayerGateLockpick, 3);
        var tiers = new EntryPointPerkTiers(source);
        source.Unreadable.Add(Rank3);

        var gate = DevicePerkGates.LockpickGate("p", LockLevel.Master, tiers);
        Assert.False(gate.Allowed);
        Assert.True(gate.Incomplete);
    }

    [Fact]
    public void A_met_gate_is_refused_when_a_perk_record_could_not_be_read()
    {
        var source = Chain(PlayerPerkValues.PlayerGateHacking, 3);
        var tiers = new EntryPointPerkTiers(source);
        source.Unreadable.Add(Booster);
        source.Player.Add(new HeldPerk(Booster, 1));

        var gate = DevicePerkGates.HackingGate("p", 3, tiers);
        Assert.False(gate.Allowed);
        Assert.True(gate.Incomplete);
        Assert.True(DevicePerkGates.HackingGate("p", 0, tiers).Allowed);
    }

    [Theory]
    [InlineData(PlayerPerkValues.PlayerGateLockpick)]
    [InlineData(PlayerPerkValues.PlayerGateHacking)]
    public void An_undecided_condition_makes_the_gate_incomplete_even_when_the_partial_value_meets_it(byte entry)
    {
        var source = Chain(entry, 3);
        source.Player.Add(new HeldPerk(Booster, 1));
        source.Records[Booster] = new PerkEntryPointsRecord(Booster, [Set(entry, 0, WithKeyword(new FormKey("Synthetic.esp", 0x300)))]);
        var tiers = new EntryPointPerkTiers(source);

        var gate = entry == PlayerPerkValues.PlayerGateLockpick
            ? DevicePerkGates.LockpickGate("p", LockLevel.Master, tiers)
            : DevicePerkGates.HackingGate("p", 3, tiers);

        Assert.False(gate.Allowed);
        Assert.True(gate.Incomplete);
    }

    [Fact]
    public void A_condition_that_evaluates_false_is_an_established_denial()
    {
        var source = Chain(PlayerPerkValues.PlayerGateLockpick, 3);
        source.Player.Add(new HeldPerk(Booster, 1));
        source.Records[Booster] = new PerkEntryPointsRecord(Booster, [Set(PlayerPerkValues.PlayerGateLockpick, 0, Without(Rank1))]);
        var tiers = new EntryPointPerkTiers(source);
        var gate = DevicePerkGates.LockpickGate("p", LockLevel.Master, tiers);
        Assert.True(gate.Allowed);
        Assert.False(gate.Incomplete);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    public void An_isolated_later_rank_record_counts_its_position_in_the_chain(int position, int expected)
    {
        var ranks = new[] { Rank1, Rank2, Rank3, Rank4 };
        var source = new Source();
        source.Player.Add(new HeldPerk(ranks[position - 1], 1));
        foreach (var perk in ranks) source.Records[perk] = new PerkEntryPointsRecord(perk, [Set(PlayerPerkValues.PlayerGateLockpick, 3)]);

        var chains = PerkChain(ranks);
        Assert.Equal(expected, new EntryPointPerkTiers(source, chains).LockpickRanks());
        chains.Records.Clear();
        Assert.Equal(expected, new EntryPointPerkTiers(source, chains).LockpickRanks());
        Assert.Equal(1, new EntryPointPerkTiers(source).LockpickRanks());
    }

    [Fact]
    public void A_failed_unrelated_perk_read_does_not_drop_the_chain_position()
    {
        var source = Chain(PlayerPerkValues.PlayerGateLockpick, 0);
        source.Player.Add(new HeldPerk(Rank3, 1));
        var chains = PerkChain(Rank1, Rank2, Rank3, Rank4);
        chains.Add("000999:Synthetic.esp", "PERK");
        chains.Failing.Add("000999:Synthetic.esp");
        Assert.Equal(3, new EntryPointPerkTiers(source, chains).LockpickRanks());
    }

    [Fact]
    public void A_stored_rank_beyond_the_attached_records_reads_the_remaining_chain()
    {
        var reader = PerkChain(Rank1, Rank2, Rank3);
        reader.Records[RecordKey.Format(Rank3)].PerkEntries = new PerkEntryPointsRecord(Rank3, [Set(PlayerPerkValues.PlayerGateLockpick, 3)]);
        var player = new PlayerPerks();
        player.Increment(RecordKey.Format(Rank1), 3);
        player.Increment(RecordKey.Format(Rank1), 3);
        player.Increment(RecordKey.Format(Rank1), 3, [RecordKey.Format(Rank2)]);

        var tiers = new EntryPointPerkTiers(new RadicleBarterPerks(reader, player, "vendor", null), reader);
        Assert.True(DevicePerkGates.LockpickGate("p", LockLevel.Master, tiers).Allowed);
    }

    [Fact]
    public void A_stored_rank_without_linked_records_reads_the_later_rank_records()
    {
        var source = Chain(PlayerPerkValues.PlayerGateLockpick, 3);
        source.Player.Clear();
        source.Player.AddRange([new HeldPerk(Rank1, 3), new HeldPerk(Booster, 1)]);
        source.Records[Booster] = new PerkEntryPointsRecord(Booster, [Set(PlayerPerkValues.PlayerGateLockpick, 0, Without(Rank2))]);
        source.PlayerFacts.Perks.Clear();
        source.PlayerFacts.Perks.Add(Rank1);
        var chains = PerkChain(Rank1, Rank2, Rank3, Rank4);
        Assert.False(DevicePerkGates.LockpickGate("p", LockLevel.Master, new EntryPointPerkTiers(source)).Allowed);
        Assert.True(DevicePerkGates.LockpickGate("p", LockLevel.Master, new EntryPointPerkTiers(source, chains)).Allowed);
    }

    [Fact]
    public void Perks_without_the_gate_entry_point_leave_the_default()
    {
        var source = new Source();
        source.Player.Add(new HeldPerk(Booster, 1));
        source.Records[Booster] = new PerkEntryPointsRecord(Booster, [Set(PlayerPerkValues.LockpickSweetSpot, 9)]);
        var tiers = new EntryPointPerkTiers(source);

        Assert.Equal((DevicePerkGates.NoReach, DevicePerkGates.NoReach), (tiers.LockpickReach("p"), tiers.HackingReach("p")));
        Assert.False(DevicePerkGates.LockpickGate("p", LockLevel.Advanced, tiers).Allowed);
        Assert.True(DevicePerkGates.LockpickGate("p", LockLevel.Novice, tiers).Allowed);
        Assert.False(DevicePerkGates.HackingGate("p", 1, new EntryPointPerkTiers(null)).Allowed);
        Assert.True(DevicePerkGates.HackingGate("p", 0, new EntryPointPerkTiers(null)).Allowed);
    }

    [Fact]
    public void Non_finite_reach_is_the_lowest_level()
    {
        Assert.Equal(DevicePerkGates.LowestLevel, DevicePerkGates.Held(double.NaN));
    }
}
