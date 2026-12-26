using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests;

public class RecipePerkRequirementTests
{
    const byte Or = 1;
    const string Global = "000D01:Fallout4.esm";
    const string PerkA = "000F01:Fallout4.esm";
    const string PerkB = "000F02:Fallout4.esm";
    const string PerkC = "000F03:Fallout4.esm";

    sealed class Facts : IRecipeFacts
    {
        public HashSet<FormKey> Perks { get; } = new();
        public double? GlobalValue { get; set; }

        public double? Level => null;
        public bool? HasPerk(FormKey perk) => Perks.Contains(perk);
        public bool? HasKeyword(FormKey keyword) => null;
        public double? Global(FormKey global) => GlobalValue;
        public int ItemCount(FormKey item) => 0;
    }

    static RecordCondition Row(string function, string param1, float value, byte flags = 0) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, FakeRecordReader.Key(param1), null, null);

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void A_perk_in_an_or_group_is_met_when_the_group_passes(double global, bool met)
    {
        var conditions = new[] { Row("HasPerk", PerkA, 1, Or), Row("GetGlobalValue", Global, 1) };

        var perk = Assert.Single(RecipePerkRequirements.Extract(new FakeRecordReader(), conditions, new Facts { GlobalValue = global }));

        Assert.Equal(met, perk.Met);
    }

    [Fact]
    public void Bypassing_perks_does_not_grant_a_perk_the_recipe_requires_to_be_missing()
    {
        var conditions = new[] { Row("HasPerk", PerkA, 1), Row("HasPerk", PerkB, 0) };
        var facts = new Facts();

        Assert.True(RecipePerkRequirements.PassesWithoutPerks(conditions, facts));

        facts.Perks.Add(FakeRecordReader.Key(PerkB));
        Assert.False(RecipePerkRequirements.PassesWithoutPerks(conditions, facts));
    }

    [Fact]
    public void Bypassing_perks_still_takes_the_answers_the_world_gives()
    {
        var conditions = new[] { Row("HasPerk", PerkA, 1), Row("HasPerk", PerkB, 0), Row("GetGlobalValue", Global, 1) };
        var answered = RadicleConditionFunctions.Id("GetGlobalValue")!.Value;
        var facts = new Facts();

        Assert.False(RecipePerkRequirements.PassesWithoutPerks(conditions, facts));
        Assert.True(RecipePerkRequirements.PassesWithoutPerks(conditions, facts, c => c.Row.Function == answered ? 1.0 : null));
    }

    [Fact]
    public void A_rank_chain_read_with_a_failure_is_not_cached()
    {
        var reader = new FakeRecordReader();
        reader.Add(PerkA, "PERK").Scalars["PERK\\NextPerk"] = PerkB;
        reader.Add(PerkB, "PERK").Scalars["PERK\\NextPerk"] = PerkC;
        reader.Add(PerkC, "PERK");
        reader.Failing.Add(PerkB + "|PERK\\NextPerk");
        var cache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(0, RecipePerkRequirements.RankOf(reader, PerkC, cache));
        reader.Failing.Clear();

        Assert.Equal(3, RecipePerkRequirements.RankOf(reader, PerkC, cache));
    }
}
