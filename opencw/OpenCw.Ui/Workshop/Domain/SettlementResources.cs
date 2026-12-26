namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Records;

public sealed record WorkshopObjectResources(
    bool RequiresWorker,
    bool IsBed,
    int PowerRequired,
    int PowerGenerated,
    WorkshopOutput Produces,
    double Food = 0);

public static class SettlementResourceFacts
{
    public const string FoodAvEditorId = "Food";
    public const string WaterAvEditorId = "Water";
    public const string SafetyAvEditorId = "Safety";
    public const string PowerAvEditorId = "Power";
    public const string HappinessAvEditorId = "WorkshopRatingHappiness";
    public const string PopulationAvEditorId = "WorkshopRatingPopulation";
    public const string HappinessCoverageAvEditorId = "WorkshopRatingHappinessCoverage";
    public const string BedAvEditorId = "Bed";
    public const string ScavengeAvEditorId = "WorkshopRatingScavengeGeneral";
    public const string VendorAvEditorId = "WorkshopRatingVendorIncome";
    public const string VendorKeywordPrefix = "WorkshopVendor";
    public const string ActorValueSignature = "AVIF";

    public const string PropertyActorValuePath = "PropertyActorValue";
    public const string PropertyValuePath = "PropertyValue";

    public static WorkshopObjectResources Of(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(baseKey);
        var byEditorId = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string? AvId(string editorId) =>
            byEditorId.TryGetValue(editorId, out var cached) ? cached : byEditorId[editorId] = reader.FindEditorId(editorId, ActorValueSignature);
        var amounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var food = 0.0;
        var signature = reader.Signature(baseKey);
        if (signature is not null)
        {
            var rows = reader.List(baseKey, signature + "\\" + PropertyActorValuePath);
            var values = reader.List(baseKey, signature + "\\" + PropertyValuePath);
            if (rows is not null && values is not null)
            {
                for (var i = 0; i < rows.Count && i < values.Count; i++)
                {
                    foreach (var editorId in StatEditorIds)
                    {
                        if (AvId(editorId) is { } avId && string.Equals(rows[i], avId, StringComparison.OrdinalIgnoreCase))
                        {
                            amounts[editorId] = Amount(values[i]);
                            if (editorId == FoodAvEditorId) food = Number(values[i]);
                        }
                    }
                }
            }
        }
        var legacy = RecordWorkshopCatalog.FactsOf(reader, baseKey);
        var coverage = amounts.TryGetValue(HappinessCoverageAvEditorId, out var coverageAmount) ? coverageAmount : 0;
        var bed = amounts.TryGetValue(BedAvEditorId, out var bedAmount) ? bedAmount > 0 : false;
        int Stat(string editorId) => amounts.TryGetValue(editorId, out var amount) ? amount : 0;
        var power = Stat(PowerAvEditorId) is var avPower && avPower > 0 ? avPower : legacy.Produces.Power;
        var produces = new WorkshopOutput(
            Food: Stat(FoodAvEditorId),
            Water: Stat(WaterAvEditorId),
            Power: power,
            Safety: Stat(SafetyAvEditorId),
            Happiness: Stat(HappinessAvEditorId) + coverage);
        return new WorkshopObjectResources(
            legacy.RequiresWorker,
            bed,
            legacy.PowerRequired,
            produces.Power,
            produces,
            food);
    }

