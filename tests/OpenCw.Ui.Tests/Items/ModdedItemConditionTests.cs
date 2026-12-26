using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests
{

public class ModdedItemConditionTests
{
    const string Rifle = "000A01:Fallout4.esm";
    const string Barrel = "000B01:Fallout4.esm";
    const string Tagger = "000B02:Fallout4.esm";
    const string BarrelSlot = "000C01:Fallout4.esm";
    const string Tag = "000AA1:Fallout4.esm";
    const string Steel = "000D01:Fallout4.esm";
    const string BarrelRecipe = "000E01:Fallout4.esm";
    const string Weapon = "1346454871";
    const string Slot = "ap_Gun_Barrel";

    static RecordCondition ItemRow(float value) =>
        new(new RadicleCondition(0, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id("ModdedItemHasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, FakeRecordReader.Key(Tag), null, null);

    static (RecordBenchRecipes Bench, PlayerItems Items) World(float wanted, bool tagged)
    {
        var reader = new FakeRecordReader();
        var rifle = reader.Add(Rifle, "WEAP", name: "Rifle");
        rifle.Lists["WEAP\\AttachParentSlots"] = [BarrelSlot];
        rifle.Lists["WEAP\\Keywords"] = [];
        reader.Add(Steel, "MISC", name: "Steel");
        reader.Add(BarrelSlot, "KYWD", Slot);
        reader.Add(Tag, "KYWD", "tag");
        var mod = reader.Add(Barrel, "OMOD", name: "Barrel");
        mod.Scalars["OMOD\\FormType"] = Weapon;
        mod.Scalars["OMOD\\AttachPoint"] = BarrelSlot;
        var tagger = reader.Add(Tagger, "OMOD", name: "Tagger");
        tagger.OmodRows = [new OmodPropertyEntry((byte)OmodValueType.FormInt, FunctionType: 2, Property: 31, Value1: 0u, Value2: 0u, Step: 0f, Value1Form: FakeRecordReader.Key(Tag))];
        var cobj = reader.AddRecipe(BarrelRecipe, Barrel, "000F01:Fallout4.esm", [], (Steel, 1));
        cobj.Recipe = cobj.Recipe! with { Bench = null, Conditions = [ItemRow(wanted)] };
        var items = new PlayerItems();
        items.Add(Steel, 5);
        items.Add(Rifle, tagged ? new ItemState([Tagger]) : ItemState.Plain, 1);
        var bench = new RecordBenchRecipes(reader, items, [], "Weapons Workbench",
            new RecordBenchOptions { BenchType = BenchKinds.Weapons, Facts = new PlayerRecipeFacts(items) });
        return (bench, items);
    }

    [Fact]
    public void A_crafting_recipe_has_no_item_so_its_keyword_row_cannot_replace_a_perk()
    {
        const string Bench = "000F01:Fallout4.esm";
        const string Item = "000A02:Fallout4.esm";
        const string Perk = "000AA2:Fallout4.esm";
        var reader = new FakeRecordReader();
        reader.Add(Item, "MISC", name: "Widget");
        reader.Add(Steel, "MISC", name: "Steel");
        var cobj = reader.AddRecipe(BarrelRecipe, Item, Bench, [], (Steel, 1));
        var either = new RecordCondition(
            new RadicleCondition(1, BitConverter.SingleToUInt32Bits(1f), RadicleConditionFunctions.Id("ModdedItemHasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, FakeRecordReader.Key(Tag), null, null);
        var perk = new RecordCondition(
            new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), RadicleConditionFunctions.Id("HasPerk")!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, FakeRecordReader.Key(Perk), null, null);
        cobj.Recipe = cobj.Recipe! with { Conditions = [either, perk] };
        var items = new PlayerItems();
        items.Add(Steel, 5);
        var bench = new RecordBenchRecipes(reader, items, [Bench], "Bench",
            new RecordBenchOptions { Facts = new PlayerRecipeFacts(items) });
        var slot = bench.SlotsOf(RecordBenchRecipes.TargetId).Single().Id;

        Assert.Equal(WorkbenchOptionState.PerkRequired, bench.StateOf(RecordBenchRecipes.TargetId, slot, BarrelRecipe));
        Assert.False(bench.Craft(RecordBenchRecipes.TargetId, slot, BarrelRecipe).Ok);
        Assert.Equal(5, items.CountOf(Steel));
    }

    static string Target(RecordBenchRecipes bench) => bench.Targets.Single(t => t.Id.StartsWith("item:" + Rifle)).Id;

    [Theory]
    [InlineData(0f, false)]
    [InlineData(1f, true)]
    public void A_mod_is_offered_when_the_selected_item_meets_its_keyword_row(float wanted, bool tagged)
    {
        var (bench, _) = World(wanted, tagged);
        Assert.Equal(1, bench.RecipeCount);
        Assert.Contains(bench.OptionsOf(Target(bench), Slot), o => o.Id == BarrelRecipe);
        Assert.Equal(WorkbenchOptionState.Available, bench.StateOf(Target(bench), Slot, BarrelRecipe));
        Assert.True(bench.Craft(Target(bench), Slot, BarrelRecipe).Ok);
    }

    [Theory]
    [InlineData(0f, true)]
    [InlineData(1f, false)]
    public void A_mod_is_refused_when_the_selected_item_fails_its_keyword_row(float wanted, bool tagged)
    {
        var (bench, items) = World(wanted, tagged);
        Assert.DoesNotContain(bench.OptionsOf(Target(bench), Slot), o => o.Id == BarrelRecipe);
        Assert.Equal(WorkbenchOptionState.Unavailable, bench.StateOf(Target(bench), Slot, BarrelRecipe));
        Assert.False(bench.Craft(Target(bench), Slot, BarrelRecipe).Ok);
        Assert.Equal(5, items.CountOf(Steel));
    }
}
}
