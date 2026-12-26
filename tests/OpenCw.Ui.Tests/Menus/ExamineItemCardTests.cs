using System;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Ui.Tests;

public sealed class ExamineItemCardTests
{
    private const string BenchKeyword = "000010:Test.esm";
    private const string SlotKeyword = "000011:Test.esm";
    private const string Ammo10mm = "000020:Test.esm";
    private const string Ammo308 = "000021:Test.esm";
    private const string EnergyDamageType = "000030:Test.esm";
    private const string PoisonDamageType = "000031:Test.esm";
    private const string RadDamageType = "000032:Test.esm";
    private const string EnergyResistAv = "000040:Test.esm";
    private const string PoisonResistAv = "000041:Test.esm";
    private const string RadResistAv = "000042:Test.esm";
    private const string WeaponId = "000100:Test.esm";
    private const string ModStrongId = "000101:Test.esm";
    private const string RecipeStrongId = "000102:Test.esm";
    private const string ArmorId = "000200:Test.esm";
    private const string ModHeavyArmorId = "000201:Test.esm";
    private const string RecipeHeavyArmorId = "000202:Test.esm";
    private const string BrewId = "000300:Test.esm";
    private const string RecipeBrewId = "000301:Test.esm";

    private static readonly SwfTranslations Words = SwfTranslations.Parse(Encoding.UTF8.GetBytes(
        "$wt\tWT\n$val\tVAL\n$INVENTORY\tINVENTORY\n$MOD SLOTS\tMOD SLOTS\n$CURRENT MODS:\tCURRENT MODS:\n$AVAILABLE MODS:\tAVAILABLE MODS:\n$REQUIRES:\tREQUIRES:\n"));

    [Fact]
    public void Weapon_bench_produces_live_stats_and_mod_comparison_deltas()
    {
        var (reader, items) = WeaponWorld();
        var bench = new RecordBenchRecipes(reader, items, [BenchKeyword], "Weapons Workbench", null, BenchKinds.Weapons);
        var ctrl = new WorkbenchController(bench);

        var targetState = ctrl.ArtState();
        Assert.Equal(WorkbenchView.Targets, targetState.View);
        Assert.Equal(new[] { CardEntry.ValueKey, CardEntry.WeightKey, BenchItemCard.AmmoLabel, BenchItemCard.DamageLabel },
            targetState.CardEntries.Select(e => e.Label));
        Assert.Equal("18", targetState.CardEntries.Single(e => e.Label == BenchItemCard.DamageLabel).Value);
        Assert.Equal("10mm", targetState.CardEntries.Single(e => e.Label == BenchItemCard.AmmoLabel).Value);
        Assert.All(targetState.CardEntries, e => Assert.Equal(0, e.DiffRating));

        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        var optionState = ctrl.ArtState();
        Assert.Equal(WorkbenchView.Options, optionState.View);

        var dmg = optionState.CardEntries.Single(e => e.Label == BenchItemCard.DamageLabel);
        Assert.Equal("28", dmg.Value);
        Assert.Equal(10, dmg.Difference, 3);
        Assert.Equal(1, dmg.DiffRating);
        Assert.Equal(".308", optionState.CardEntries.Single(e => e.Label == BenchItemCard.AmmoLabel).Value);
    }

