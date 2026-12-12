namespace OpenCommonwealth.Services.Papyrus.World
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Papyrus.Records;
using Radicle.Interop;

public enum WeatherClassification
{
    None = -1,
    Pleasant = 0,
    Cloudy = 1,
    Rainy = 2,
    Snow = 3,
}

public sealed record WeatherCandidate
{
    public WeatherCandidate(string formKey, int chance, WeatherClassification classification, double transitionHours, double? holdHours = null)
    {
        FormKey = formKey;
        Chance = chance;
        Classification = classification;
        TransitionHours = transitionHours;
        HoldHours = holdHours;
    }

    public string FormKey { get; init; }

    public int Chance { get; init; }

    public WeatherClassification Classification { get; init; }

    public double TransitionHours { get; init; }

    public double? HoldHours { get; init; }

    public void Deconstruct(out string formKey, out int chance, out WeatherClassification classification, out double transitionHours, out double? holdHours)
    {
        formKey = FormKey;
        chance = Chance;
        classification = Classification;
        transitionHours = TransitionHours;
        holdHours = HoldHours;
    }
}

public static class WeatherRecords
{
    public const double MinTransitionHours = 1.0 / 60.0;
    public const double MaxTransitionHours = 1.0;
    public const float AbsentVolatilityMultiplier = 1f;
    public const float HoldMinHours = 1f;
    public const float HoldMaxHours = 23f;

    public static WeatherClassification Classify(byte flags) =>
        (flags & 0x01) != 0 ? WeatherClassification.Pleasant
        : (flags & 0x02) != 0 ? WeatherClassification.Cloudy
        : (flags & 0x04) != 0 ? WeatherClassification.Rainy
        : (flags & 0x08) != 0 ? WeatherClassification.Snow
        : WeatherClassification.None;

    public static double TransitionHours(byte transDelta) =>
        transDelta / 255.0 * (MaxTransitionHours - MinTransitionHours) + MinTransitionHours;

    public static WeatherClassification Classify(IRecordEnvironment env, FormKey weather) =>
        Winner(env, weather, "WTHR") is { } record && env.WeatherRecord(record).Parameters is { } parameters ? Classify(parameters.Flags) : WeatherClassification.None;

    public static WeatherCandidate? Candidate(IRecordEnvironment env, FormKey? weather, long chance, FormKey? global, ClimateTiming? timing, Func<FormKey, double?>? liveGlobal = null)
    {
        if (weather is not { } key || Winner(env, key, "WTHR") is not { } record) return null;
        try
        {
            var parameters = env.WeatherRecord(record).Parameters;
            double? hold = timing is null ? null : timing.VolatilityHoldHours(HoldMultiplier(env, record), HoldMinHours, HoldMaxHours);
            return new WeatherCandidate(key.ToString(), ChanceOf(env, chance, global, liveGlobal),
                parameters is null ? WeatherClassification.None : Classify(parameters.Flags),
                TransitionHours(parameters?.TransitionDelta ?? 0), hold);
        }
        catch (Exception ex) when (Skippable(ex)) { return null; }
    }

    private static float HoldMultiplier(IRecordEnvironment env, Record record)
    {
        try { return env.WeatherVolatilityMult(record) ?? AbsentVolatilityMultiplier; }
        catch (Exception ex) when (Skippable(ex)) { return AbsentVolatilityMultiplier; }
    }

    private static bool Skippable(Exception ex) => ex is RadicleException or InvalidDataException or EndOfStreamException or FormatException;

    public static IReadOnlyList<WeatherCandidate> FromClimate(IRecordEnvironment env, Record climate, Func<FormKey, double?>? liveGlobal = null)
    {
        Climate decoded;
        try { decoded = env.ClimateRecord(climate); }
        catch (Exception ex) when (Skippable(ex)) { return Array.Empty<WeatherCandidate>(); }
        return decoded.Weathers.Select(row => Candidate(env, row.Weather, row.Chance, row.Global, decoded.Timing, liveGlobal)).OfType<WeatherCandidate>().ToArray();
    }

