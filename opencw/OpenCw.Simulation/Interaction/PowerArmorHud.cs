namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Hud;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;
using global::Radicle.Interop;

public sealed record PowerArmorHudSettings
{
    public static readonly PowerArmorHudSettings Default = new();

    public double LowCoreThreshold { get; init; } = 0.2;

    public double LowPartThreshold { get; init; } = PowerArmorParts.DefaultLowConditionFraction;

    public double RadFullThreshold { get; init; } = 0.9;

    public double RadMax { get; init; } = 1000;

    public int CompassColor { get; init; }

    public static PowerArmorHudSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new()
        {
            LowCoreThreshold = Clamp01(PickpocketSettings.Value(reader, "fPowerArmorBatteryLowThreshold", 0.2f), 0.2),
            LowPartThreshold = Clamp01(PickpocketSettings.Value(reader, "fPowerArmorPartLowCondition", (float)PowerArmorParts.DefaultLowConditionFraction), PowerArmorParts.DefaultLowConditionFraction),
            RadFullThreshold = Clamp01(PickpocketSettings.Value(reader, "fPowerArmorRadMeterFull", 0.9f), 0.9),
            RadMax = Math.Max(1, PickpocketSettings.Value(reader, "fPowerArmorRadMeterMax", 1000)),
            CompassColor = (int)Math.Round(PickpocketSettings.Value(reader, "iPowerArmorCompassColor", 0), MidpointRounding.AwayFromZero),
        };
    }

    private static double Clamp01(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;
}

public sealed record PowerArmorDialGauge(double Fraction, double Angle);

public sealed record PowerArmorDialProjection(
    PowerArmorDialGauge Health,
    PowerArmorDialGauge ActionPoints,
    PowerArmorDialGauge Core,
    PowerArmorDialGauge Radiation,
    IReadOnlyList<PowerArmorPartView> Parts,
    bool Active,
    bool WarningActive,
    int CorePercent,
    int CompassColor);

public sealed class PowerArmorHudProjection
{
    private readonly PowerArmorHudSettings _settings;

    public PowerArmorHudProjection(PowerArmorHudSettings? settings)
    {
        _settings = settings ?? PowerArmorHudSettings.Default;
    }

    public PowerArmorDialProjection Project(PowerArmorSession session, PlayerVitals? vitals)
    {
        ArgumentNullException.ThrowIfNull(session);
        var state = session.Current;
        if (state is null) return Empty();
        var health = Fraction(vitals?.Health, vitals?.MaxHealth);
        var aps = Fraction(vitals?.ActionPoints, vitals?.MaxActionPoints);
        var rads = _settings.RadMax > 0 ? Clamp01((vitals?.Rads ?? 0) / _settings.RadMax) : 0;
        var core = state.HasCore ? Clamp01(state.CoreCharge) : 0;
        return new(
            Gauge(health), Gauge(aps), Gauge(core), Gauge(rads),
            Parts(state), true, !state.HasCore || core <= _settings.LowCoreThreshold,
            (int)Math.Round(core * 100, MidpointRounding.AwayFromZero), _settings.CompassColor);
    }

    public static PowerArmorDialProjection Project(PowerArmorState? state, double health, double aps, double rads, PowerArmorHudSettings? settings)
    {
        var projection = new PowerArmorHudProjection(settings);
        if (state is null) return projection.Empty();
        return projection.Project(state, health, aps, rads);
    }

    public PowerArmorDialProjection Project(PowerArmorState state, double health, double aps, double rads)
    {
        ArgumentNullException.ThrowIfNull(state);
        var safe = new PowerArmorState(state.Parts, state.CoreCharge, state.CoreMinutesRemaining,
            _settings.LowCoreThreshold, state.HasCore, state.Name, state.FrameVisible, state.WarningText)
        {
            HealthFraction = Clamp01(health), ActionPointsFraction = Clamp01(aps), LowPartThreshold = _settings.LowPartThreshold,
            CompassColor = _settings.CompassColor,
        };
        var core = state.HasCore ? Clamp01(state.CoreCharge) : 0;
        return new(Gauge(Clamp01(health)), Gauge(Clamp01(aps)), Gauge(core), Gauge(Clamp01(rads)),
            Parts(safe), true, !state.HasCore || core <= _settings.LowCoreThreshold,
            (int)Math.Round(core * 100, MidpointRounding.AwayFromZero), _settings.CompassColor);
    }

