namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

public sealed record WorkshopSessionHooks
{
    public Func<WorkshopTarget?>? Aimed { get; init; }

    public Func<string, bool>? Scrap { get; init; }

    public Action<string>? Undo { get; init; }

    public Func<WorkshopSettlerCard?>? AimedSettler { get; init; }

    public WorkshopPowerGrid? Power { get; init; }

    public Func<bool>? OutsideBuildArea { get; init; }

    public Func<WorkshopSettlement?>? Settlement { get; init; }

    public Func<string, double?>? BenchValue { get; init; }

    public Func<string, bool>? Repair { get; init; }

    public Func<string, bool>? Store { get; init; }

    public Func<string, bool>? Move { get; init; }

    public Func<string, bool>? Reposition { get; init; }

    public Func<string, bool>? ReleaseHeld { get; init; }

    public Func<string, PlacementStatus>? CheckHeld { get; init; }

    public Action<string, bool>? Track { get; init; }

    public WorkshopSessionResources? Resources { get; init; }

    public WorkshopBuildOptions? Options { get; init; }

    public WorkshopGhostTransform? GhostTransform { get; init; }

    public Func<bool>? UndoLast { get; init; }

    public Func<bool>? RedoLast { get; init; }

    public Func<bool>? PlaceEverywhere { get; init; }

    public Func<bool>? AllowOutsideArea { get; init; }
}

public sealed record WorkshopSessionResources(
    SettlementResourceCalculator? Calculator = null,
    Func<IReadOnlyList<(string ObjectId, string BaseKey)>>? PlacedBases = null,
    Func<IReadOnlyList<string>>? AssignedObjects = null,
    Func<int>? Population = null,
    SettlementHappinessLedger? Happiness = null,
    Func<SettlementSurplus>? SharedSurplus = null);

public sealed class WorkshopSession : IWorkshopWorld
{
    private static readonly IReadOnlyDictionary<Type, Action<WorkshopSession, WorkshopIntent>> IntentHandlers =
        new Dictionary<Type, Action<WorkshopSession, WorkshopIntent>>
        {
            [typeof(GhostRequested)] = (session, intent) => session._ghost = ((GhostRequested)intent).ItemId,
            [typeof(GhostCleared)] = (session, _) => session.ClearGhost(),
            [typeof(CancelRequested)] = (session, _) => session.Cancel(),
            [typeof(PlaceRequested)] = (session, _) => session.PlaceGhost(),
            [typeof(ScrapRequested)] = (session, intent) => session._pool.Reporting(() => session.TryScrap(((ScrapRequested)intent).ObjectId)),
            [typeof(RepairRequested)] = (session, intent) => session._pool.Reporting(() => session.TryRepair(((RepairRequested)intent).ObjectId)),
            [typeof(StoreRequested)] = (session, intent) => session.TryStore(((StoreRequested)intent).ObjectId),
            [typeof(MoveRequested)] = (session, intent) => session.TryMove(((MoveRequested)intent).ObjectId),
            [typeof(WireRequested)] = (session, intent) => session.BeginWire(((WireRequested)intent).ObjectId),
            [typeof(WireTargetRequested)] = (session, intent) => session.CompleteWire(((WireTargetRequested)intent).ObjectId),
            [typeof(SwitchToggled)] = (session, intent) => session.Power.ToggleSwitch(((SwitchToggled)intent).ObjectId),
            [typeof(SwitchSet)] = (session, intent) => session.Power.SetSwitch(((SwitchSet)intent).ObjectId, ((SwitchSet)intent).On),
            [typeof(PowerPulse)] = (session, intent) => session.Power.PulseInput(((PowerPulse)intent).ObjectId),
            [typeof(TrackRequested)] = (session, intent) => session.ApplyTrack((TrackRequested)intent),
        };

    private const string WorkbenchPrefix = "WorkshopWorkbench";

    private readonly IWorkshopCatalog _catalog;
    private readonly ComponentPool _pool;
    private readonly Func<string, PlacementStatus> _check;
    private readonly Func<string, bool> _place;
    private readonly WorkshopSessionHooks _hooks;
    private string? _ghost;
    private string? _wireFrom;
    private string? _heldId;
    private readonly HashSet<string> _tracked = new(StringComparer.Ordinal);