    public static (string? Region, IReadOnlyList<WeatherCandidate> List) FromRegions(IRecordEnvironment env, IEnumerable<FormKey?> regions, Record? climate, Func<FormKey, double?>? liveGlobal = null)
    {
        ClimateTiming? timing = null;
        try { timing = climate is { } c ? env.ClimateRecord(c).Timing : null; }
        catch (Exception ex) when (Skippable(ex)) { timing = null; }
        foreach (var region in regions.OfType<FormKey>())
        {
            if (Winner(env, region, "REGN") is not { } record) continue;
            IReadOnlyList<RegionWeather> rows;
            try { rows = env.RegionWeathers(record); }
            catch (Exception ex) when (Skippable(ex)) { continue; }
            var list = rows.Select(row => Candidate(env, row.Weather, row.Chance, row.Global, timing, liveGlobal)).OfType<WeatherCandidate>().ToArray();
            if (list.Length > 0) return (region.ToString(), list);
        }
        return (null, climate is { } fallback ? FromClimate(env, fallback, liveGlobal) : Array.Empty<WeatherCandidate>());
    }

    private static int ChanceOf(IRecordEnvironment env, long chance, FormKey? global, Func<FormKey, double?>? liveGlobal)
    {
        double? value = null;
        if (global is { } g)
        {
            value = liveGlobal?.Invoke(g);
            if (value is null)
            {
                try { value = env.GlobalValue(g); }
                catch (RadicleException) { value = null; }
            }
        }
        return value is { } v && double.IsFinite(v) ? (int)Math.Clamp(Math.Round(v), 0, int.MaxValue) : (int)Math.Clamp(chance, 0, int.MaxValue);
    }

    private static Record? Winner(IRecordEnvironment env, FormKey key, string signature) =>
        env.Winner(key) is { } record && env.Info(record).Signature == signature ? record : null;
}

public sealed class WeatherSelection
{
    public WeatherSelection(Func<double> randomUnit)
    {
        _randomUnit = randomUnit;
    }

    public const string SectionName = "weather.json";
    public const int SectionVersion = 1;
    public const double DefaultHoldHours = 6.0;
    public const int MaxPicksPerAdvance = 10000;

    private readonly Func<double> _randomUnit;
    private readonly List<WeatherCandidate> _candidates = new();

    public IReadOnlyList<WeatherCandidate> Candidates => _candidates;

    public string? Source { get; private set; }

    public string? Current { get; private set; }

    public string? Outgoing { get; private set; }

    public double Transition { get; private set; } = 1.0;

    public double TransitionHours { get; private set; }

    public double HoldLeft { get; private set; }

    public bool Overridden { get; private set; }

    public event Action<string?, string>? Changed;

    public void SetCandidates(string? source, IEnumerable<WeatherCandidate> candidates)
    {
        Source = source;
        _candidates.Clear();
        _candidates.AddRange(candidates.Where(candidate => !string.IsNullOrWhiteSpace(candidate.FormKey)));
        if (Current is null && !Overridden && Pick(_candidates) is { } first) Begin(first.FormKey, instant: true);
    }

    public void Advance(double gameHours)
    {
        if (!(gameHours > 0) || !double.IsFinite(gameHours)) return;
        var shortestHold = _candidates.Select(candidate => candidate.HoldHours is { } hold && double.IsFinite(hold) && hold > 0 ? hold : DefaultHoldHours)
            .Append(DefaultHoldHours).Min();
        if (!Overridden && gameHours / shortestHold > MaxPicksPerAdvance - 1)
            throw new ArgumentOutOfRangeException(nameof(gameHours), "weather advance exceeds the selection limit");
        var picks = 0;
        while (gameHours > 0)
        {
            var elapsed = Overridden ? gameHours : Math.Min(gameHours, Math.Max(0, HoldLeft));
            if (Transition < 1.0)
            {
                Transition = TransitionHours <= 0 ? 1.0 : Math.Min(1.0, Transition + elapsed / TransitionHours);
                if (Transition >= 1.0) Outgoing = null;
            }
            HoldLeft = Math.Max(0, HoldLeft - elapsed);
            gameHours -= elapsed;
            if (Overridden || HoldLeft > 0) return;
            if (++picks > MaxPicksPerAdvance)
                throw new InvalidOperationException("weather advance exceeds the selection limit");
            if (Pick(_candidates) is { } next)
            {
                if (string.Equals(next.FormKey, Current, StringComparison.OrdinalIgnoreCase)) HoldLeft = HoldOf(next.FormKey);
                else Begin(next.FormKey, instant: false);
            }
            else HoldLeft = DefaultHoldHours;
        }
    }