    public static (SettlerJob Job, double Rating) JobOf(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(baseKey);
        var facts = Of(reader, baseKey);
        if (facts.Food > 0) return (SettlerJob.Food, facts.Food);
        if (facts.Produces.Safety > 0) return (SettlerJob.Defense, facts.Produces.Safety);
        var signature = reader.Signature(baseKey);
        if (signature is not null)
        {
            var rows = reader.List(baseKey, signature + "\\" + PropertyActorValuePath);
            var values = reader.List(baseKey, signature + "\\" + PropertyValuePath);
            if (rows is not null && values is not null)
            {
                var scavengeAv = reader.FindEditorId(ScavengeAvEditorId, ActorValueSignature);
                var vendorAv = reader.FindEditorId(VendorAvEditorId, ActorValueSignature);
                for (var i = 0; i < rows.Count && i < values.Count; i++)
                {
                    var amount = Number(values[i]);
                    if (!(amount > 0)) continue;
                    if (vendorAv is not null && string.Equals(rows[i], vendorAv, StringComparison.OrdinalIgnoreCase))
                        return (SettlerJob.Vendor, amount);
                    if (scavengeAv is not null && string.Equals(rows[i], scavengeAv, StringComparison.OrdinalIgnoreCase))
                        return (SettlerJob.Scavenger, amount);
                }
            }
        }
        foreach (var keyword in reader.KeywordsOf(baseKey))
        {
            var editorId = reader.EditorId(keyword);
            if (editorId is null) continue;
            if (editorId.StartsWith(VendorKeywordPrefix, StringComparison.OrdinalIgnoreCase)) return (SettlerJob.Vendor, 1.0);
            if (editorId.Contains("Scavenge", StringComparison.OrdinalIgnoreCase)) return (SettlerJob.Scavenger, 1.0);
            if (string.Equals(editorId, WorkshopDefenseSettings.GuardPostKeywordEditorId, StringComparison.OrdinalIgnoreCase))
                return (SettlerJob.Defense, Math.Max(1.0, facts.Produces.Safety));
        }
        return (SettlerJob.Other, 1.0);
    }

    private static readonly string[] StatEditorIds =
    [
        FoodAvEditorId, WaterAvEditorId, SafetyAvEditorId, PowerAvEditorId,
        HappinessAvEditorId, PopulationAvEditorId, HappinessCoverageAvEditorId, BedAvEditorId,
    ];

    private static int Amount(string? text) => (int)Math.Round(Number(text));

    private static double Number(string? text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? Math.Max(0, value) : 0;
}

public sealed record SettlementComputeRequest(
    IReadOnlyList<(string ObjectId, string BaseKey)> Placed,
    IReadOnlyCollection<string> AssignedObjectIds,
    int Population,
    int PreviousHappiness,
    bool HasPreviousHappiness,
    double BuildSize,
    IReadOnlySet<string>? WirelessFed = null,
    int SharedFood = 0,
    int SharedWater = 0,
    Func<string, bool>? IsBroken = null,
    Func<string, bool>? IsOperational = null,
    Func<string, string, double>? DamageOf = null);

public sealed record SettlementTotals(int Food, int Water, int Supply, int Demand, int Defense, int Beds, int HappinessPieces);

public sealed class SettlementResourceCalculator
{
    public const string HappinessMaxGmstEditorId = "fWorkshopHappinessMax";
    public const string HappinessMinGmstEditorId = "fWorkshopHappinessMin";

    private readonly IRecordReader? _reader;

    public SettlementResourceCalculator(IRecordReader? reader = null) => _reader = reader;

    public WorkshopObjectResources FactsOf(string baseKey) =>
        _reader is null ? new WorkshopObjectResources(false, false, 0, 0, new WorkshopOutput()) : SettlementResourceFacts.Of(_reader, baseKey);

    public WorkshopSettlement Compute(SettlementComputeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Placed);
        ArgumentNullException.ThrowIfNull(request.AssignedObjectIds);
        var totals = Aggregate(request);
        var people = Math.Max(0, request.Population);
        var totalFood = totals.Food + Math.Max(0, request.SharedFood);
        var totalWater = totals.Water + Math.Max(0, request.SharedWater);
        var values = new Dictionary<SettlementStat, int>
        {
            [SettlementStat.People] = people,
            [SettlementStat.Food] = totals.Food,
            [SettlementStat.Water] = totals.Water,
            [SettlementStat.Power] = totals.Supply - totals.Demand,
            [SettlementStat.Defense] = totals.Defense,
            [SettlementStat.Beds] = totals.Beds,
        };
        var happiness = ClampHappiness(totals.HappinessPieces);
        values[SettlementStat.Happiness] = happiness;
        var trend = request.HasPreviousHappiness ? Math.Sign(happiness - request.PreviousHappiness) : 0;
        var alerts = new HashSet<SettlementStat>();
        if (people > 0 && totalFood < people) alerts.Add(SettlementStat.Food);
        if (people > 0 && totalWater < people) alerts.Add(SettlementStat.Water);
        if (people > 0 && totals.Beds < people) alerts.Add(SettlementStat.Beds);
        if (totals.Supply - totals.Demand < 0) alerts.Add(SettlementStat.Power);
        return new WorkshopSettlement
        {
            Values = values,
            Alerts = alerts,
            HappinessTrend = trend,
            BuildSize = Math.Clamp(request.BuildSize, 0.0, 1.0),
            ReadoutVisible = true,
        };
    }

