namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

public sealed class SettlementDayGate
{
    private double? _lastDay;

    public bool Advance(double totalHours)
    {
        if (!double.IsFinite(totalHours)) return false;
        var day = Math.Floor(totalHours / 24.0);
        var crossed = _lastDay is { } last && day > last;
        _lastDay = day;
        return crossed;
    }

    public void Reset() => _lastDay = null;
}

public static class SettlementDeposit
{
    public const string FoodListEditorId = "WorkshopProduceFood";
    public const string WaterListEditorId = "WorkshopProduceWater";
    public const string ListSignature = "LVLI";

    public static int Net(int production, int population) => Math.Max(0, production - Math.Max(0, population));

    public static IReadOnlyList<InventoryStack> Stacks(
        WorkshopSettlement settlement,
        Func<string, string?> listOf,
        Func<string, int, IReadOnlyList<InventoryStack>?> pick)
    {
        ArgumentNullException.ThrowIfNull(settlement);
        ArgumentNullException.ThrowIfNull(listOf);
        ArgumentNullException.ThrowIfNull(pick);
        int Value(SettlementStat stat) => settlement.Values.TryGetValue(stat, out var value) ? value : 0;
        var people = Value(SettlementStat.People);
        var stacks = new List<InventoryStack>();
        Add(stacks, FoodListEditorId, Net(Value(SettlementStat.Food), people), listOf, pick);
        Add(stacks, WaterListEditorId, Net(Value(SettlementStat.Water), people), listOf, pick);
        return stacks;
    }

    private static void Add(List<InventoryStack> stacks, string editorId, int amount, Func<string, string?> listOf, Func<string, int, IReadOnlyList<InventoryStack>?> pick)
    {
        if (amount <= 0 || listOf(editorId) is not { } list) return;
        if (pick(list, amount) is { } picked) stacks.AddRange(picked.Where(stack => stack.Count > 0));
    }
}

public sealed class LedgerRecipeItems : IReadOnlyDictionary<string, WorkshopItem>
{
    private readonly BuiltObjectLedger _ledger;
    private readonly Func<BuiltObject, WorkshopItem> _build;
    private readonly Dictionary<string, WorkshopItem> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WorkshopItem> _built = new(StringComparer.Ordinal);
    private long _revision = -1;

    public LedgerRecipeItems(BuiltObjectLedger ledger, Func<BuiltObject, WorkshopItem> build)
    {
        _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        _build = build ?? throw new ArgumentNullException(nameof(build));
    }

    public static WorkshopItem ItemOf(IRecordReader reader, BuiltObject built)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(built);
        var facts = RecordWorkshopCatalog.FactsOf(reader, built.Base);
        var power = WorkshopPowerFacts.Of(reader, built.Base);
        var produced = SettlementResourceFacts.Of(reader, built.Base).Produces;
        return new WorkshopItem(built.Recipe, built.Recipe)
        {
            RequiresWorker = facts.RequiresWorker,
            PowerRequired = power.Kind == PowerNodeKind.Consumer ? power.Demand : facts.PowerRequired,
            PowerDemandUnknown = power.Kind == PowerNodeKind.Consumer,
            Produces = produced with { Power = power.Supply > 0 ? power.Supply : produced.Power },
        };
    }

    private Dictionary<string, WorkshopItem> Synced()
    {
        if (_revision == _ledger.Revision) return _items;
        _items.Clear();
        foreach (var built in _ledger.All)
            if (!_items.ContainsKey(built.Recipe)) _items[built.Recipe] = _built.TryGetValue(built.Recipe, out var cached) ? cached : _built[built.Recipe] = _build(built);
        _revision = _ledger.Revision;
        return _items;
    }

    public WorkshopItem this[string key] => Synced()[key];

    public IEnumerable<string> Keys => Synced().Keys;

    public IEnumerable<WorkshopItem> Values => Synced().Values;

    public int Count => Synced().Count;

    public bool ContainsKey(string key) => Synced().ContainsKey(key);

    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out WorkshopItem value) => Synced().TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<string, WorkshopItem>> GetEnumerator() => Synced().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
}
