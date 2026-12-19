using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SettlementDailySimTests
{
    private static WorkshopSettlement Settlement(int people, int food, int water) => new()
    {
        Values = new Dictionary<SettlementStat, int>
        {
            [SettlementStat.People] = people,
            [SettlementStat.Food] = food,
            [SettlementStat.Water] = water,
        },
    };

    [Fact]
    public void DayGateSeedsOnFirstObservationAndFiresOncePerDayChange()
    {
        var gate = new SettlementDayGate();
        Assert.False(gate.Advance(100.0));
        Assert.False(gate.Advance(101.0));
        Assert.True(gate.Advance(24.0 * 5 + 1));
        Assert.False(gate.Advance(24.0 * 5 + 2));
    }

    [Fact]
    public void DayGateFiresOnceAfterMultiDayWaitAndIgnoresBackwardsOrBadClock()
    {
        var gate = new SettlementDayGate();
        gate.Advance(10.0);
        Assert.True(gate.Advance(10.0 + 24.0 * 7));
        Assert.False(gate.Advance(10.0));
        Assert.False(gate.Advance(double.NaN));
        Assert.True(gate.Advance(10.0 + 24.0));
        gate.Reset();
        Assert.False(gate.Advance(500.0));
    }

    [Fact]
    public void NetSurplusFeedsPopulationFirstAndNeverGoesNegative()
    {
        Assert.Equal(3, SettlementDeposit.Net(5, 2));
        Assert.Equal(0, SettlementDeposit.Net(2, 5));
        Assert.Equal(4, SettlementDeposit.Net(4, -3));
    }

    [Fact]
    public void StacksPickEachListForItsNetSurplusOnly()
    {
        var picks = new List<(string List, int Count)>();
        var stacks = SettlementDeposit.Stacks(
            Settlement(people: 2, food: 5, water: 3),
            editorId => "list:" + editorId,
            (list, count) =>
            {
                picks.Add((list, count));
                return new[] { new InventoryStack("item:" + list, count) };
            });
        Assert.Equal(new[] { ("list:" + SettlementDeposit.FoodListEditorId, 3), ("list:" + SettlementDeposit.WaterListEditorId, 1) }, picks);
        Assert.Equal(new[] { 3, 1 }, stacks.Select(stack => stack.Count));
    }

    [Fact]
    public void StacksSkipListsThatAreMissingOrHaveNoSurplus()
    {
        var picks = 0;
        IReadOnlyList<InventoryStack>? Pick(string list, int count)
        {
            picks++;
            return new[] { new InventoryStack(list, count), new InventoryStack(list + "-none", 0) };
        }
        var onlyFood = SettlementDeposit.Stacks(Settlement(1, 4, 9), id => id == SettlementDeposit.FoodListEditorId ? "food" : null, Pick);
        Assert.Equal(new[] { new InventoryStack("food", 3) }, onlyFood);
        Assert.Empty(SettlementDeposit.Stacks(Settlement(5, 5, 5), id => "list", Pick));
        Assert.Equal(1, picks);
    }

    [Fact]
    public void LedgerRecipeItemsRebuildOnlyWhenTheLedgerRevisionChanges()
    {
        var ledger = new BuiltObjectLedger();
        var builds = 0;
        var items = new LedgerRecipeItems(ledger, built =>
        {
            builds++;
            return new WorkshopItem(built.Recipe, built.Recipe) { PowerRequired = 4 };
        });
        Assert.False(items.ContainsKey("r1"));
        ledger.Add("cell", "r1", "base:a.esm", 0, 0, 0, 0);
        ledger.Add("cell", "r1", "base:a.esm", 1, 0, 0, 0);
        Assert.True(items.TryGetValue("r1", out var item));
        Assert.Equal(4, item.PowerRequired);
        Assert.Equal(1, items.Count);
        Assert.Equal(1, builds);
        var second = ledger.Add("cell", "r2", "base:b.esm", 0, 0, 0, 0);
        Assert.Equal(2, items.Count);
        Assert.Equal(2, builds);
        ledger.Remove(second.Token);
        Assert.False(items.ContainsKey("r2"));
        ledger.Add("cell", "r2", "base:b.esm", 5, 0, 0, 0);
        Assert.True(items.ContainsKey("r2"));
        Assert.Equal(2, builds);
    }

    [Fact]
    public void ScopedLedgerStatesIgnoreObjectsOutsideTheSettlement()
    {
        var reader = new FakeRecordReader();
        reader.Add("turret:a.esm", "STAT", "Turret01");
        var ledger = new BuiltObjectLedger();
        var inside = ledger.Add("cell", "recipe-turret", "turret:a.esm", 0, 0, 0, 0);
        ledger.Add("cell", "recipe-turret", "turret:a.esm", 900, 0, 0, 0);
        var items = new Dictionary<string, WorkshopItem>
        {
            ["recipe-turret"] = new("recipe-turret", "Turret") { PowerRequired = 2, Produces = new WorkshopOutput(Safety: 3) },
        };
        var all = WorkshopDefenseRecords.StatesOf(reader, ledger, items, new SettlerAssignments());
        var scoped = WorkshopDefenseRecords.StatesOf(reader, ledger, items, new SettlerAssignments(), built => built.Token == inside.Token);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, state => state.Id == inside.Token);
        Assert.Single(scoped);
        Assert.Equal(new[] { inside.Token }, scoped.Select(state => state.Id));
    }
}
