using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Radicle.Interop;
using Xunit;
using RadicleConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCw.Ui.Tests
{

public class WorkshopPlaceConditionTests
{
    const string Bench = "000010:a.esm";
    const string Built = "000040:a.esm";
    const string Recipe = "000050:a.esm";
    const string Cell = "000060:a.esm";
    const string Location = "000070:a.esm";
    const string Keyword = "000080:a.esm";
    const string Perk = "000090:a.esm";
    const byte Or = 0x01;
    const byte MoreThan = 0x40;
    const byte LessThan = 0x80;
    const byte AtLeast = 0x60;

    static RecordCondition Row(string function, string? param, float value, byte flags = 0) =>
        new(new RadicleCondition(flags, BitConverter.SingleToUInt32Bits(value), RadicleConditionFunctions.Id(function)!.Value, 0, 0, 0, 0, 0, 0, null, null),
            null, param is null ? null : FakeRecordReader.Key(param), null, null);

    static RecordWorkshopCatalog Catalog(RecordCondition row, Func<WorkshopPlace?> place, BuiltObjectLedger ledger, Func<string?>? placeKey = null) =>
        Catalog([row], place, ledger, placeKey);

    static RecordWorkshopCatalog Catalog(RecordCondition[] rows, Func<WorkshopPlace?> place, BuiltObjectLedger ledger, Func<string?>? placeKey = null)
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Built, "STAT", "Turret", "Turret");
        reader.Add(Location, "LCTN", "Home").Links["KWDA"] = [Keyword];
        var recipe = reader.AddRecipe(Recipe, Built, Bench, []);
        recipe.Recipe = recipe.Recipe! with { Conditions = rows };
        var items = new PlayerItems();
        return new RecordWorkshopCatalog(reader, new ComponentPool(reader, items), [Bench],
            new WorkshopCatalogOptions(facts: new PlayerRecipeFacts(items), built: ledger, place: place, placeKey: placeKey));
    }

    static bool Lists(IReadOnlyList<WorkshopNode> nodes) =>
        nodes.Any(node => node.Item?.Id == Recipe || Lists(node.Children));

    static WorkshopPlace At(string? cell = null, string? location = null, bool? interior = null, params string[] built) =>
        new(cell, location, interior, built);

    [Theory]
    [InlineData(Cell, true)]
    [InlineData("000061:a.esm", false)]
    [InlineData(null, false)]
    public void A_cell_row_lists_the_recipe_only_in_that_cell(string? cell, bool listed)
    {
        var catalog = Catalog(Row("GetInCell", Cell, 1f), () => At(cell), new BuiltObjectLedger());
        Assert.Equal(listed, Lists(catalog.Roots));
    }

    [Theory]
    [InlineData(Location, true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_location_keyword_row_reads_the_current_location(string? location, bool listed)
    {
        var catalog = Catalog(Row("LocationHasKeyword", Keyword, 1f), () => At(location: location), new BuiltObjectLedger());
        Assert.Equal(listed, Lists(catalog.Roots));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void A_count_requirement_above_one_is_read_from_the_built_objects(int standing, bool listed)
    {
        var catalog = Catalog(Row("GetWorkshopObjectCount", Built, 3f, AtLeast),
            () => At(built: Enumerable.Repeat(Built, standing).ToArray()), new BuiltObjectLedger());
        Assert.Equal(listed, Lists(catalog.Roots));
    }

    [Fact]
    public void A_cell_change_is_read_again_without_a_ledger_change()
    {
        var cell = Cell;
        var catalog = Catalog(Row("GetInCell", Cell, 1f), () => At(cell), new BuiltObjectLedger(), () => cell);
        Assert.True(Lists(catalog.Roots));
        cell = "000061:a.esm";
        Assert.False(Lists(catalog.Roots));
        Assert.Equal(WorkshopItemStatus.LackingMaterials, catalog.StatusOf(Recipe));
    }

    [Fact]
    public void An_unread_place_is_read_again()
    {
        WorkshopPlace? place = null;
        var catalog = Catalog(Row("GetInCell", Cell, 1f), () => place, new BuiltObjectLedger(), () => Cell);
        Assert.False(Lists(catalog.Roots));
        place = At(Cell);
        Assert.True(Lists(catalog.Roots));
    }

    [Theory]
    [InlineData(Cell, false)]
    [InlineData("000061:a.esm", true)]
    public void A_place_or_perk_recipe_needs_the_perk_only_outside_that_place(string cell, bool needsPerk)
    {
        var catalog = Catalog([Row("GetInCell", Cell, 1f, Or), Row("HasPerk", Perk, 1f)], () => At(cell), new BuiltObjectLedger());
        Assert.True(Lists(catalog.Roots));
        Assert.Equal(needsPerk, catalog.StatusOf(Recipe) == WorkshopItemStatus.PerkRequired);
    }

    [Fact]
    public void A_huge_compared_value_is_still_satisfiable_before_the_place_is_read()
    {
        var facts = new PlayerRecipeFacts(new PlayerItems());
        RecordCondition[] rows = [Row("GetWorkshopObjectCount", Built, 33554432f, MoreThan)];
        Assert.True(RecipeConditionGate.Passes(rows, facts, WorkshopPlaceConditions.Assumed(facts)));
    }

    [Fact]
    public void A_build_limit_hides_the_recipe_once_the_ledger_holds_that_many()
    {
        var ledger = new BuiltObjectLedger();
        var catalog = Catalog(Row("GetWorkshopObjectCount", Built, 1f, LessThan),
            () => At(built: ledger.All.Select(built => built.Base).ToArray()), ledger);
        Assert.True(Lists(catalog.Roots));
        ledger.Add(Cell, Recipe, Built, 0, 0, 0, 0);
        Assert.False(Lists(catalog.Roots));
        Assert.Equal(0, catalog.BuildableCount(Recipe));
    }
}
}
