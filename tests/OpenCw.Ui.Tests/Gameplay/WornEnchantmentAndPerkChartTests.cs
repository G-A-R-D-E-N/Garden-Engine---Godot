using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Gallery;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Ui.Tests
{

public class WornEnchantmentTests
{
    const string Armor = "000001:Test.esm";
    const string Strength = "000201:Test.esm";
    const string Agility = "000202:Test.esm";

    sealed class Magic : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) => new(MagicEffectKind.PeakValueModifier, 0u,
            effectKey == Strength ? TrackedActorValue.Strength : TrackedActorValue.Agility);
    }

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Armor, "ARMO").Scalars[WornEnchantments.EnchantmentPath] = "000100:Test.esm";
        reader.Add("000100:Test.esm", "ENCH").Effects =
            [new MagicEffectRow(Strength, 2, 0, false), new MagicEffectRow(Agility, 5, 0, true)];
        reader.Add("000101:Test.esm", "ENCH").Effects = [new MagicEffectRow(Agility, 1, 0, false)];
        reader.Add("000300:Test.esm", "AVIF", "CarryWeight");
        reader.Add("000400:Test.esm", "OMOD").OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, WornEnchantments.EnchantmentsProperty, 0u, 1u, 0f, new FormKey("Test.esm", 0x101)),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, WornEnchantments.ActorValuesProperty, 0u, 10u, 0f, new FormKey("Test.esm", 0x300)),
        ];
        return reader;
    }

    [Fact]
    public void Worn_armor_applies_base_and_mod_bonuses_once_and_drops_them_when_removed()
    {
        var worn = new EquippedArmor(Armor, new ItemState(["000400:Test.esm"]), 1u);
        var bonuses = WornEnchantments.Read(Reader(), new Magic(), [worn]);
        var vitals = new PlayerVitals(100, 100, 50, 50);
        vitals.AddBuff("Strength", 3, 60, "Chem");

        WornEnchantments.Apply(vitals, bonuses);
        WornEnchantments.Apply(vitals, bonuses);

        Assert.Equal((5d, 1d, 10d), (vitals.Buff("Strength"), vitals.Buff("Agility"), vitals.Buff("CarryWeight")));
        Assert.Equal(4, vitals.Buffs.Count);

        WornEnchantments.Apply(vitals, WornEnchantments.Read(Reader(), new Magic(), []));

        Assert.Equal((3d, 0d, 0d), (vitals.Buff("Strength"), vitals.Buff("Agility"), vitals.Buff("CarryWeight")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_worn_effect_is_active_only_while_its_condition_holds(bool low)
    {
        var reader = Reader();
        var mgef = reader.Add(Strength, "MGEF");
        mgef.Scalars["MGEF\\Archetype"] = "0";
        mgef.Scalars["MGEF\\Flags"] = "0";
        mgef.Conditions = 1;
        mgef.Rows = [new RecordCondition(new RadicleCondition(0, System.BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, new FormKey("Test.esm", 0x500), null, null)];
        reader.Add("000100:Test.esm", "ENCH").Effects = [new MagicEffectRow(Strength, 2, 0, false)];
        var active = new ActiveMagicEffects();
        var subject = new ConditionSubject("Npc", active) { HasKeyword = (_, _) => low };
        var worn = new List<WornEnchantment>();

        var bonuses = WornEnchantments.Read(reader, new Magic(), [new EquippedArmor(Armor, ItemState.Plain, 1u)],
            WornActiveEffects.Collect(reader, _ => [[]], subject, worn));
        WornActiveEffects.Sync(reader, active, "Npc", worn);
        WornActiveEffects.Sync(reader, active, "Npc", worn);

        Assert.Equal(low, bonuses.ContainsKey("Strength"));
        Assert.Equal(low ? 1 : 0, active.Count);
        WornActiveEffects.Sync(reader, active, "Npc", []);
        Assert.Equal(0, active.Count);
    }

    [Fact]
    public void A_set_row_replaces_its_own_piece_only()
    {
        var reader = Reader();
        reader.Add("000401:Test.esm", "OMOD").OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, WornEnchantments.ActorValuesProperty, 0u, 3u, 0f, new FormKey("Test.esm", 0x300)),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 0, WornEnchantments.ActorValuesProperty, 0u, 5u, 0f, new FormKey("Test.esm", 0x300)),
        ];
        var pieces = new[]
        {
            new EquippedArmor(Armor, new ItemState(["000400:Test.esm"]), 1u),
            new EquippedArmor(Armor, new ItemState(["000401:Test.esm"]), 2u),
        };

        Assert.Equal(15, WornEnchantments.Read(reader, new Magic(), pieces)["CarryWeight"]);
    }

    [Fact]
    public void A_bigger_health_bonus_does_not_cost_current_health()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        WornEnchantments.Apply(vitals, new Dictionary<string, double> { ["Health"] = 10 });
        vitals.AddHealth(10);
        var filled = vitals.Health;

        WornEnchantments.Apply(vitals, new Dictionary<string, double> { ["Health"] = 20 });

        Assert.Equal(filled, vitals.Health);
        Assert.Equal(20, vitals.Buff("Health"));
    }

    [Fact]
    public void Swapping_a_health_penalty_with_a_stale_tag_present_keeps_current_health()
    {
        var vitals = new PlayerVitals(100, 70, 50, 50);
        WornEnchantments.Apply(vitals, new Dictionary<string, double> { ["Strength"] = 1, ["Health"] = -30 });

        WornEnchantments.Apply(vitals, new Dictionary<string, double> { ["Health"] = -20 });

        Assert.Equal(70, vitals.Health);
        Assert.Equal(-20, vitals.Buff("Health"));
    }
}

public class PerkChartReentryTests
{
    [Fact]
    public void The_info_panel_lists_unmet_requirements()
    {
        var unmet = new UnmetRequirement(UnmetKind.Level, 14, 11, "");
        var entry = new PerkChartEntry("p", "Perk", PerkChartKind.Perk, 0, 0, 1,
            [new PerkRankInfo("Rank", 14, null, [unmet])], false);
        var state = new LevelUpState([entry], "p", 11, 1, 0f, false, false, 1, false);

        var text = LevelUpArt.Build(state, 0, SwfTranslations.Empty, false).Text[LevelUpArt.InfoReqs];

        Assert.Equal(PerkChartProjection.Describe(unmet), text);
    }

    [Fact]
    public void Accepting_a_special_row_in_the_pip_boy_asks_for_the_perk_chart()
    {
        var asked = 0;
        Action open = () => asked++;
        var view = new StatusListView(new PlayerStatusModel(new SamplePlayerStatus(), null, true, false, true));
        view.Status.SetSubTab(1);
        Assert.Equal(StatusSubTab.Special, view.Status.SubTab);
        PlayerStatusModel.PerkChartRequested += open;
        try
        {
            Assert.True(view.Handle(MenuInputAction.Accept));
        }
        finally
        {
            PlayerStatusModel.PerkChartRequested -= open;
        }
        Assert.Equal(1, asked);
    }
}
}
