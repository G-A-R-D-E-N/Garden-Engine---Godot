using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests.Items;

public sealed class WorkshopSnappingAndBudgetTests
{
    private const string Bench = "000010:a.esm";
    private const string Recipe = "000050:a.esm";
    private const string Built = "000060:a.esm";
    private const string Steel = "000070:a.esm";

    private static FakeRecordReader Data(RecordBounds? bounds = null)
    {
        var reader = new FakeRecordReader();
        reader.Add(Bench, "KYWD", "WorkshopWorkbenchTypeSettlement");
        reader.Add(Steel, "CMPO", "c_Steel", "Steel");
        var created = reader.Add(Built, "STAT", "GeneratorSmall", "Generator");
        if (bounds is not null) created.Bounds = bounds;
        reader.AddRecipe(Recipe, Built, Bench, [], (Steel, 2));
        return reader;
    }

    [Fact]
    public void StoringTheAimedObjectCountsItOnlyWhenTheSceneStoresIt()
    {
        var reader = Data();
        var items = new PlayerItems();
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var target = new WorkshopTarget("Built:000001", "Generator") { Selectable = true, Storable = true, Scrappable = true };
        var stored = new List<string>();
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks
        {
            Aimed = () => target,
            Store = id => { stored.Add(id); return true; },
        });
        var placed = new List<string>();
        session.Placed += placed.Add;

        session.Follow(new StoreRequested("Built:000001"));