    public PowerArmorDialProjection Empty() => new(Gauge(0), Gauge(0), Gauge(0), Gauge(0), NoParts(), false, false, 0, _settings.CompassColor);

    public static PowerArmorDialGauge Gauge(double fraction)
    {
        var clamped = Clamp01(fraction);
        return new(clamped, -135 + clamped * 270);
    }

    public static double Fraction(double? current, double? max) =>
        current is { } c && max is { } m && m > 0 && double.IsFinite(c) && double.IsFinite(m) ? Math.Clamp(c / m, 0, 1) : 0;

    public static double Clamp01(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private IReadOnlyList<PowerArmorPartView> Parts(PowerArmorState state)
    {
        var threshold = _settings.LowPartThreshold;
        var views = Enumerable.Range(0, PowerArmorParts.Count)
            .Select(i => new PowerArmorPartView((PowerArmorPartId)i, false, 0, false, false)).ToArray();
        foreach (var part in state.Parts ?? [])
        {
            var index = (int)part.Id;
            if (index < 0 || index >= views.Length || views[index].Present) continue;
            var condition = Clamp01(part.Condition);
            views[index] = new(part.Id, true, part.IsBroken ? 0 : condition, part.IsBroken, part.IsBroken || condition < threshold);
        }
        return views;
    }

    private static PowerArmorPartView[] NoParts() => Enumerable.Range(0, PowerArmorParts.Count)
        .Select(i => new PowerArmorPartView((PowerArmorPartId)i, false, 0, false, false)).ToArray();
}

public sealed record PowerArmorPieceInfo(string Piece, PowerArmorPartId Part, double Health, double DamageResist, double EnergyResist);

public sealed record PowerArmorStationRecipe(string Cobj, string Created, PowerArmorPartId? Part, IReadOnlyList<ComponentPart> Components);

public enum PowerArmorStationRefusal { None, NotAtStation, NoSuchPiece, NotDamaged, NoSuchRecipe, MissingComponents, NotPowerArmorPiece }

public sealed class PowerArmorStationService
{
    private readonly IRecordReader? _reader;
    private readonly PlayerItems _items;

    public PowerArmorStationService(IRecordReader? reader, PlayerItems items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _reader = reader;
        _items = items;
    }

    public PowerArmorPieceInfo? PieceOf(string piece)
    {
        if (_reader is null || _reader.Signature(piece) != "ARMO") return null;
        if (_reader.KeywordsOf(piece) is not { } keywords || PowerArmorParts.PartOfNames(keywords.Select(k => _reader.EditorId(k) ?? k)) is not { } part) return null;
        return new(piece, part, Number(piece, "ARMO\\Health"), Number(piece, "ARMO\\DamageResist"), Number(piece, "ARMO\\EnergyResist"));
    }

    public IReadOnlyList<PowerArmorPieceInfo> PiecesOf(PowerArmorFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_reader is null || string.IsNullOrEmpty(frame.BaseKey)) return [];
        if (_reader.Signature(frame.BaseKey) != "FURN") return [];
        var list = new List<PowerArmorPieceInfo>();
        foreach (var item in _reader.List(frame.BaseKey, "FURN\\Items") ?? [])
            if (RecordRows.Format(item) is { } piece && PieceOf(piece) is { } info) list.Add(info);
        return list;
    }

    public IReadOnlyList<PowerArmorStationRecipe> RepairRecipesFor(PowerArmorPartId part)
    {
        var list = new List<PowerArmorStationRecipe>();
        if (_reader is null) return list;
        foreach (var id in _reader.Winners("COBJ"))
        {
            if (RecordRows.RecipeBody(_reader, id) is not { } body) continue;
            if (body.Bench is { } benchKey && _reader.BenchTypeOf(benchKey) is { } bench && bench != (int)FurnitureBenchType.PowerArmor) continue;
            var target = PartOfCreated(body.Created);
            if (target is not { } wanted || wanted != part) continue;
            list.Add(new(id, body.Created, target, body.Components));
        }
        return list;
    }

