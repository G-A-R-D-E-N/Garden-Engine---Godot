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
    double BuildSize);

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
        if (people > 0 && totals.Food < people) alerts.Add(SettlementStat.Food);
        if (people > 0 && totals.Water < people) alerts.Add(SettlementStat.Water);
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

    private SettlementTotals Aggregate(SettlementComputeRequest request)
    {
        var assigned = new HashSet<string>(request.AssignedObjectIds, StringComparer.Ordinal);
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
            var worked = !facts.RequiresWorker || assigned.Contains(objectId);
            if (worked)
            {
                food += facts.Food;
                water += facts.Produces.Water;
                defense += facts.Produces.Safety;
                happinessPieces += facts.Produces.Happiness;
            }
            supply += facts.PowerGenerated;
            demand += facts.PowerRequired;
            if (facts.IsBed) beds++;
        }
        return new SettlementTotals((int)food, water, supply, demand, defense, beds, happinessPieces);
    }

    private int ClampHappiness(int value)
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
}