        Assert.Equal(["Built:000001"], stored);
        Assert.Equal(["Built:000001"], placed);
        Assert.Equal(1, session.PlacedCount);
    }

    [Fact]
    public void MovingTheAimedObjectUsesCheckHeldInsteadOfRecipeCheckAndCommitsMove()
    {
        var reader = Data();
        var items = new PlayerItems();
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var target = new WorkshopTarget("Built:000001", "Generator") { Selectable = true, Storable = true, Scrappable = true };
        var picked = new List<string>();
        var checkedHeld = new List<string>();
        var repositioned = new List<string>();
        var moved = new List<string>();
        var heldStatus = PlacementStatus.Blocked;
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Unsupported, _ => true, new WorkshopSessionHooks
        {
            Aimed = () => target,
            Move = id => { picked.Add(id); return true; },
            CheckHeld = id => { checkedHeld.Add(id); return heldStatus; },
            Reposition = id => { repositioned.Add(id); return true; },
        });
        session.Moved += moved.Add;

        session.Follow(new MoveRequested("Built:000001"));

        Assert.Equal(["Built:000001"], picked);
        Assert.Equal(0, session.PlacedCount);
        Assert.Equal(0, session.MovedCount);
        Assert.Equal(WorkshopAim.Holding, session.Aim);
        Assert.Equal(PlacementStatus.Blocked, session.Placement);

        session.Follow(new PlaceRequested());
        Assert.Empty(repositioned);
        Assert.Equal(WorkshopAim.Holding, session.Aim);

        heldStatus = PlacementStatus.Valid;
        session.Follow(new PlaceRequested());

        Assert.Contains("Built:000001", checkedHeld);
        Assert.Equal(["Built:000001"], repositioned);
        Assert.Equal(["Built:000001"], moved);
        Assert.Equal(0, session.PlacedCount);
        Assert.Equal(1, session.MovedCount);
        Assert.Equal(WorkshopAim.TargetObject, session.Aim);
    }

    [Fact]
    public void StoringWhileCarryingAPieceIsRejected()
    {
        var reader = Data();
        var pool = new ComponentPool(reader, new PlayerItems());
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var target = new WorkshopTarget("Built:000001", "Generator") { Selectable = true, Storable = true, Scrappable = true };
        var stored = new List<string>();
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks
        {
            Aimed = () => target,
            Move = _ => true,
            Store = id => { stored.Add(id); return true; },
        });

        session.Follow(new MoveRequested("Built:000001"));
        session.Follow(new StoreRequested("Built:000001"));

        Assert.Empty(stored);
        Assert.Equal(0, session.PlacedCount);
        Assert.Equal(WorkshopAim.Holding, session.Aim);
    }

    [Fact]
    public void CancellingAHeldMoveReleasesItWithoutCounting()
    {
        var reader = Data();
        var items = new PlayerItems();
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var target = new WorkshopTarget("Built:000001", "Generator") { Selectable = true, Storable = true, Scrappable = true };
        var released = new List<string>();
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks
        {
            Aimed = () => target,
            Move = _ => true,
            ReleaseHeld = id => { released.Add(id); return true; },
        });

        session.Follow(new MoveRequested("Built:000001"));
        session.Follow(new CancelRequested());

        Assert.Equal(["Built:000001"], released);
        Assert.Equal(0, session.PlacedCount);
        Assert.Equal(0, session.MovedCount);
        Assert.Equal(WorkshopAim.TargetObject, session.Aim);
    }

    [Fact]
    public void FailedStoreOrMoveDoesNotChangeCountersOrState()
    {
        var reader = Data();
        var items = new PlayerItems();
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        var target = new WorkshopTarget("Built:000001", "Generator") { Selectable = true, Storable = true, Scrappable = true };
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks
        {
            Aimed = () => target,
            Store = _ => false,
            Move = _ => false,
        });

        session.Follow(new StoreRequested("Built:000001"));
        session.Follow(new MoveRequested("Built:000001"));

        Assert.Equal(0, session.PlacedCount);
        Assert.Equal(0, session.MovedCount);
        Assert.Equal(WorkshopAim.TargetObject, session.Aim);
    }

    [Fact]
    public void CatalogBudgetTracksPlacedObjectsInLedgerAndUpdatesOnPlaceAndRemove()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Steel, 10);
        var pool = new ComponentPool(reader, items);
        var ledger = new BuiltObjectLedger();
        var budget = new WorkshopBudget(
            globalValue: _ => 100.0,
            triangleCostOf: id => id == Recipe ? 60.0 : 0.0);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench], new WorkshopCatalogOptions(built: ledger, budget: budget));

        Assert.Equal(100.0, catalog.AmountLimit);
        Assert.Equal(60.0, catalog.AmountOf(Recipe));
        Assert.Equal(0.0, catalog.UsedAmount);
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf(Recipe));

        var placed = ledger.Add("000001:a.esm", Recipe, Built, 1.0, 2.0, 3.0, 0.5);
        Assert.Equal(60.0, catalog.UsedAmount);
        Assert.Equal(WorkshopItemStatus.BudgetFull, catalog.StatusOf(Recipe));

        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true);
        session.Follow(new GhostRequested(Recipe));
        Assert.True(session.BudgetFull);
        Assert.Equal(PlacementStatus.BudgetFull, session.Placement);
        session.Follow(new PlaceRequested());
        Assert.Equal(0, session.PlacedCount);

        Assert.True(ledger.Remove(placed.Token));
        Assert.Equal(0.0, catalog.UsedAmount);
        Assert.Equal(WorkshopItemStatus.Available, catalog.StatusOf(Recipe));
        Assert.False(session.BudgetFull);
    }

    [Fact]
    public void DrawCallsFillTheBudgetWhileTrianglesStillFit()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Steel, 10);
        var pool = new ComponentPool(reader, items);
        var ledger = new BuiltObjectLedger();
        var budget = new WorkshopBudget(
            globalValue: editorId => editorId == RecordWorkshopCatalog.WorkshopMaxDrawsEditorId ? 10.0 : null,
            triangleCostOf: _ => 1.0,
            drawCostOf: _ => 6.0);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench], new WorkshopCatalogOptions(built: ledger, budget: budget));
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true);
        session.Follow(new GhostRequested(Recipe));
        Assert.False(session.BudgetFull);

        ledger.Add("000001:a.esm", Recipe, Built, 1.0, 2.0, 3.0, 0.5);

        Assert.Equal(0.6, catalog.DrawFill(null), 6);
        Assert.Equal(WorkshopItemStatus.BudgetFull, catalog.StatusOf(Recipe));
        Assert.Equal(PlacementStatus.BudgetFull, session.Placement);
    }

    [Fact]
    public void RepairingPaysItsShareOfTheRecipeAndNeedsAMultiplier()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Steel, 10);
        var pool = new ComponentPool(reader, items);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench]);
        Assert.Null(catalog.RepairCost(Built, null));
        var cost = catalog.RepairCost(Built, 0.5)!;
        var repaired = new System.Collections.Generic.List<string>();
        var session = new WorkshopSession(catalog, pool, _ => PlacementStatus.Valid, _ => true, new WorkshopSessionHooks
        {
            Aimed = () => new WorkshopTarget("Built:1", "Chair") { Repairable = true, RepairCost = cost },
            Repair = id => { repaired.Add(id); return true; },
        });
        var before = pool.CountOf(cost[0].Id);

        session.Follow(new RepairRequested("Built:1"));

        Assert.Equal(new[] { "Built:1" }, repaired);
        Assert.Equal(before - cost[0].Needed, pool.CountOf(cost[0].Id));
    }

    [Fact]
    public void BuiltObjectLedgerTryMoveUpdatesCoordinatesAndRejectsNonFiniteOrMissing()
    {
        var ledger = new BuiltObjectLedger();
        var built = ledger.Add("000001:a.esm", Recipe, Built, 1.0, 2.0, 3.0, 0.0);

        Assert.True(ledger.TryMove(built.Token, 10.0, 20.0, 30.0, 1.5));
        var moved = Assert.Single(ledger.All);
        Assert.Equal((10.0, 20.0, 30.0, 1.5), (moved.X, moved.Y, moved.Z, moved.Yaw));

        Assert.False(ledger.TryMove(built.Token, double.NaN, 0.0, 0.0, 0.0));
        Assert.False(ledger.TryMove("Built:999999", 0.0, 0.0, 0.0, 0.0));
    }

    [Fact]
    public void APrePlacedObjectIsStorableOnlyWhileItsCopyCanBePlacedBack()
    {
        var reader = Data();
        var items = new PlayerItems();
        items.Add(Steel, 10);
        var pool = new ComponentPool(reader, items);
        var ledger = new BuiltObjectLedger();
        var budget = new WorkshopBudget(globalValue: _ => 100.0, triangleCostOf: id => id == Recipe ? 60.0 : 0.0);
        var catalog = new RecordWorkshopCatalog(reader, pool, [Bench], new WorkshopCatalogOptions(built: ledger, budget: budget));
        var rules = new WorkshopScrapRules(reader, [Bench], catalog.Places);

        Assert.True(rules.TargetFor("000900:a.esm", Built)!.Storable);

        var placed = ledger.Add("000001:a.esm", Recipe, Built, 1.0, 2.0, 3.0, 0.5);
        Assert.False(rules.TargetFor("000900:a.esm", Built)!.Storable);
        Assert.True(rules.TargetFor(placed.Token, Built, false, true)!.Storable);
    }

    [Fact]
    public void ScrapTargetsAreSelectableAndStorableWhenTheyYieldParts()
    {
        var built = new WorkshopScrapRules(Data(), [Bench]).TargetFor("000900:a.esm", Built)!;

        Assert.True(built.Selectable);
        Assert.True(built.Storable);
    }

    [Fact]
    public void ObndProbeConvertsFo4ZUpToGodotYUpAndRejectsNonFiniteBounds()
    {
        var bounds = new RecordBounds(-70, -140, -35, 70, 0, 35);
        var godot = WorkshopObnd.ToGodot(bounds, 0.5);

        Assert.Equal(-35.0, godot.MinX);
        Assert.Equal(35.0, godot.MaxX);
        Assert.Equal(-17.5, godot.MinY);
        Assert.Equal(17.5, godot.MaxY);
        Assert.Equal(0.0, godot.MinZ);
        Assert.Equal(70.0, godot.MaxZ);
        Assert.Equal(default, WorkshopObnd.ToGodot(new RecordBounds(double.NaN, 0, 0, 1, 1, 1), 0.5));
        Assert.False(WorkshopObnd.InRange(double.NaN, 1.0));
        Assert.True(WorkshopObnd.InRange(0.25, 0.5));
        Assert.False(WorkshopObnd.InRange(0.75, 0.5));
    }

    [Fact]
    public void CatalogPopulatesObndBoundsFromRecordReader()
    {
        var bounds = new RecordBounds(-10, -20, 0, 10, 20, 30);
        var reader = Data(bounds);
        var catalog = new RecordWorkshopCatalog(reader, new ComponentPool(reader, new PlayerItems()), [Bench]);
        var leaves = catalog.Roots.SelectMany(Flatten).ToArray();
        var leaf = Assert.Single(leaves);
        Assert.Equal(bounds, leaf.Item!.Bounds);
    }

    private static IEnumerable<WorkshopNode> Flatten(WorkshopNode node) =>
        node.Item is not null ? [node] : node.Children.SelectMany(Flatten);
}