    public SettlementTotals Aggregate(SettlementComputeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Placed);
        ArgumentNullException.ThrowIfNull(request.AssignedObjectIds);
        var assigned = new HashSet<string>(request.AssignedObjectIds, StringComparer.OrdinalIgnoreCase);
        var food = 0.0;
        var water = 0;
        var supply = 0;
        var demand = 0;
        var defense = 0;
        var beds = 0;
        var happinessPieces = 0;
        foreach (var (objectId, baseKey) in request.Placed)
        {
            var facts = FactsOf(baseKey);
            var broken = request.IsBroken?.Invoke(objectId) == true;
            var operational = !broken && (request.IsOperational?.Invoke(objectId) ?? true);
            var worked = !facts.RequiresWorker || assigned.Contains(objectId);
            if (operational && worked)
            {
                var foodLost = request.DamageOf?.Invoke(objectId, SettlementResourceFacts.FoodAvEditorId) ?? 0;
                var waterLost = request.DamageOf?.Invoke(objectId, SettlementResourceFacts.WaterAvEditorId) ?? 0;
                var defenseLost = request.DamageOf?.Invoke(objectId, SettlementResourceFacts.SafetyAvEditorId) ?? 0;
                var happyLost = request.DamageOf?.Invoke(objectId, SettlementResourceFacts.HappinessAvEditorId) ?? 0;
                food += Math.Max(0, facts.Food - foodLost);
                water += (int)Math.Round(Math.Max(0, facts.Produces.Water - waterLost));
                defense += (int)Math.Round(Math.Max(0, facts.Produces.Safety - defenseLost));
                happinessPieces += (int)Math.Round(Math.Max(0, facts.Produces.Happiness - happyLost));
            }
            if (!broken)
            {
                var powerLost = request.DamageOf?.Invoke(objectId, SettlementResourceFacts.PowerAvEditorId) ?? 0;
                supply += (int)Math.Round(Math.Max(0, facts.PowerGenerated - powerLost));
                if (request.WirelessFed?.Contains(objectId) != true) demand += facts.PowerRequired;
                if (facts.IsBed) beds++;
            }
        }
        return new SettlementTotals((int)food, water, supply, demand, defense, beds, happinessPieces);
    }

    public const double DailyHappinessStepRate = 0.20;
    public const double DefaultHappinessMin = 0.0;
    public const double DefaultHappinessMax = 100.0;

    public double TargetHappiness(int population, double food, double water, int beds, int shelteredBeds, double defense, double bonusHappiness, WorkshopFrameworkOptions? framework = null)
    {
        if (population <= 0) return 0;
        var pop = (double)population;
        var foodShare = 20.0 * Math.Clamp(Math.Max(0, food) / pop, 0.0, 1.0);
        var waterShare = 20.0 * Math.Clamp(Math.Max(0, water) / pop, 0.0, 1.0);
        var bedShare = 10.0 * Math.Clamp(Math.Max(0, beds) / pop, 0.0, 1.0);
        var effectiveSheltered = (framework ?? WorkshopFrameworkOptions.Current).BypassShelterPenalty ? beds : shelteredBeds;
        var shelterCount = Math.Clamp(effectiveSheltered, 0, Math.Max(0, beds));
        var shelterShare = 10.0 * Math.Clamp(shelterCount / pop, 0.0, 1.0);
        var defenseShare = 20.0 * Math.Clamp(Math.Max(0, defense) / pop, 0.0, 1.0);
        var bonusShare = Math.Max(0, bonusHappiness) / pop;
        var raw = foodShare + waterShare + bedShare + shelterShare + defenseShare + bonusShare;
        return ClampHappinessDouble(raw);
    }

    public double StepDailyHappiness(double current, double target, double rate = DailyHappinessStepRate)
    {
        if (!double.IsFinite(current)) current = 50.0;
        if (!double.IsFinite(target)) return ClampHappinessDouble(current);
        var clampedRate = Math.Clamp(rate, 0.0, 1.0);
        return ClampHappinessDouble(current + (target - current) * clampedRate);
    }

    private double ClampHappinessDouble(double value)
    {
        var max = _reader is null ? null : GmstFloat(HappinessMaxGmstEditorId);
        var min = _reader is null ? null : GmstFloat(HappinessMinGmstEditorId);
        return Math.Clamp(value, min ?? DefaultHappinessMin, max ?? DefaultHappinessMax);
    }

    public int ClampHappiness(int value)
    {
        var clamped = value;
        clamped = ApplyBound(clamped, HappinessMaxGmstEditorId, true);
        clamped = ApplyBound(clamped, HappinessMinGmstEditorId, false);
        return clamped;
    }

    private int ApplyBound(int value, string editorId, bool isMaximum)
    {
        var bound = _reader is null ? null : GmstFloat(editorId);
        return bound is not { } resolved ? value : isMaximum
            ? Math.Min(value, (int)Math.Round(resolved))
            : Math.Max(value, (int)Math.Round(resolved));
    }

    private float? GmstFloat(string editorId)
    {
        if (_reader is null) return null;
        if (_reader.FindEditorId(editorId, GmstSettings.Signature) is not { } id) return null;
        var parsed = float.TryParse(_reader.Scalar(id, GmstSettings.FloatPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var value);
        return parsed && float.IsFinite(value) ? value : null;
    }
}

