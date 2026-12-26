using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Ui.Tests
{

public class WorkbenchScrapTests
{
    const string Rifle = "000A01:Fallout4.esm";
    const string Steel = "000A02:Fallout4.esm";
    const string ScrapSteel = "000A03:Fallout4.esm";
    const string Screw = "000A04:Fallout4.esm";
    const string Barrel = "000A05:Fallout4.esm";
    const string Grip = "000A06:Fallout4.esm";
    const string BaseList = "000A07:Fallout4.esm";
    const string SecondList = "000A08:Fallout4.esm";
    const string Unscrappable = "000A09:Fallout4.esm";
    const string ScrewScalar = "000A0A:Fallout4.esm";
    const string Bench = "000F01:Fallout4.esm";
    const string CannotScrapGmst = "000A0B:Fallout4.esm";

    bool _equipped;
    double? _multiplier = 0.5;

    static (FakeRecordReader Reader, PlayerItems Items) World()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Rifle").Lists["WEAP\\Keywords"] = [];
        reader.Add(Unscrappable, "KYWD", "UnscrappableObject");
        reader.Add(Steel, "CMPO", name: "Steel").Scalars[RecordRows.ComponentScrapItemPath] = ScrapSteel;
        reader.Add(ScrapSteel, "MISC", name: "Scrap Steel");
        reader.Add(Screw, "CMPO", name: "Screw").Scalars["CMPO\\ModScrapScalar"] = ScrewScalar;
        reader.Add(Barrel, "OMOD", name: "Barrel");
        reader.Add(Grip, "OMOD", name: "Grip");
        reader.AddRecipe("000B01:Fallout4.esm", Barrel, Bench, [], (Steel, 3), (Screw, 8));
        reader.AddRecipe("000B02:Fallout4.esm", Grip, Bench, [], (Steel, 3));
        reader.Add(BaseList, "FLST").Lists["FLST\\Items"] = [Rifle];
        reader.Add(SecondList, "FLST").Lists["FLST\\Items"] = [Rifle];
        ListRecipe(reader, "000B03:Fallout4.esm", BaseList, 3);
        ListRecipe(reader, "000B04:Fallout4.esm", SecondList, 100);
        var items = new PlayerItems();
        items.Add(Rifle, ItemState.Plain.With(Barrel).With(Grip), 1);
        return (reader, items);
    }

    static void ListRecipe(FakeRecordReader reader, string id, string list, uint count)
    {
        var record = reader.AddRecipe(id, list, Bench, [], (Steel, count));
        record.Recipe = record.Recipe! with { Bench = null };
    }

    RecordBenchRecipes Make(FakeRecordReader reader, PlayerItems items) =>
        new(reader, items, [Bench], "Weapons Workbench", new RecordBenchOptions
        {
            BenchType = BenchKinds.Weapons,
            Scrap = new ScrapRules(() => _multiplier, _ => 0, (_, _) => _equipped),
        });

    static string Target(RecordBenchRecipes bench) => bench.Targets.Single(t => t.Id.StartsWith("item:" + Rifle)).Id;

    [Fact]
    public void Scrapping_sums_mod_and_first_list_recipes_before_scaling_and_pays_scrap_items()
    {
        var (reader, items) = World();
        var bench = Make(reader, items);

        var preview = bench.PreviewScrap(Target(bench));
        Assert.Equal([(ScrapSteel, 4)], preview.Yield.Select(part => (part.Id, part.Needed)));
        Assert.True(bench.ScrapItem(Target(bench)).Ok);

        Assert.Equal(0, items.CountOf(Rifle));
        Assert.Equal(4, items.CountOf(ScrapSteel));
        Assert.Equal(0, items.CountOf(Screw));
    }

    [Fact]
    public void Scrapping_is_refused_without_destroying_the_item()
    {
        var (reader, items) = World();
        var bench = Make(reader, items);
        void Refused(string reason)
        {
            var result = bench.ScrapItem(Target(bench));
            Assert.Equal((false, reason), (result.Ok, result.Reason));
            Assert.Equal(1, items.CountOf(Rifle));
        }

        _equipped = true;
        Refused(RecordBenchRecipes.EquippedText);
        _equipped = false;

        _multiplier = null;
        Refused(RecordBenchRecipes.UnreadableText);
        reader.Add(CannotScrapGmst, "GMST", "sCannotScrap").Scalars[GmstSettings.StringPath] = " ";
        _multiplier = 0.01;
        Refused(RecordBenchRecipes.CannotScrapText);
        _multiplier = 0.5;

        reader.Records[Rifle].Lists["WEAP\\Keywords"] = [Unscrappable];
        Refused(RecordBenchRecipes.CannotScrapText);
        reader.Records[Rifle].Lists["WEAP\\Keywords"] = [];

        reader.Records[Grip].OmodRows = [new OmodPropertyEntry((byte)OmodValueType.FormInt, 2, 31, 0, 0, 0f, new FormKey("Fallout4.esm", 0xA09))];
        Refused(RecordBenchRecipes.CannotScrapText);

        // A later mod removing the keyword makes the item scrappable again.
        reader.Records[Barrel].OmodRows = reader.Records[Grip].OmodRows;
        reader.Records[Grip].OmodRows = [new OmodPropertyEntry((byte)OmodValueType.FormInt, 1, 31, 0, 0, 0f, new FormKey("Fallout4.esm", 0xA09))];
        Assert.True(bench.ScrapItem(Target(bench)).Ok);
    }

    [Fact]
    public void An_unmodded_item_can_be_scrapped_when_no_mod_recipe_passes()
    {
        var reader = new FakeRecordReader();
        reader.Add(Rifle, "WEAP", name: "Rifle").Lists["WEAP\\Keywords"] = [];
        reader.Add(Steel, "CMPO", name: "Steel").Scalars[RecordRows.ComponentScrapItemPath] = ScrapSteel;
        reader.Add(ScrapSteel, "MISC", name: "Scrap Steel");
        reader.Add(BaseList, "FLST").Lists["FLST\\Items"] = [Rifle];
        ListRecipe(reader, "000B03:Fallout4.esm", BaseList, 4);
        var items = new PlayerItems();
        items.Add(Rifle, ItemState.Plain, 1);
        var bench = Make(reader, items);

        Assert.True(bench.ScrapItem(Target(bench)).Ok);
        Assert.Equal(2, items.CountOf(ScrapSteel));
    }

    [Fact]
    public void A_bench_with_every_mod_recipe_gated_still_opens_to_scrap_held_items()
    {
        var (reader, items) = World();
        var gated = new[] { new RecordCondition(new RadicleCondition(0, 0, Radicle.Interop.ConditionFunctions.Id("GetLevel")!.Value, 0, 0, 0, 0, 0, 0, null, null), null, null, null, null) };
        foreach (var id in new[] { "000B01:Fallout4.esm", "000B02:Fallout4.esm" })
            reader.Records[id].Recipe = reader.Records[id].Recipe! with { Conditions = gated };
        var bench = Make(reader, items);

        Assert.Equal((0, 2), (bench.RecipeCount, bench.HiddenCount));
        Assert.Null(bench.Notice);
        Assert.NotNull(Target(bench));
    }

    [Fact]
    public void A_bench_with_no_recipes_still_opens_to_scrap_held_items()
    {
        const string Furniture = "000F02:Fallout4.esm";
        var (reader, items) = World();
        var furniture = reader.Add(Furniture, "FURN", name: "Weapons Workbench");
        furniture.BenchType = BenchKinds.Weapons;
        furniture.Links["KWDA"] = [Bench];
        foreach (var id in new[] { "000B01:Fallout4.esm", "000B02:Fallout4.esm", "000B03:Fallout4.esm", "000B04:Fallout4.esm" })
            reader.Records.Remove(id);
        var service = new WorkbenchService(reader, items, scrap: new ScrapRules(() => _multiplier, _ => 0, (_, _) => _equipped));

        var bench = service.Open(Furniture)?.Bench;

        Assert.NotNull(bench);
        Assert.Equal(0, bench.RecipeCount);
        Assert.NotNull(Target(bench));
    }

    [Fact]
    public void Scrapping_releases_held_references_beyond_the_stock_left()
    {
        var (reader, items) = World();
        var ledger = new ContainerLedger();
        ledger.WatchHeldReferences(items, _ => true);
        ledger.HeldReferences["000C01:Fallout4.esm"] = ("000C02:Fallout4.esm", Rifle, 1);
        var bench = Make(reader, items);

        Assert.True(bench.ScrapItem(Target(bench)).Ok);
        Assert.Empty(ledger.HeldReferences);
    }

    [Fact]
    public void Compare_on_an_item_confirms_the_yield_then_accept_scraps_it()
    {
        var (reader, items) = World();
        var controller = new WorkbenchController(Make(reader, items));
        Assert.Contains(controller.Hints, hint => hint.Label == WorkbenchController.ScrapVerb);

        controller.Handle(MenuInputAction.Compare);
        Assert.Equal(WorkbenchView.Confirm, controller.View);
        var art = controller.ArtState();
        Assert.Equal(("Rifle (+2)", RecordBenchRecipes.ScrapQuestionText), (art.Item, art.Question));
        Assert.Equal("Scrap Steel (4)", ExamineArt.YieldText(art.Needs.Single()));
        controller.Handle(MenuInputAction.Back);
        Assert.Equal(WorkbenchView.Targets, controller.View);
        Assert.Equal(1, items.CountOf(Rifle));

        controller.Handle(MenuInputAction.Compare);
        _multiplier = 1;
        controller.Handle(MenuInputAction.Accept);
        Assert.Equal((WorkbenchView.Confirm, WorkbenchController.ChangedText), (controller.View, controller.Message));
        Assert.Equal(1, items.CountOf(Rifle));
        _multiplier = 0.5;
        controller.Handle(MenuInputAction.Accept);
        controller.Handle(MenuInputAction.Accept);
        Assert.Equal((WorkbenchView.Targets, WorkbenchController.DoneText), (controller.View, controller.Message));
        Assert.Equal((0, 4), (items.CountOf(Rifle), items.CountOf(ScrapSteel)));
    }
}
}