    public WorkshopSession(
        IWorkshopCatalog catalog,
        ComponentPool pool,
        Func<string, PlacementStatus> check,
        Func<string, bool> place,
        WorkshopSessionHooks? hooks = null)
    {
        _catalog = catalog;
        _pool = pool;
        _check = check;
        _place = place;
        _hooks = hooks ?? new WorkshopSessionHooks();
    }

    internal WorkshopPowerGrid Power => _hooks.Power ?? WorkshopPowerGrid.Current;

    public string? WireOrigin => _wireFrom;

    public WireResult? LastWire { get; private set; }

    private int? _baselineHappiness;
    private bool _baselineFromLedger;
    private WorkshopSettlement? _cachedSettlement;
    private string? _cachedSettlementKey;

    public int PlacedCount { get; private set; }

    public int MovedCount { get; private set; }

    public int ScrappedCount { get; private set; }

    public event Action<string>? Placed;

    public event Action<IReadOnlyList<WorkshopMaterial>>? Paid;

    public event Action<string>? Moved;

    public event Action<string>? Scrapped;

    public event Action<string, bool>? Tracked;

    public IReadOnlySet<string> TrackedItems => _tracked;

    public WorkshopAim Aim => _ghost is not null ? WorkshopAim.Ghost
        : _heldId is not null ? WorkshopAim.Holding
        : _wireFrom is not null ? WorkshopAim.WireHeld
        : Target is not null ? WorkshopAim.TargetObject
        : Settler is not null ? WorkshopAim.TargetSettler : WorkshopAim.Browsing;

    public PlacementStatus Placement
    {
        get
        {
            var raw = _heldId is { } held ? (_hooks.CheckHeld ?? _check)(held)
                : _ghost is { } id ? (BudgetFull ? PlacementStatus.BudgetFull : _check(id))
                : PlacementStatus.Valid;
            var resolved = PlaceEverywherePolicy.ResolvePlacement(
                raw,
                _hooks.PlaceEverywhere?.Invoke() == true || _hooks.Options?.PlaceInRed == true,
                _hooks.AllowOutsideArea?.Invoke() == true || _hooks.Options?.AllowOutsideArea == true);
            return WorkshopPlacementPolicy.Effective(resolved, _hooks.Options);
        }
    }

    public WorkshopBuildOptions? Options => _hooks.Options;

    public WorkshopGhostTransform? GhostTransform => _hooks.GhostTransform;

    public bool TryUndoLast()
    {
        if (_hooks.UndoLast is null || !_hooks.UndoLast()) return false;
        if (PlacedCount > 0) PlacedCount--;
        Placed?.Invoke(string.Empty);
        return true;
    }

    public bool TryRedoLast()
    {
        if (_hooks.RedoLast is null || !_hooks.RedoLast()) return false;
        PlacedCount++;
        Placed?.Invoke(string.Empty);
        return true;
    }

    public bool TryClone(string recipeId)
    {
        if (Flatten(_catalog.Roots).All(entry => entry.Id != recipeId)) return false;
        if (WorkshopPlacementPolicy.EffectiveItemStatus(_catalog.StatusOf(recipeId), _hooks.Options) != WorkshopItemStatus.Available)
            return false;
        ReleaseHeld();
        _ghost = recipeId;
        return true;
    }

    public WorkshopTarget? Target =>
        _hooks.Aimed?.Invoke() is var target && target is { Repairable: true, RepairBlocked: false }
            ? target with { RepairAffordable = _catalog.FreeBuild || _pool.CanConsume(target.RepairCost) }
            : target;

    public event Action<string>? Repaired;

    private void TryRepair(string objectId)
    {
        if (Target is not { RepairAffordable: true } target || target.Id != objectId || _hooks.Repair is not { } repair) return;
        IReadOnlyList<WorkshopMaterial> cost = _catalog.FreeBuild ? [] : target.RepairCost;
        if (!_pool.Consume(cost)) return;
        if (repair(objectId)) Repaired?.Invoke(objectId);
        else _pool.Credit(cost);
    }