public sealed class SettlementHappinessLedger
{
    public const string SectionName = "workshop.happiness.json";

    public static SettlementHappinessLedger Current { get; } = new();

    public bool HasValue { get; private set; }

    public int Value { get; private set; }

    public long Revision { get; private set; }

    public bool IsEmpty => !HasValue;

    public void Record(int value)
    {
        if (HasValue && Value == value) return;
        HasValue = true;
        Value = value;
        Revision++;
    }

    public void Clear()
    {
        if (!HasValue) return;
        HasValue = false;
        Value = 0;
        Revision++;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (!HasValue) return new Dictionary<string, byte[]>();
        var row = new JsonObject { ["value"] = Value };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(row.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var has = false;
        var value = 0;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var node = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("settlement happiness is not an object");
                value = node["value"]?.GetValue<int>() ?? throw new FormatException("settlement happiness value is missing");
                has = true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("settlement happiness is malformed", ex); }
        }
        if (has == HasValue && value == Value) return;
        HasValue = has;
        Value = value;
        Revision++;
    }
}

public sealed record SettlementProgress(double Happiness, double LastProcessedDay);

public sealed class SettlementProgressLedger
{
    public const string SectionName = "workshop.progress.json";

    private readonly Dictionary<string, SettlementProgress> _entries = new(StringComparer.OrdinalIgnoreCase);

    public static SettlementProgressLedger Current { get; } = new();

    public long Revision { get; private set; }

    public bool IsEmpty => _entries.Count == 0;

    public SettlementProgress? Get(string settlementId) =>
        string.IsNullOrWhiteSpace(settlementId) ? null : _entries.GetValueOrDefault(settlementId);

    public void Set(string settlementId, double happiness, double lastProcessedDay)
    {
        if (string.IsNullOrWhiteSpace(settlementId) || !double.IsFinite(happiness) || !double.IsFinite(lastProcessedDay)) return;
        var next = new SettlementProgress(happiness, Math.Floor(lastProcessedDay));
        if (_entries.TryGetValue(settlementId, out var existing) && existing == next) return;
        _entries[settlementId] = next;
        Revision++;
    }

    public void Clear()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        Revision++;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_entries.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject();
        foreach (var (id, entry) in _entries.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            root[id] = new JsonObject { ["happiness"] = entry.Happiness, ["day"] = entry.LastProcessedDay };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new Dictionary<string, SettlementProgress>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("settlement progress is not an object");
                foreach (var (id, node) in root)
                {
                    if (string.IsNullOrWhiteSpace(id) || node is not JsonObject row
                        || row["happiness"] is not JsonValue hv || !hv.TryGetValue<double>(out var happiness) || !double.IsFinite(happiness)
                        || row["day"] is not JsonValue dv || !dv.TryGetValue<double>(out var day) || !double.IsFinite(day))
                        throw new FormatException("settlement progress entry is malformed");
                    loaded[id] = new SettlementProgress(happiness, Math.Floor(day));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("settlement progress is malformed", ex);
            }
        }
        if (loaded.Count == _entries.Count && loaded.All(pair => _entries.TryGetValue(pair.Key, out var held) && held == pair.Value))
            return;
        _entries.Clear();
        foreach (var pair in loaded) _entries[pair.Key] = pair.Value;
        Revision++;
    }
}