    public void SetActive(string weather, bool overrideClimate, bool accelerate)
    {
        Overridden |= overrideClimate;
        if (string.Equals(weather, Current, StringComparison.OrdinalIgnoreCase)) return;
        Begin(weather, instant: accelerate);
    }

    public void ForceActive(string weather, bool overrideClimate)
    {
        Overridden |= overrideClimate;
        Begin(weather, instant: true);
    }

    public void ReleaseOverride() => Overridden = false;

    public string? FindWeather(WeatherClassification classification) =>
        Pick(_candidates.Where(candidate => candidate.Classification == classification).ToList())?.FormKey;

    public WeatherClassification? ClassificationOf(string weather) =>
        _candidates.FirstOrDefault(candidate => string.Equals(candidate.FormKey, weather, StringComparison.OrdinalIgnoreCase))?.Classification;

    public void Clear()
    {
        Current = Outgoing = Source = null;
        Transition = 1.0;
        TransitionHours = HoldLeft = 0;
        Overridden = false;
        _candidates.Clear();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (Current is null) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["version"] = SectionVersion, ["current"] = Current, ["outgoing"] = Outgoing, ["transition"] = Transition,
            ["transition_hours"] = TransitionHours, ["hold_left"] = HoldLeft, ["override"] = Overridden,
        };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var payload)) { Clear(); return; }
        string current;
        string? outgoing;
        double transition, transitionHours, hold;
        bool overridden;
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("the weather state is not an object");
            if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported weather state version");
            current = root["current"]?.GetValue<string>() is { Length: > 0 } c ? c : throw new FormatException("the weather state has no current weather");
            outgoing = root["outgoing"]?.GetValue<string>();
            transition = root["transition"]?.GetValue<double>() ?? double.NaN;
            transitionHours = root["transition_hours"]?.GetValue<double>() ?? double.NaN;
            hold = root["hold_left"]?.GetValue<double>() ?? double.NaN;
            overridden = root["override"]?.GetValue<bool>() ?? false;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("the weather state is malformed", ex); }
        if (!double.IsFinite(transition) || transition is < 0 or > 1 || !double.IsFinite(transitionHours) || !double.IsFinite(hold))
            throw new FormatException("the weather state is out of range");
        Clear();
        (Current, Outgoing, Transition, TransitionHours, HoldLeft, Overridden) = (current, transition >= 1.0 ? null : outgoing, transition, transitionHours, hold, overridden);
    }

    private void Begin(string weather, bool instant)
    {
        var previous = Current;
        Current = weather;
        Outgoing = instant || previous is null ? null : previous;
        TransitionHours = instant ? 0 : _candidates.FirstOrDefault(candidate => Same(candidate, weather))?.TransitionHours ?? WeatherRecords.MinTransitionHours;
        Transition = Outgoing is null ? 1.0 : 0.0;
        HoldLeft = HoldOf(weather);
        Changed?.Invoke(previous, weather);
    }

    private double HoldOf(string weather) =>
        _candidates.FirstOrDefault(candidate => Same(candidate, weather))?.HoldHours is { } hold && double.IsFinite(hold) && hold > 0 ? hold : DefaultHoldHours;

    private static bool Same(WeatherCandidate candidate, string weather) => string.Equals(candidate.FormKey, weather, StringComparison.OrdinalIgnoreCase);

    private WeatherCandidate? Pick(IReadOnlyList<WeatherCandidate> list)
    {
        long total = list.Sum(candidate => (long)Math.Max(0, candidate.Chance));
        if (total <= 0) return null;
        var roll = Math.Clamp(_randomUnit(), 0, 1) * total;
        foreach (var candidate in list)
        {
            if (candidate.Chance <= 0) continue;
            roll -= candidate.Chance;
            if (roll < 0) return candidate;
        }
        return list.Last(candidate => candidate.Chance > 0);
    }
}
}