    public WorkshopSettlerCard? Settler => _hooks.AimedSettler?.Invoke();

    public bool OutsideBuildArea => _hooks.OutsideBuildArea?.Invoke() ?? false;

    public WorkshopSettlement? Settlement
    {
        get
        {
            if (OutsideBuildArea) return null;
            var extra = MergeSettlement(_hooks.Settlement?.Invoke(), ComputeSettlement());
            if (_hooks.BenchValue is { } benchValue)
            {
                var shared = _hooks.Resources?.SharedSurplus?.Invoke();
                extra = WorkshopBenchRatings.Over(
                    extra,
                    benchValue,
                    shared is null ? 0 : (int)Math.Floor(Math.Max(0, shared.Food)),
                    shared is null ? 0 : (int)Math.Floor(Math.Max(0, shared.Water)));
            }
            if (Power.Nodes.Count == 0) return extra;
            if (_hooks.Aimed is null && _hooks.AimedSettler is null && _ghost is null) return extra;
            return PowerReadout(Power.Snapshot, extra);
        }
    }

    private static WorkshopSettlement? MergeSettlement(WorkshopSettlement? live, WorkshopSettlement? computed)
    {
        if (computed is null) return live;
        if (live is null) return computed;
        var values = new Dictionary<SettlementStat, int>(live.Values);
        foreach (var pair in computed.Values)
            if (pair.Key != SettlementStat.Defense || !live.Values.ContainsKey(SettlementStat.Defense)) values[pair.Key] = pair.Value;
        var alerts = new HashSet<SettlementStat>(live.Alerts);
        alerts.UnionWith(computed.Alerts);
        return computed with { Values = values, Alerts = alerts, BuildSize = live.BuildSize != 0 ? live.BuildSize : computed.BuildSize };
    }

    private static WorkshopSettlement PowerReadout(PowerSnapshot snapshot, WorkshopSettlement? extra = null)
    {
        var supply = WorkshopPowerGrid.Total(snapshot.Subnets.Where(s => s.Live).Select(s => s.Supply));
        var demand = WorkshopPowerGrid.Total(snapshot.Subnets.Where(s => s.Live).Select(s => s.Demand));
        var net = supply - demand;
        var values = extra is null ? new Dictionary<SettlementStat, int>() : new Dictionary<SettlementStat, int>(extra.Values);
        values[SettlementStat.Power] = net;
        var alerts = extra is null ? new HashSet<SettlementStat>() : new HashSet<SettlementStat>(extra.Alerts);
        if (snapshot.Subnets.Any(s => s.Overloaded)) alerts.Add(SettlementStat.Power);
        if (extra is not null && net < 0) alerts.Add(SettlementStat.Power);
        return new WorkshopSettlement
        {
            Values = values,
            Alerts = alerts,
            HappinessTrend = extra?.HappinessTrend ?? 0,
            BuildSize = extra?.BuildSize ?? 0,
            ReadoutVisible = extra?.ReadoutVisible ?? true,
        };
    }

    public bool BudgetFull => !_catalog.FreeBuild && _hooks.Options?.UnlimitedBuildLimit != true
        && (_catalog.AmountLimit > 0 && (_catalog.UsedAmount >= _catalog.AmountLimit
                || (_ghost is { } id && _catalog.UsedAmount + _catalog.AmountOf(id) > _catalog.AmountLimit))
            || _catalog.DrawFill(null) >= 1 || (_ghost is { } ghost && _catalog.DrawFill(ghost) > 1));

    private WorkshopSettlement? ComputeSettlement()
    {
        var resources = _hooks.Resources;
        if (resources?.Calculator is not { } calculator || resources.PlacedBases is null) return null;
        var ledger = resources.Happiness ?? SettlementHappinessLedger.Current;
        SyncBaseline(ledger);
        var key = SettlementKey(resources, ledger, Power.WirelessFed());
        if (_cachedSettlement is not null && string.Equals(_cachedSettlementKey, key, StringComparison.Ordinal))
            return _cachedSettlement;
        var settlement = AdoptBaseline(calculator, resources, ledger, calculator.Compute(Request(resources)));
        _cachedSettlement = settlement;
        _cachedSettlementKey = SettlementKey(resources, ledger, Power.WirelessFed());
        return settlement;
    }

