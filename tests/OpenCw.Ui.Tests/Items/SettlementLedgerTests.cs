using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SettlementLedgerTests
{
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
