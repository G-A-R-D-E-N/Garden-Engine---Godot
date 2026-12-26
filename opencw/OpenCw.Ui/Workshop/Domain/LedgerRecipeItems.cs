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

    public double? LastDay => _lastDay;

    public void Restore(double? lastDay) =>
        _lastDay = lastDay is { } day && double.IsFinite(day) ? Math.Floor(day) : null;

    public int AdvanceDays(double totalHours)
    {
        if (!double.IsFinite(totalHours)) return 0;
        var day = Math.Floor(totalHours / 24.0);
        var elapsed = _lastDay is { } last && day > last ? (int)Math.Min(int.MaxValue, day - last) : 0;
        _lastDay = day;
        return elapsed;
    }

    public bool Advance(double totalHours) => AdvanceDays(totalHours) > 0;

    public void Reset() => _lastDay = null;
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
            PowerDemandUnknown = power is { Kind: PowerNodeKind.Consumer, Demand: 0 },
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