    private SettlementComputeRequest Request(WorkshopSessionResources resources)
    {
        var shared = resources.SharedSurplus?.Invoke();
        return new(resources.PlacedBases!() ?? [],
            resources.AssignedObjects?.Invoke() ?? [],
            resources.Population?.Invoke() ?? 0,
            _baselineHappiness ?? 0, _baselineHappiness is not null, 0.0, Power.WirelessFed(),
            shared is null ? 0 : (int)Math.Floor(Math.Max(0, shared.Food)),
            shared is null ? 0 : (int)Math.Floor(Math.Max(0, shared.Water)));
    }

    private static string SettlementKey(WorkshopSessionResources resources, SettlementHappinessLedger ledger, IReadOnlySet<string> wirelessFed)
    {
        var key = new StringBuilder();
        foreach (var (objectId, baseKey) in resources.PlacedBases!() ?? [])
            key.Append(objectId).Append(':').Append(baseKey).Append('|');
        var assigned = resources.AssignedObjects?.Invoke();
        if (assigned is not null)
            foreach (var objectId in assigned) key.Append(objectId).Append('|');
        foreach (var objectId in wirelessFed) key.Append('~').Append(objectId);
        var shared = resources.SharedSurplus?.Invoke();
        return key.Append('#').Append(assigned?.Count ?? 0)
            .Append('#').Append(resources.Population?.Invoke() ?? 0)
            .Append('#').Append(shared is null ? 0 : (int)Math.Floor(Math.Max(0, shared.Food)))
            .Append('#').Append(shared is null ? 0 : (int)Math.Floor(Math.Max(0, shared.Water)))
            .Append('#').Append(ledger.Revision).ToString();
    }

    private void SyncBaseline(SettlementHappinessLedger ledger)
    {
        if (_baselineHappiness is not null)
        {
            if (!_baselineFromLedger || ledger.HasValue) return;
            _baselineHappiness = null;
            _baselineFromLedger = false;
            return;
        }
        if (!ledger.HasValue) return;
        _baselineHappiness = ledger.Value;
        _baselineFromLedger = true;
    }

    private WorkshopSettlement AdoptBaseline(
        SettlementResourceCalculator calculator,
        WorkshopSessionResources resources,
        SettlementHappinessLedger ledger,
        WorkshopSettlement settlement)
    {
        if (_baselineHappiness is null && settlement.Values.TryGetValue(SettlementStat.Happiness, out var value))
        {
            _baselineHappiness = value;
            ledger.Record(value);
            return settlement;
        }
        if (!_baselineFromLedger || !ledger.HasValue || ledger.Value == _baselineHappiness) return settlement;
        _baselineHappiness = ledger.Value;
        return calculator.Compute(Request(resources));
    }

    public static bool IsWorkshopBench(IRecordReader reader, string baseKey) =>
        reader.Signature(baseKey) == "CONT" && reader.EditorId(baseKey)?.StartsWith(WorkbenchPrefix, StringComparison.Ordinal) == true;

    public void Follow(WorkshopIntent intent)
    {
        if (intent is not null && IntentHandlers.TryGetValue(intent.GetType(), out var handler)) handler(this, intent);
    }

    private void ClearGhost()
    {
        _ghost = null;
        ReleaseHeld();
    }

    private void Cancel()
    {
        ClearGhost();
        _wireFrom = null;
        LastWire = null;
    }

    private void ReleaseHeld()
    {
        if (_heldId is not { } held) return;
        _heldId = null;
        _hooks.ReleaseHeld?.Invoke(held);
    }