    public PowerArmorStationRecipe? RepairRecipeFor(PowerArmorFrame frame, PowerArmorPartId part)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var piece = frame.PieceOf(part) ?? PiecesOf(frame).FirstOrDefault(info => info.Part == part)?.Piece;
        return piece is null ? null : RepairRecipesFor(part).FirstOrDefault(r => string.Equals(r.Created, piece, StringComparison.OrdinalIgnoreCase));
    }

    public PowerArmorStationRefusal Repair(PowerArmorFrame frame, PowerArmorPartId part, Func<IReadOnlyList<ComponentPart>, bool>? pay = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!IsStation(frame.StationKey)) return PowerArmorStationRefusal.NotAtStation;
        if (frame.ConditionOf(part) is not { } condition) return PowerArmorStationRefusal.NoSuchPiece;
        if (condition >= PowerArmorParts.FullCondition) return PowerArmorStationRefusal.NotDamaged;
        var recipe = RepairRecipeFor(frame, part);
        if (recipe is null) return PowerArmorStationRefusal.NoSuchRecipe;
        if (!(pay?.Invoke(recipe.Components) ?? (CanAfford(recipe.Components) && Pay(recipe.Components)))) return PowerArmorStationRefusal.MissingComponents;
        frame.SetCondition(part, PowerArmorParts.FullCondition);
        frame.RepairedAtStation = true;
        return PowerArmorRefusalNone();
    }

    public PowerArmorStationRefusal InstallPiece(PowerArmorFrame frame, string piece)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!IsStation(frame.StationKey)) return PowerArmorStationRefusal.NotAtStation;
        if (PieceOf(piece) is not { } info) return PowerArmorStationRefusal.NotPowerArmorPiece;
        var incoming = _items.Entries.Where(entry => string.Equals(entry.Id, piece, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.State.IsPlain).FirstOrDefault()?.State;
        if (incoming is null || !_items.Remove(piece, incoming, 1)) return PowerArmorStationRefusal.MissingComponents;
        var previous = frame.PieceOf(info.Part);
        var previousCondition = frame.ConditionOf(info.Part) ?? PowerArmorParts.FullCondition;
        frame.SetPiece(info.Part, piece);
        if (!string.IsNullOrWhiteSpace(previous)) _items.Add(previous, _items.NewState(previous).WithCondition(previousCondition), 1);
        frame.SetCondition(info.Part, incoming.Condition);
        RefreshPieceFacts(frame, info.Part, piece);
        return PowerArmorRefusalNone();
    }

    private void RefreshPieceFacts(PowerArmorFrame frame, PowerArmorPartId part, string piece)
    {
        if (_reader is null || PowerArmorPieceFacts.Read(_reader, piece) is not { } facts) return;
        var merged = frame.PieceFacts is { } existing
            ? new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>(existing)
            : new Dictionary<PowerArmorPartId, PowerArmorPieceFacts>();
        merged[part] = facts;
        frame.PieceFacts = merged;
    }

    public bool IsStation(string? stationKey)
    {
        if (_reader is null || string.IsNullOrEmpty(stationKey)) return false;
        return _reader.BenchTypeOf(stationKey) == (int)FurnitureBenchType.PowerArmor;
    }

    private PowerArmorPartId? PartOfCreated(string created)
    {
        if (_reader is null) return null;
        if (_reader.Signature(created) != "ARMO") return null;
        return PieceOf(created)?.Part;
    }

    private bool CanAfford(IReadOnlyList<ComponentPart> components) =>
        TryAggregateComponents(components, out var totals)
        && totals.All(pair => _items.CountOf(pair.Key) >= pair.Value);

    private bool Pay(IReadOnlyList<ComponentPart> components)
    {
        if (!TryAggregateComponents(components, out var totals)) return false;
        var paid = new List<(string Id, int Count)>(totals.Count);
        foreach (var (id, count) in totals)
        {
            if (!_items.Remove(id, count))
            {
                foreach (var (refundId, refundCount) in paid) _items.Add(refundId, refundCount);
                return false;
            }
            paid.Add((id, count));
        }
        return true;
    }

    private static bool TryAggregateComponents(IReadOnlyList<ComponentPart> components, out Dictionary<string, int> totals)
    {
        totals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in components)
        {
            if (part.Count == 0) continue;
            long sum = totals.GetValueOrDefault(part.Id) + (long)part.Count;
            if (sum > int.MaxValue) return false;
            totals[part.Id] = (int)sum;
        }
        return true;
    }

    private double Number(string id, string path)
    {
        var text = _reader?.Scalar(id, path);
        return text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;
    }

    private static PowerArmorStationRefusal PowerArmorRefusalNone() => PowerArmorStationRefusal.None;
}
}