    [Fact]
    public void Weapon_bench_produces_typed_weapon_damage_and_comparison_deltas()
    {
        var (reader, items) = WeaponWorld();
        reader.Add(EnergyResistAv, "AVIF", "EnergyResist");
        reader.Add(PoisonResistAv, "AVIF", "PoisonResist");
        reader.Add(RadResistAv, "AVIF", "RadResistExposure");
        reader.Add(EnergyDamageType, "DMGT", "dtEnergy").Scalars["DMGT\\ActorValue"] = EnergyResistAv;
        reader.Add(PoisonDamageType, "DMGT", "dtPoison").Scalars["DMGT\\ActorValue"] = PoisonResistAv;
        reader.Add(RadDamageType, "DMGT", "dtRadiationExposure").Scalars["DMGT\\ActorValue"] = RadResistAv;
        reader.Records[WeaponId].Lists["WEAP\\DamageType"] = [EnergyDamageType];
        reader.Records[WeaponId].Lists["WEAP\\DamageAmount"] = ["12"];
        reader.Records[ModStrongId].OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.FormFloat, 2, WeaponDamageChannels.DamageTypeValuesProperty, 0u, BitConverter.SingleToUInt32Bits(8f), 0f, new FormKey("Test.esm", 0x30)),
            new OmodPropertyEntry((byte)OmodValueType.FormFloat, 2, WeaponDamageChannels.DamageTypeValuesProperty, 0u, BitConverter.SingleToUInt32Bits(15f), 0f, new FormKey("Test.esm", 0x32)),
            new OmodPropertyEntry((byte)OmodValueType.FormFloat, 2, WeaponDamageChannels.DamageTypeValuesProperty, 0u, BitConverter.SingleToUInt32Bits(5f), 0f, new FormKey("Test.esm", 0x31)),
        ];
        var bench = new RecordBenchRecipes(reader, items, [BenchKeyword], "Weapons Workbench", null, BenchKinds.Weapons);
        var ctrl = new WorkbenchController(bench);

        var targetState = ctrl.ArtState();
        Assert.Equal("12", targetState.CardEntries.Single(e => e.Label == BenchItemCard.EnergyDamageLabel).Value);

        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        var optionState = ctrl.ArtState();

        var energy = optionState.CardEntries.Single(e => e.Label == BenchItemCard.EnergyDamageLabel);
        Assert.Equal("20", energy.Value);
        Assert.Equal(8, energy.Difference, 3);
        Assert.Equal(1, energy.DiffRating);

        var rad = optionState.CardEntries.Single(e => e.Label == BenchItemCard.RadDamageLabel);
        Assert.Equal("15", rad.Value);
        Assert.Equal(15, rad.Difference, 3);
        Assert.Equal(1, rad.DiffRating);

        var poison = optionState.CardEntries.Single(e => e.Label == BenchItemCard.PoisonDamageLabel);
        Assert.Equal("5", poison.Value);
        Assert.Equal(5, poison.Difference, 3);
        Assert.Equal(1, poison.DiffRating);
    }

    [Fact]
    public void Armor_bench_produces_resistance_and_weight_comparison_deltas()
    {
        var (reader, items) = ArmorWorld();
        var bench = new RecordBenchRecipes(reader, items, [BenchKeyword], "Armor Workbench", null, BenchKinds.Armor);
        var ctrl = new WorkbenchController(bench);

        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        var state = ctrl.ArtState();

        var ballistic = state.CardEntries.Single(e => e.Label == BenchItemCard.ResistLabel);
        Assert.Equal("25", ballistic.Value);
        Assert.Equal(15, ballistic.Difference, 3);
        Assert.Equal(1, ballistic.DiffRating);

        var energy = state.CardEntries.Single(e => e.Label == BenchItemCard.EnergyResistLabel);
        Assert.Equal("20", energy.Value);
        Assert.Equal(20, energy.Difference, 3);
        Assert.Equal(1, energy.DiffRating);

        var poison = state.CardEntries.Single(e => e.Label == BenchItemCard.PoisonResistLabel);
        Assert.Equal("12", poison.Value);
        Assert.Equal(12, poison.Difference, 3);
        Assert.Equal(1, poison.DiffRating);

        var weight = state.CardEntries.Single(e => e.Label == CardEntry.WeightKey);
        Assert.Equal("8", weight.Value);
        Assert.Equal(3, weight.Difference, 3);
        Assert.Equal(-1, weight.DiffRating);

        var value = state.CardEntries.Single(e => e.Label == CardEntry.ValueKey);
        Assert.Equal("125", value.Value);
        Assert.Equal(50, value.Difference, 3);
        Assert.Equal(1, value.DiffRating);
    }

    [Fact]
    public void Crafting_bench_shows_created_item_card_entries()
    {
        var reader = new FakeRecordReader();
        var brew = reader.Add(BrewId, "ALCH", name: "Purified Water");
        brew.Scalars["ALCH\\Weight"] = "0.5";
        brew.Scalars["ALCH\\Value"] = "20";
        reader.AddRecipe(RecipeBrewId, BrewId, BenchKeyword, []);
        var bench = new RecordBenchRecipes(reader, new PlayerItems(), [BenchKeyword], "Cooking Station");
        var ctrl = new WorkbenchController(bench);

        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        var state = ctrl.ArtState();

        Assert.Equal("0.5", state.CardEntries.Single(e => e.Label == CardEntry.WeightKey).Value);
        Assert.Equal("20", state.CardEntries.Single(e => e.Label == CardEntry.ValueKey).Value);
        Assert.All(state.CardEntries, e => Assert.Equal(0, e.DiffRating));
    }

    [Fact]
    public void Crafting_bench_previews_default_mods_on_created_items()
    {
        var (reader, _) = WeaponWorld();
        reader.AddRecipe(RecipeBrewId, WeaponId, BenchKeyword, []);
        var items = new PlayerItems
        {
            DefaultState = id => id == WeaponId ? ItemState.Plain.With(ModStrongId) : ItemState.Plain,
        };
        var bench = new RecordBenchRecipes(reader, items, [BenchKeyword], "Weapons Crafting");
        var ctrl = new WorkbenchController(bench);

        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        Assert.True(ctrl.Handle(MenuInputAction.Accept));
        var state = ctrl.ArtState();

        Assert.Equal("28", state.CardEntries.Single(e => e.Label == BenchItemCard.DamageLabel).Value);
        Assert.Equal(".308", state.CardEntries.Single(e => e.Label == BenchItemCard.AmmoLabel).Value);
    }

    [Fact]
    public void Transient_record_read_failure_returns_empty_and_recovers_on_retry()
    {
        var (reader, items) = WeaponWorld();
        var bench = new RecordBenchRecipes(reader, items, [BenchKeyword], "Weapons Workbench", null, BenchKinds.Weapons);
        var ctrl = new WorkbenchController(bench);
        var initialStamp = bench.Stamp;

        reader.Failing.Add(WeaponId + "|WEAP\\BaseDamage");
        Assert.Empty(ctrl.ArtState().CardEntries);
        Assert.Equal(initialStamp, bench.Stamp);

        var notifications = 0;
        ctrl.Changed += () =>
        {
            notifications++;
            _ = ctrl.ArtState();
        };
        for (var i = 0; i < 6; i++)
            ctrl.Tick(0.016);
        Assert.Equal(3, notifications);
        Assert.Equal(initialStamp, bench.Stamp);

        reader.Failing.Remove(WeaponId + "|WEAP\\BaseDamage");
        ctrl.Tick(0.25);
        Assert.Equal(4, notifications);
        Assert.Single(ctrl.Rows.Rows);
        var recovered = ctrl.ArtState().CardEntries;
        Assert.Equal("18", recovered.Single(e => e.Label == BenchItemCard.DamageLabel).Value);
        ctrl.Tick(0.25);
        Assert.Equal(4, notifications);
    }

    [Fact]
    public void ExamineArt_binds_ItemCardList_mc_with_comparison_frames_and_hides_when_empty()
    {
        var emptyState = new BenchArtState(WorkbenchView.Targets, "Rifle", new BenchArtColumn([]), new BenchArtColumn([]), []);
        var hidden = ExamineArt.Shell(emptyState, Words);
        Assert.Contains(ExamineArt.ItemCard, hidden.Hide);
        Assert.DoesNotContain(hidden.Sprites, s => s.Parent == ExamineArt.ItemCard);

        var entries = new CardEntry[]
        {
            new(CardEntry.ValueKey, "125", 50, 1, NumberText.Decimals),
            new(CardEntry.WeightKey, "8", 3, -1, NumberText.Decimals),
            new(BenchItemCard.DamageLabel, "28", 10, 1, NumberText.Decimals),
        };
        var state = emptyState with { CardEntries = entries };
        var shown = ExamineArt.Shell(state, Words);

        Assert.Contains(ExamineArt.ItemCard, shown.Show);
        Assert.DoesNotContain(ExamineArt.ItemCard, shown.Hide);
        var cards = shown.Sprites.Where(s => s.Parent == ExamineArt.ItemCard).ToList();
        Assert.Equal(3, cards.Count);
        Assert.All(cards, c =>
        {
            Assert.Equal(ItemCardArt.Entry, c.Template);
            Assert.Equal(ItemCardArt.Scale, c.Scale);
        });
        Assert.Equal("VAL", cards[0].Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("125", cards[0].Overrides![ItemCardArt.ValueField].Text);
        Assert.Equal(1, cards[0].Overrides![ItemCardArt.ComparisonField].Frame);
        Assert.Equal("WT", cards[1].Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("8", cards[1].Overrides![ItemCardArt.ValueField].Text);
        Assert.Equal(4, cards[1].Overrides![ItemCardArt.ComparisonField].Frame);
        Assert.Equal("Damage", cards[2].Overrides![ItemCardArt.LabelField].Text);
        Assert.Equal("28", cards[2].Overrides![ItemCardArt.ValueField].Text);
        Assert.Equal(1, cards[2].Overrides![ItemCardArt.ComparisonField].Frame);
    }

    [Fact]
    public void Armor_card_reads_each_mod_once()
    {
        var (reader, _) = ArmorWorld();

        BenchItemCard.ForItem(reader, ArmorId, [ModHeavyArmorId], [ModHeavyArmorId]);

        Assert.Equal(ModHeavyArmorId, Assert.Single(reader.OmodCalls));
    }

    [Fact]
    public void Card_ignores_mod_rows_of_another_form_type()
    {
        var (reader, _) = ArmorWorld();
        reader.Records[ModHeavyArmorId].Scalars["OMOD\\FormType"] = ObjectModMath.WeaponFormType;

        var entries = BenchItemCard.ForItem(reader, ArmorId, [ModHeavyArmorId]);

        Assert.Equal("10", entries.Single(e => e.Label == BenchItemCard.ResistLabel).Value);
        Assert.Equal("5", entries.Single(e => e.Label == CardEntry.WeightKey).Value);
    }

    private static (FakeRecordReader Reader, PlayerItems Items) WeaponWorld()
    {
        var reader = new FakeRecordReader();
        reader.Add(SlotKeyword, "KYWD", "ap_Gun_Receiver", name: "Receiver");
        reader.Add(Ammo10mm, "AMMO", "Ammo10mm", name: "10mm");
        reader.Add(Ammo308, "AMMO", "Ammo308", name: ".308");
        var weapon = reader.Add(WeaponId, "WEAP", name: "10mm Pistol");
        weapon.Scalars["WEAP\\BaseDamage"] = "18";
        weapon.Scalars["WEAP\\Weight"] = "3.5";
        weapon.Scalars["WEAP\\Value"] = "50";
        weapon.Scalars["WEAP\\Ammo"] = Ammo10mm;
        weapon.Lists["WEAP\\AttachParentSlots"] = [SlotKeyword];
        var mod = reader.Add(ModStrongId, "OMOD", name: "Powerful .308 Receiver");
        mod.Scalars["OMOD\\FormType"] = ObjectModMath.WeaponFormType;
        mod.Scalars["OMOD\\AttachPoint"] = SlotKeyword;
        mod.OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.Float, 2, WeaponProperty.AttackDamage, BitConverter.SingleToUInt32Bits(10f), 0u, 0f, null),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 0, WeaponProperty.Ammo, 0u, 0u, 0f, new FormKey("Test.esm", 0x21)),
        ];
        reader.AddRecipe(RecipeStrongId, ModStrongId, BenchKeyword, []);
        var items = new PlayerItems();
        items.Add(WeaponId, 1);
        return (reader, items);
    }

    private static (FakeRecordReader Reader, PlayerItems Items) ArmorWorld()
    {
        var reader = new FakeRecordReader();
        reader.Add(SlotKeyword, "KYWD", "ap_Armor_Material", name: "Material");
        reader.Add(EnergyResistAv, "AVIF", "EnergyResist");
        reader.Add(PoisonResistAv, "AVIF", "PoisonResist");
        reader.Add(EnergyDamageType, "DMGT", "dtEnergy", name: "Energy").Scalars["DMGT\\ActorValue"] = EnergyResistAv;
        reader.Add(PoisonDamageType, "DMGT", "dtPoison", name: "Poison").Scalars["DMGT\\ActorValue"] = PoisonResistAv;
        var armor = reader.Add(ArmorId, "ARMO", name: "Leather Chest");
        armor.Scalars["ARMO\\ArmorRating"] = "10";
        armor.Scalars["ARMO\\Weight"] = "5";
        armor.Scalars["ARMO\\Value"] = "75";
        armor.Lists["ARMO\\AttachParentSlots"] = [SlotKeyword];
        var mod = reader.Add(ModHeavyArmorId, "OMOD", name: "Studded");
        mod.Scalars["OMOD\\FormType"] = ObjectModMath.ArmorFormType;
        mod.Scalars["OMOD\\AttachPoint"] = SlotKeyword;
        mod.OmodRows =
        [
            new OmodPropertyEntry((byte)OmodValueType.Int, 2, DamageResistanceRecords.ArmorRatingProperty, 15u, 0u, 0f, null),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, DamageResistanceRecords.ArmorDamageTypeValuesProperty, 0u, 20u, 0f, new FormKey("Test.esm", 0x30)),
            new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, DamageResistanceRecords.ArmorDamageTypeValuesProperty, 0u, 12u, 0f, new FormKey("Test.esm", 0x31)),
            new OmodPropertyEntry((byte)OmodValueType.Float, 2, ArmorProperty.Weight, BitConverter.SingleToUInt32Bits(3f), 0u, 0f, null),
            new OmodPropertyEntry((byte)OmodValueType.Int, 2, ArmorProperty.Value, 50u, 0u, 0f, null),
        ];
        reader.AddRecipe(RecipeHeavyArmorId, ModHeavyArmorId, BenchKeyword, []);
        var items = new PlayerItems();
        items.Add(ArmorId, 1);
        return (reader, items);
    }
}
