using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting.Weather;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth;

internal sealed class SettlementSim
{
    private const string BenchKeyMeta = "fo4_form_key";
    private static readonly Dictionary<string, SettlementSim> Active = new(StringComparer.Ordinal);
    internal static long Generation { get; private set; }

    private readonly IRecordReader _records;
    private readonly SettlementResourceCalculator _calculator;
    private readonly SettlementDayGate _happinessDays = new();
    private HashSet<string> _scope = new(StringComparer.Ordinal);
    private long _scopeRevision = -1;
    private long _shelterBuiltRevision = -1;
    private int _shelterBedCount = -1;
    private int _shelteredBeds;
    private double _happiness = 50.0;
    private bool _happinessSeeded;
    private int _pendingVendorCaps;
    private bool _statsPublished;
    private double _lastStatsSec = -1.0;
    private long _statsBuiltRev = -1;
    private long _statsAssignRev = -1;
    private long _statsPowerRev = -1;

    private SettlementSim(Node3D bench, IRecordReader records)
    {
        _records = records;
        _calculator = new SettlementResourceCalculator(records);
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
            Active[id] = sim = new SettlementSim(bench, records);
        if (!GodotObject.IsInstanceValid(sim.Bench) || KeyOf(bench) == id) sim.Bench = bench;
        sim.ReadArea();
        WorkshopPlaceSource.Provider = PlaceOfPlayer;
        WorkshopPlaceSource.Key = PlayerCellLocation.CellKey;
        return sim;
    }

