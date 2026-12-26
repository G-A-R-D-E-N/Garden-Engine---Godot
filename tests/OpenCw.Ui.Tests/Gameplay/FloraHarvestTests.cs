using System.Text;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class FloraHarvestTests
{
    private const string Plant = "000001:Test.esp";
    private const string PlantRef = "000002:Test.esp";
    private const string Food = "000003:Test.esp";
    private const string Cry = "000004:Test.esp";
    private const string List = "000005:Test.esp";
    private const string Cell = "000006:Test.esp";

    private static FakeRecordReader Reader(string signature = "FLOR", string ingredient = Food)
    {
        var reader = new FakeRecordReader();
        var plant = reader.Add(Plant, signature);
        plant.Links["PFIG"] = [ingredient];
        plant.Links["SNAM"] = [Cry];
        plant.Scalars["FLOR\\ActivateText"] = "Pick";
        reader.Add(Food, "ALCH");
        reader.Add(List, "LVLI");
        return reader;
    }

    private static ActivationTarget Target(string? owner = null, string refKey = PlantRef) =>
        new(refKey, Plant, "Flora", new HashSet<string> { "flora" }, Owner: owner);

    private static FloraHarvestHandler Handler(
        FakeRecordReader reader, HarvestedPlants harvested, PlayerItems items, CrimeLedger? crimes = null, ILeveledSpawnService? leveled = null) =>
        new(harvested, items, target => FloraProduce.Read(reader, target.BaseKey),
            (target, ingredient) => FloraHarvestHandler.Roll(reader, 1, leveled, null, ingredient, target.RefKey),
            _ => false, crimes)
        { CellOf = _ => Cell };

    [Fact]
    public void ProduceComesFromTheFloraOrTreeRecord()
    {
        Assert.Equal(new FloraProduce(Food, Cry, "Pick"), FloraProduce.Read(Reader(), Plant));
        Assert.Equal(new FloraProduce(Food, Cry), FloraProduce.Read(Reader("TREE"), Plant));
        Assert.Null(FloraProduce.Read(Reader("STAT"), Plant));
        Assert.Null(FloraProduce.Read(Reader(ingredient: "00000F:Test.esp"), Plant));
    }

    [Fact]
    public void APlantGivesItsProduceOnceUntilItsCellRegrows()
    {
        var harvested = new HarvestedPlants();
        var items = new PlayerItems();
        var handler = Handler(Reader(), harvested, items);
        Assert.True(handler.HandlesTarget(Target()));
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target()).Status);
        Assert.Equal(ActivationStatus.Handled, handler.ActivateTarget(Target()).Status);
        Assert.Equal(1, items.CountOf(Food));

        harvested.Regrow("000007:Test.esp");
        Assert.True(harvested.Has(PlantRef));
        harvested.Regrow(Cell);
        Assert.False(harvested.Has(PlantRef));
        handler.ActivateTarget(Target());
        Assert.Equal(2, items.CountOf(Food));
    }

    [Fact]
    public void LeveledProduceIsRolledThroughTheLeveledLists()
    {
        var items = new PlayerItems();
        Handler(Reader(ingredient: List), new HarvestedPlants(), items, leveled: new TwoFood()).ActivateTarget(Target());
        Assert.Equal(2, items.CountOf(Food));
        Assert.Equal(0, items.CountOf(List));
    }

    [Fact]
    public void HarvestingAnOwnedPlantIsTheft()
    {
        var crimes = new CrimeLedger();
        Handler(Reader(), new HarvestedPlants(), new PlayerItems(), crimes).ActivateTarget(Target("000008:Test.esp"));
        var crime = Assert.Single(crimes.Events);
        Assert.Equal((CrimeKind.Theft, Food, PlantRef), (crime.Kind, crime.Item, crime.Ref));
    }

    [Fact]
    public void ThingsWithoutProduceAreLeftToOtherHandlers()
    {
        var handler = Handler(Reader("STAT"), new HarvestedPlants(), new PlayerItems());
        Assert.False(handler.HandlesTarget(Target()));
        Assert.Equal(ActivationStatus.Unhandled, handler.ActivateTarget(Target()).Status);
    }

    [Fact]
    public void HarvestedPlantsSurviveASaveAndOldSavesLoadEmpty()
    {
        var harvested = new HarvestedPlants();
        harvested.Mark(PlantRef, Cell);
        var loaded = new HarvestedPlants();
        loaded.Apply(harvested.Sections());
        Assert.True(loaded.Has(PlantRef));
        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
        Assert.Throws<FormatException>(() => loaded.Apply(new Dictionary<string, byte[]> { [HarvestedPlants.SectionName] = Encoding.UTF8.GetBytes("[1]") }));
    }

    [Fact]
    public void TheHarvestHandlerIsAskedBeforeTheOrdinaryOnes()
    {
        var other = new DelegateActivationHandler(_ => false, _ => new(ActivationStatus.Unhandled));
        var flora = Handler(Reader(), new HarvestedPlants(), new PlayerItems());
        var handlers = new ActivationHandlers(other, other, other, other, other, other, other, other, other, other) { Flora = flora };
        Assert.Same(flora, handlers.InOrder()[0]);
        Assert.Equal(11, handlers.InOrder().Count);
    }

    [Fact]
    public void PlantsOfferAHarvestPrompt()
    {
        Assert.True(ActivationPrompt.Offers(Array.Empty<string>(), "Flora"));
        Assert.False(ActivationPrompt.Offers(Array.Empty<string>(), "Tree"));
        Assert.True(ActivationPrompt.Offers(new[] { "flora" }, "Tree"));
        Assert.Equal("Harvest", Prompt("flora", new("Flora"))!.Value.Verb);
        Assert.Equal("Pick", Prompt("flora", new("Tree", ActivateText: "Pick"))!.Value.Verb);
        Assert.Equal("Steal", Prompt("flora", new("Flora", Stolen: true))!.Value.Verb);
    }

    [Fact]
    public void OwnedContainersSayStealAndEmptyOnesSayEmpty()
    {
        var owned = Prompt("containers", new("Container", Stolen: true, StealText: "Nick"))!.Value;
        Assert.Equal(("Crate", "Nick", "steal"), (owned.Target, owned.Verb, owned.Icon));
        Assert.Equal("Crate (Bare)", Prompt("containers", new("Container", Empty: true, EmptyText: "Bare"))!.Value.Target);
        Assert.Equal("Crate", Prompt("containers", new("Container"))!.Value.Target);
        Assert.Equal("Crate", Prompt("containers", new("Container", Lock: PromptLock.Pickable, Empty: true))!.Value.Target);
    }

    private static ActivationPromptText? Prompt(string group, ActivationPromptContext context) =>
        ActivationPrompt.For(new[] { group }, "Crate", "node", FurnitureUse.None, context);

    private sealed class TwoFood : ILeveledSpawnService
    {
        public IReadOnlyList<LeveledSpawnEntry> ResolveItems(string listKey, int count, ulong seed, int playerLevel, string? placedRefKey, double gameHours) =>
            [new LeveledSpawnEntry(Food, 2)];

        public string? ResolveActor(string listKey, int playerLevel, ulong seed, string? placedRefKey, double gameHours) => null;

        public int LevelForPlaced(string? placedRefKey, int playerLevel, double gameHours) => playerLevel;

        public bool CellAttached(string cellKey, int playerLevel, double gameHours) => false;

        public bool CellDetached(string cellKey, double gameHours, bool cleared) => false;
    }
}
