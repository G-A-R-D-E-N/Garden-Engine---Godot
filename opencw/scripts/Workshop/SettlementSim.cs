using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal sealed class SettlementSim
{
    private const string BenchKeyMeta = "fo4_form_key";
    private static readonly Dictionary<string, SettlementSim> Active = new(StringComparer.Ordinal);

    private static readonly HashSet<string> MissingLists = new(StringComparer.Ordinal);

    private readonly string _id;
    private readonly IRecordReader _records;
    private HashSet<string> _scope = new(StringComparer.Ordinal);
    private long _scopeRevision = -1;
    private readonly Queue<int> _owedDays = new();

    private SettlementSim(string id, Node3D bench, IRecordReader records)
    {
        _id = id;
        _records = records;
        Bench = bench;
        var items = new LedgerRecipeItems(BuiltObjectLedger.Current, built => LedgerRecipeItems.ItemOf(records, built));
        Defense = new WorkshopDefenseRuntime(records, items) { InScope = InScope };
    }

    public Node3D Bench { get; private set; }

    public WorkshopDefenseRuntime Defense { get; }

    public Func<Vector3, bool>? KnownArea { get; private set; }

    public Func<Vector3, bool> Area => KnownArea ?? (static _ => false);

    public static SettlementSim For(Node3D bench, string id, IRecordReader records)
    {
        if (!Active.TryGetValue(id, out var sim) || !ReferenceEquals(sim._records, records))
            Active[id] = sim = new SettlementSim(id, bench, records);
        if (!GodotObject.IsInstanceValid(sim.Bench) || KeyOf(bench) == id) sim.Bench = bench;
        sim.ReadArea();
        return sim;
    }

    private void ReadArea()
    {
        _scopeRevision = -1;
        if (WorkshopBenches.AreaOrNull(Bench) is not { } area) return;
        if (KnownArea is null) Defense.Invalidate();
        KnownArea = area;
    }

    public void Tick()
    {
        if (!GodotObject.IsInstanceValid(Bench) || !Bench.IsInsideTree()) return;
        Defense.Tick(Bench, Area);
        DepositOwed();
    }

    public int DepositDaily(int day)
    {
        _owedDays.Enqueue(day);
        if (KnownArea is null && GodotObject.IsInstanceValid(Bench) && Bench.IsInsideTree()) ReadArea();
        return DepositOwed();
    }

    // Constraint: a day is deposited only once the build area is known, so producers outside the bench cell are not dropped.
    private int DepositOwed()
    {
        var added = 0;
        while (KnownArea is not null && GodotObject.IsInstanceValid(Bench) && Bench.IsInsideTree() && _owedDays.TryDequeue(out var day))
            added += Deposit(day);
        return added;
    }

    private int Deposit(int day)
    {
        var people = Defense.Strip(Bench, Area).Values.GetValueOrDefault(SettlementStat.People);
        var request = new SettlementComputeRequest(WorkshopInteraction.PlacedIn(Bench, KnownArea, _records), SettlerAssignments.Current.AssignedObjects, people, 0, false, 0);
        var settlement = new SettlementResourceCalculator(_records).Compute(request);
        var seed = NpcPuppetMeta.SeedFor(_id + ":" + day);
        var stacks = SettlementDeposit.Stacks(
            settlement,
            editorId => _records.FindEditorId(editorId, SettlementDeposit.ListSignature) ?? Missing(editorId),
            (list, count) => _records.LeveledPick(list, PlayerLevelSource.Current, seed, count));
        var access = RadicleContainerSeed.LedgerAccessFor(ContainerLedger.Current, PlayerItems.Current, _ => false);
        return stacks.Where(stack => access.TryAddItem(_id, stack.Id, stack.Count)).Sum(stack => stack.Count);
    }

    internal static void Clear() => Active.Clear();

    internal static void PruneDead()
    {
        foreach (var id in Active.Where(pair => !GodotObject.IsInstanceValid(pair.Value.Bench) || pair.Value.Bench.IsQueuedForDeletion()).Select(pair => pair.Key).ToArray())
            Active.Remove(id);
    }

    internal static string KeyOf(Node3D bench) => bench.HasMeta(BenchKeyMeta) ? bench.GetMeta(BenchKeyMeta).AsString() : string.Empty;

    private static string? Missing(string editorId)
    {
        if (MissingLists.Add(editorId)) GD.PushWarning($"[Settlements] leveled list {editorId} not found; no surplus is deposited for it.");
        return null;
    }

    private bool InScope(BuiltObject built)
    {
        var revision = BuiltObjectLedger.Current.Revision;
        if (_scopeRevision != revision && GodotObject.IsInstanceValid(Bench))
        {
            _scope = WorkshopInteraction.PlacedIn(Bench, KnownArea, _records).Select(placed => placed.Id).ToHashSet(StringComparer.Ordinal);
            _scopeRevision = revision;
        }
        return _scope.Contains(built.Token);
    }
}