public sealed record SettlementSnapshot(
    string Id,
    string Name,
    int People,
    int Food,
    int Water,
    int Power,
    int Defense,
    int Beds,
    double Happiness,
    double HappinessTarget,
    int HappinessTrend,
    bool Raiders,
    int Rating,
    IReadOnlyList<SettlementMetric> Metrics)
{
    public SettlementInfo ToInfo() => new(Id, Name, Metrics, Rating, Raiders);
}

public sealed class SettlementLiveStats
{
    private readonly Dictionary<string, SettlementSnapshot> _snapshots = new(StringComparer.OrdinalIgnoreCase);

    public static SettlementLiveStats Current { get; } = new();

    public long Revision { get; private set; }

    public SettlementSnapshot? Get(string settlementId) =>
        string.IsNullOrWhiteSpace(settlementId) ? null : _snapshots.GetValueOrDefault(settlementId);

    public SettlementInfo? InfoOf(string settlementId) => Get(settlementId)?.ToInfo();

    public IReadOnlyList<SettlementMetric> MetricsOf(string settlementId) =>
        Get(settlementId)?.Metrics ?? Array.Empty<SettlementMetric>();

    public SettlementSnapshot Update(
        string settlementId,
        string name,
        int people,
        int food,
        int water,
        int power,
        int defense,
        int beds,
        double happiness,
        double happinessTarget,
        bool raiders,
        int sharedFood = 0,
        int sharedWater = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(settlementId);
        var label = string.IsNullOrWhiteSpace(name) ? settlementId : name;
        var foodAlert = people > 0 && food + Math.Max(0, sharedFood) < people ? -1 : 0;
        var waterAlert = people > 0 && water + Math.Max(0, sharedWater) < people ? -1 : 0;
        var bedAlert = people > 0 && beds < people ? -1 : 0;
        var powerAlert = power < 0 ? -1 : 0;
        var defenseAlert = people > 0 && defense < food + water ? -1 : 0;
        var trend = Math.Sign((int)Math.Round(happinessTarget) - (int)Math.Round(happiness));
        var metrics = new SettlementMetric[]
        {
            new("People", people, 0),
            new("Food", food, foodAlert),
            new("Water", water, waterAlert),
            new("Power", power, powerAlert),
            new("Defense", defense, defenseAlert),
            new("Beds", beds, bedAlert),
            new("Happiness", Math.Round(happiness), trend),
        };
        var rating = foodAlert < 0 || waterAlert < 0 || bedAlert < 0 || powerAlert < 0 ? -1 : 0;
        var snapshot = new SettlementSnapshot(
            settlementId, label, people, food, water, power, defense, beds,
            happiness, happinessTarget, trend, raiders, rating, metrics);
        _snapshots[settlementId] = snapshot;
        Revision++;
        return snapshot;
    }

    public void SetRaiders(string settlementId, bool raiders, string? fallbackName = null)
    {
        if (string.IsNullOrWhiteSpace(settlementId)) return;
        if (_snapshots.TryGetValue(settlementId, out var existing))
        {
            if (existing.Raiders == raiders) return;
            _snapshots[settlementId] = existing with { Raiders = raiders };
            Revision++;
            return;
        }
        if (!raiders) return;
        Update(settlementId, fallbackName ?? settlementId, 0, 0, 0, 0, 0, 0, 50, 50, raiders: true);
    }

    public void Clear()
    {
        if (_snapshots.Count == 0) return;
        _snapshots.Clear();
        Revision++;
    }
}

public static class VendorIncomeCalculator
{
    public const int DefaultDailyIncomeCap = 50;
    public const string CapsEditorId = "Caps001";

    public static int DailyIncome(int vendorRatingTotal, int population, int maxDailyIncome = DefaultDailyIncomeCap)
    {
        if (vendorRatingTotal <= 0 || population <= 0 || maxDailyIncome <= 0) return 0;
        var baseIncome = Math.Max(0, vendorRatingTotal);
        var populationBonus = Math.Max(0, population) / 2;
        return Math.Clamp(baseIncome + populationBonus, 0, maxDailyIncome);
    }
}
}