    private void BeginWire(string objectId)
    {
        if (Power.HasNode(objectId))
        {
            _wireFrom = objectId;
            LastWire = null;
        }
        else
        {
            _wireFrom = null;
            LastWire = new WireResult(false, PlacementStatus.Blocked);
        }
    }

    private void CompleteWire(string objectId)
    {
        if (_wireFrom is not { } from || from == objectId)
        {
            LastWire = new WireResult(false, PlacementStatus.WireDuplicate);
            return;
        }
        LastWire = Power.Connect(from, objectId);
        if (LastWire.Connected) _wireFrom = null;
    }

    private void ApplyTrack(TrackRequested intent)
    {
        if (string.IsNullOrWhiteSpace(intent.ItemId)) return;
        if (intent.Tracked) _tracked.Add(intent.ItemId);
        else _tracked.Remove(intent.ItemId);
        _hooks.Track?.Invoke(intent.ItemId, intent.Tracked);
        Tracked?.Invoke(intent.ItemId, intent.Tracked);
    }

    private void PlaceGhost()
    {
        if (_heldId is { } held)
        {
            CommitHeld(held);
            return;
        }
        if (_ghost is { } id && Placement == PlacementStatus.Valid && !BudgetFull) _pool.Reporting(() => TryPlace(id));
    }

    private void CommitHeld(string heldId)
    {
        if (Placement != PlacementStatus.Valid || _hooks.Reposition?.Invoke(heldId) != true) return;
        _heldId = null;
        MovedCount++;
        Moved?.Invoke(heldId);
    }

    private void TryStore(string targetId)
    {
        if (_heldId is not null || _hooks.Store is null || Target is not { Storable: true } target || target.Id != targetId) return;
        if (!_hooks.Store(targetId)) return;
        _ghost = null;
        PlacedCount++;
        Placed?.Invoke(targetId);
    }

    private void TryMove(string targetId)
    {
        if (_heldId is not null || _hooks.Move is null || Target is not { Selectable: true } target || target.Id != targetId) return;
        if (!_hooks.Move(targetId)) return;
        _heldId = targetId;
    }

    private void TryPlace(string id)
    {
        if (WorkshopPlacementPolicy.EffectiveItemStatus(_catalog.StatusOf(id), _hooks.Options) != WorkshopItemStatus.Available
            || Flatten(_catalog.Roots).FirstOrDefault(entry => entry.Id == id) is not { } item) return;
        var checkpoint = _pool.Checkpoint();
        var putBack = _catalog.TakeStored(id);
        var restore = putBack ?? checkpoint;
        var placed = false;
        var free = _catalog.FreeBuild || _hooks.Options?.FreeBuild == true;
        try
        {
            if (putBack is null && !free && !_pool.Consume(item.Materials)) return;
            if (!_place(id))
            {
                restore();
                return;
            }
            placed = true;
            PlacedCount++;
            Placed?.Invoke(id);
        }
        catch
        {
            restore();
            if (placed)
            {
                PlacedCount--;
                try { _hooks.Undo?.Invoke(id); }
                catch (Exception undoError) { Trace.WriteLine($"Workshop undo failed for {id}: {undoError.Message}"); }
            }
            throw;
        }
        if (putBack is null && !_catalog.FreeBuild) Paid?.Invoke(item.Materials);
    }

    private void TryScrap(string targetId)
    {
        if (_hooks.Scrap is null || Target is not { Scrappable: true, ScrapBlocked: false } target || target.Id != targetId) return;
        if (_pool.PlanCredit(target.Yield) is not { } rewards) return;
        var restore = _pool.Checkpoint();
        bool removed;
        try
        {
            _pool.Pay(rewards);
            removed = _hooks.Scrap(targetId);
        }
        catch
        {
            restore();
            throw;
        }
        if (!removed)
        {
            restore();
            return;
        }
        if (_heldId == targetId) _heldId = null;
        ScrappedCount++;
        Scrapped?.Invoke(targetId);
    }

    private static IEnumerable<WorkshopItem> Flatten(IEnumerable<WorkshopNode> nodes) =>
        nodes.SelectMany(node => node.Item is { } item ? new[] { item } : Flatten(node.Children));
}
}