    private static WorkshopPlace? PlaceOfPlayer()
    {
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player) || !player.IsInsideTree()) return null;
        var cell = PlayerCellLocation.CellKey();
        var sim = Active.Values.Where(candidate => GodotObject.IsInstanceValid(candidate.Bench) && candidate.Bench.IsInsideTree())
            .OrderBy(candidate => candidate.Area(player.GlobalPosition) ? 0 : 1)
            .ThenBy(candidate => candidate.Bench.GlobalPosition.DistanceSquaredTo(player.GlobalPosition))
            .FirstOrDefault();
        var built = sim?.KnownArea is { } area ? WorkshopInteraction.PlacedIn(sim.Bench, area, sim._records).Select(placed => placed.BaseId).ToArray() : null;
        return new WorkshopPlace(cell, cell is null ? null : PlayerCellLocation.LocationOf(cell), cell is null ? null : RadicleCellFacts.IsInterior(cell), built,
            wanted => cell is null ? null : IsIn(cell, wanted));
    }

    private static bool? IsIn(string cell, Radicle.Interop.FormKey wanted) =>
        GameLoader.TryParseKey(cell, out var key)
        && PlayRecordAccess.TryReadRecords(records => CellLocations.IsIn(RecordEnvironmentAdapter.Of(records.Environment), key, wanted), out var inside,
            error => GD.PushWarning($"[Workshop] cannot place cell {cell}: {error.Message}"))
            ? inside : null;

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
        PublishStats();
    }

    private void PublishStats()
    {
        var id = KeyOf(Bench);
        if (id.Length == 0) return;
        double nowSec = Time.GetTicksMsec() / 1000.0;
        long builtRev = BuiltObjectLedger.Current.Revision;
        long assignRev = SettlerAssignments.Current.Revision;
        long powerRev = WorkshopPowerGrid.Current.Revision;
        if (_statsPublished
            && nowSec - _lastStatsSec < 1.0
            && builtRev == _statsBuiltRev
            && assignRev == _statsAssignRev
            && powerRev == _statsPowerRev)
            return;
        if (!WorkshopResourceMembers.TryOfCached("SettlementSim.PublishStats", id, out var members))
            return;
        _statsPublished = true;
        _lastStatsSec = nowSec;
        _statsBuiltRev = builtRev;
        _statsAssignRev = assignRev;
        _statsPowerRev = powerRev;
        var strip = Defense.Strip(Bench, Area);
        var people = strip.Values.GetValueOrDefault(SettlementStat.People);
        var defense = strip.Values.GetValueOrDefault(SettlementStat.Defense);
        var placed = members.Select(member => (member.Ref, member.Base)).ToArray();
        var actors = ScriptRuntimeAccess.Of(Bench)?.Session?.Services?.ActorState;
        var assignedObjects = members
            .Where(member => HasLivingOwner(member.Ref, actors))
            .Select(member => member.Ref)
            .ToArray();
        bool IsBroken(string refKey) =>
            NativeWorldState.Current.DamageOf(refKey) > 0
            || NativeWorldState.Current.Destruction.Of(refKey) is not null
            || DestroyedReferences.Current.Contains(refKey);
        bool IsOperational(string refKey) =>
            WorkshopPowerGrid.Current.NodeOf(refKey) is not ({ Kind: PowerNodeKind.Consumer, Powered: false } or { Kind: PowerNodeKind.Switch, SwitchOn: false });
        double DamageOf(string refKey, string avEditorId) =>
            actors is not null
            && actors.ActorValueFormKey(avEditorId) is { } avKey
            && actors.TryGetLiveActorValue(refKey, avKey, out var entry)
                ? Math.Max(0, -entry.DamageDelta) : 0;
        var shared = SharedWorkshopPool.SurplusFor(id, otherId =>
        {
            if (string.Equals(otherId, id, StringComparison.OrdinalIgnoreCase)) return new SettlementSurplus(0, 0);
            var other = SettlementLiveStats.Current.Get(otherId);
            return other is null ? new SettlementSurplus(0, 0) : new SettlementSurplus(Math.Max(0, other.Food - other.People), Math.Max(0, other.Water - other.People));
        }, SupplyLineGraph.Current);
        var request = new SettlementComputeRequest(
            placed, assignedObjects, people,
            (int)Math.Round(_happiness), _happinessSeeded, 0.0,
            WorkshopPowerGrid.Current.WirelessFed(),
            (int)Math.Floor(Math.Max(0, shared.Food)),
            (int)Math.Floor(Math.Max(0, shared.Water)),
            IsBroken,
            IsOperational,
            DamageOf);
        var totals = _calculator.Aggregate(request);
        var food = totals.Food;
        var water = totals.Water;
        var power = totals.Supply - totals.Demand;
        var beds = totals.Beds;
        var rawBonusHappiness = totals.HappinessPieces;
        var bedIds = placed.Where(item => !IsBroken(item.Ref) && _calculator.FactsOf(item.Base).IsBed).Select(item => item.Ref).ToArray();
        var shelteredBeds = CountShelteredBeds(bedIds);
        var target = _calculator.TargetHappiness(people, food + shared.Food, water + shared.Water, beds, shelteredBeds, defense, rawBonusHappiness);
        if (!_happinessSeeded)
        {
            if (SettlementProgressLedger.Current.Get(id) is { } saved)
            {
                _happiness = saved.Happiness;
                _happinessDays.Restore(saved.LastProcessedDay);
            }
            else
            {
                _happiness = people > 0 ? 50.0 : 0.0;
            }
            _happinessSeeded = true;
        }
        var clock = EnvironmentController.Active?.Clock;
        var hasBenchBase = Bench.HasMeta("fo4_base_form_key");
        var benchBaseKey = hasBenchBase ? Bench.GetMeta("fo4_base_form_key").AsString() : string.Empty;
        if (clock is not null)
        {
            var elapsedDays = _happinessDays.AdvanceDays(clock.TotalHours);
            for (var day = 0; day < elapsedDays; day++)
            {
                var next = _calculator.StepDailyHappiness(_happiness, target);
                if (Math.Abs(next - _happiness) <= 1e-12)
                {
                    _happiness = next;
                    break;
                }
                _happiness = next;
            }
            if (elapsedDays > 0)
            {
                var vendorRating = 0;
                for (var i = 0; i < assignedObjects.Length; i++)
                {
                    var match = placed.FirstOrDefault(p => string.Equals(p.Ref, assignedObjects[i], StringComparison.OrdinalIgnoreCase));
                    if (match.Base is not { Length: > 0 } baseKey || IsBroken(match.Ref)) continue;
                    var (job, rating) = SettlementResourceFacts.JobOf(_records, baseKey);
                    if (job == SettlerJob.Vendor) vendorRating += (int)Math.Round(rating);
                }
                var totalCaps = VendorIncomeCalculator.DailyIncome(vendorRating, people) * elapsedDays;
                if (totalCaps > 0) _pendingVendorCaps += totalCaps;
            }
            if (_pendingVendorCaps > 0 && _records.FindEditorId(VendorIncomeCalculator.CapsEditorId, "MISC") is { } capsKey)
            {
                var workshopStock = Services.Ui.Trade.ContainerLedger.Current.Find(id);
                if (workshopStock is null && hasBenchBase && benchBaseKey.Length > 0
                    && PlayRecordAccess.TryReadRecords(records =>
                        new RadicleContainerRecords(records, PlayerLevelSource.Current, PlayerOwnership.AllowsHeld).Read(id, benchBaseKey)?.Stacks,
                        out var stacks,
                        ex => GD.PushWarning($"SettlementSim vendor income seed failed for {id}: {ex.Message}"))
                    && stacks is not null)
                {
                    workshopStock = Services.Ui.Trade.ContainerLedger.Current.Freeze(id, stacks);
                }
                if (workshopStock is not null)
                {
                    workshopStock.Add(capsKey, _pendingVendorCaps);
                    _pendingVendorCaps = 0;
                }
            }
            if (_happinessDays.LastDay is { } lastDay)
                SettlementProgressLedger.Current.Set(id, _happiness, lastDay);
        }
        var name = Bench.HasMeta("fo4_base_name") ? Bench.GetMeta("fo4_base_name").AsString() : Bench.Name.ToString();
        SettlementLiveStats.Current.Update(
            id, name, people, food, water, power, defense, beds, _happiness, target,
            SettlementAttackService.Current.IsUnderAttack(id),
            (int)Math.Floor(Math.Max(0, shared.Food)),
            (int)Math.Floor(Math.Max(0, shared.Water)));
    }

    private static bool HasLivingOwner(string refKey, Core.IActorStateService? actors)
    {
        if (SettlerAssignments.Current.OwnerOf(refKey) is { } settler && (actors is null || !actors.IsActorDead(settler))) return true;
        return ReferenceOverrides.Current.TryGetOwner(refKey, out var held) && held.ActorRef is { } actor && (actors is null || !actors.IsActorDead(actor));
    }

    private int CountShelteredBeds(IReadOnlyList<string> bedIds)
    {
        if (bedIds.Count == 0) return 0;
        var builtRev = BuiltObjectLedger.Current.Revision;
        if (_shelterBuiltRevision == builtRev && _shelterBedCount == bedIds.Count) return _shelteredBeds;
        var benchCell = CellOf(Bench);
        int sheltered;
        if (benchCell is not null && RadicleCellFacts.IsInterior(benchCell) == true)
        {
            sheltered = bedIds.Count;
        }
        else if (Bench.GetWorld3D()?.DirectSpaceState is { } space)
        {
            sheltered = 0;
            foreach (var bedId in bedIds)
            {
                if (WorkshopNodeMotion.NodeOf(bedId) is not { } node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
                    continue;
                if (IsBedSheltered(space, node)) sheltered++;
            }
        }
        else
        {
            sheltered = 0;
        }
        _shelterBuiltRevision = builtRev;
        _shelterBedCount = bedIds.Count;
        _shelteredBeds = sheltered;
        return sheltered;
    }

    private static bool IsBedSheltered(PhysicsDirectSpaceState3D space, Node3D bedNode)
    {
        var exclude = new Godot.Collections.Array<Rid>();
        CollectCollisionRids(bedNode, exclude);
        var origin = bedNode.GlobalPosition;
        bool HitAt(float dx, float dz)
        {
            var from = origin + new Vector3(dx, RoofShelterPolicy.ProbeStartHeightM, dz);
            var to = origin + new Vector3(dx, RoofShelterPolicy.ProbeMaxHeightM, dz);
            var query = PhysicsRayQueryParameters3D.Create(from, to);
            query.Exclude = exclude;
            return space.IntersectRay(query).Count > 0;
        }
        var centerHit = HitAt(0f, 0f);
        if (centerHit) return true;
        var offset = RoofShelterPolicy.SideOffsetM;
        var sideHits = 0;
        if (HitAt(offset, 0f)) sideHits++;
        if (HitAt(-offset, 0f)) sideHits++;
        if (HitAt(0f, offset)) sideHits++;
        if (HitAt(0f, -offset)) sideHits++;
        return RoofShelterPolicy.IsSheltered(centerHit, sideHits);
    }

    private static void CollectCollisionRids(Node node, Godot.Collections.Array<Rid> rids)
    {
        if (node is CollisionObject3D body) rids.Add(body.GetRid());
        foreach (var child in node.GetChildren()) CollectCollisionRids(child, rids);
    }

    private static string? CellOf(Node3D bench)
    {
        for (var node = bench.GetParent(); node is not null; node = node.GetParent())
            if (node.HasMeta(CellCompiler.CellFormKeyMetadata))
                return node.GetMeta(CellCompiler.CellFormKeyMetadata).AsString();
        return bench.HasMeta(CellCompiler.CellFormKeyMetadata) ? bench.GetMeta(CellCompiler.CellFormKeyMetadata).AsString() : null;
    }

    internal static void Clear()
    {
        Active.Clear();
        Generation++;
    }

    internal static void PruneDead()
    {
        foreach (var id in Active.Where(pair => !GodotObject.IsInstanceValid(pair.Value.Bench) || pair.Value.Bench.IsQueuedForDeletion()).Select(pair => pair.Key).ToArray())
            Active.Remove(id);
    }

    internal static string KeyOf(Node3D bench) => bench.HasMeta(BenchKeyMeta) ? bench.GetMeta(BenchKeyMeta).AsString() : string.Empty;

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
