using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OpenCommonwealth.Services.Dialogue;

// Constraint: odds and result rules match standard speech challenge resolution (chance curve, random roll, condition check, repeatable reset).
public sealed record SpeechCurve(double Base, double Mult)
{
    public double At(double charisma) => Base + Mult * charisma;
}

public sealed record SpeechOdds(SpeechCurve Easy, SpeechCurve Medium, SpeechCurve Hard, double Min, double Max)
{
    public const byte PerkEntryPoint = 0x5F;

    public static SpeechOdds? Read(Func<string, double?> setting)
    {
        if (Curve(setting, "Easy") is not { } easy || Curve(setting, "Medium") is not { } medium
            || Curve(setting, "Hard") is not { } hard
            || setting("fAVDCharismaMin") is not { } min || setting("fAVDCharismaMax") is not { } max)
            return null;
        return new SpeechOdds(easy, medium, hard, min, max);
    }

    private static SpeechCurve? Curve(Func<string, double?> setting, string band) =>
        setting("fAVDCharismaBase" + band) is { } baseValue && setting("fAVDCharismaMult" + band) is { } mult
            ? new SpeechCurve(baseValue, mult)
            : null;

    // Constraint: difficulty is the INFO's INCC value: 1-3 easy to hard, 4 always succeeds, 5-7 the repeatable easy to hard.
    public double Chance(int difficulty, double charisma)
    {
        double cleanCharisma = double.IsFinite(charisma) ? charisma : 0.0;
        double raw;
        if (difficulty == 1 || difficulty == 5) raw = Easy.At(cleanCharisma);
        else if (difficulty == 2 || difficulty == 6) raw = Medium.At(cleanCharisma);
        else if (difficulty == 3 || difficulty == 7) raw = Hard.At(cleanCharisma);
        else if (difficulty == 4) raw = 100.0;
        else raw = Min;
        double clamped = double.IsFinite(raw) ? raw : Min;
        return Math.Min(Math.Max(clamped, Min), Max);
    }
}

public sealed class SpeechChallenges
{
    public const string SectionName = "player.speechchallenges.json";
    private const int FirstRepeatable = 5;
    private const double RetryHours = 24;

    private sealed record Outcome(bool Passed, double? RetryAtHours);

    private sealed record Saved(string[] Topic, Dictionary<string, Outcome> Results);

    private readonly Dictionary<string, Outcome> _results = new(StringComparer.OrdinalIgnoreCase);
    private string[] _topic = [];

    public static SpeechChallenges Current { get; } = new();

    public bool IsEmpty => _results.Count == 0 && _topic.Length == 0;

    // Invariant: 0 with no current challenge; otherwise 0 if any line of its topic failed, 1 if one passed, -1 if none has a result.
    public int SuccessLevel
    {
        get
        {
            if (_topic.Length == 0) return 0;
            var held = _topic.Select(line => _results.GetValueOrDefault(line)).OfType<Outcome>().ToList();
            return held.Count == 0 ? -1 : held.All(outcome => outcome.Passed) ? 1 : 0;
        }
    }

    // Requires: called for every line the player picks, challenge or not; a line already rolled keeps its result.
    public bool? Choose(string line, IEnumerable<string> topic, int difficulty, double nowHours, Func<double?> chance, Func<int> roll)
    {
        _topic = [];
        if (difficulty <= 0) return null;
        var held = _results.GetValueOrDefault(line);
        bool canRetry = held?.RetryAtHours is { } retryAt && (!double.IsFinite(retryAt) || (double.IsFinite(nowHours) && nowHours >= retryAt));
        if (held is null || canRetry)
        {
            if (chance() is not { } percent || !double.IsFinite(percent)) return null;
            int threshold = (int)Math.Clamp(percent, int.MinValue, int.MaxValue);
            double? nextRetry = difficulty >= FirstRepeatable && double.IsFinite(nowHours) ? nowHours + RetryHours : null;
            _results[line] = held = new Outcome(roll() < threshold, nextRetry);
        }
        _topic = topic.Append(line).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return held.Passed;
    }

    public bool IsAttempted(string line, double nowHours = double.NaN)
    {
        if (!_results.TryGetValue(line, out var held))
            return false;
        if (held.RetryAtHours is { } retryAt && (!double.IsFinite(retryAt) || (double.IsFinite(nowHours) && nowHours >= retryAt)))
            return false;
        return true;
    }

    public void Clear()
    {
        _results.Clear();
        _topic = [];
    }

    public IReadOnlyDictionary<string, byte[]> Sections() => IsEmpty
        ? new Dictionary<string, byte[]>()
        : new Dictionary<string, byte[]> { [SectionName] = JsonSerializer.SerializeToUtf8Bytes(new Saved(_topic, _results)) };

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        Saved? saved = null;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try { saved = JsonSerializer.Deserialize<Saved>(payload); }
            catch (JsonException ex) { throw new FormatException("speech challenge results are malformed", ex); }
            if (saved?.Topic is null || saved.Results is null || saved.Topic.Contains(null) || saved.Results.Values.Contains(null))
                throw new FormatException("speech challenge results are malformed");
        }
        Clear();
        if (saved is null) return;
        _topic = saved.Topic;
        foreach (var (line, outcome) in saved.Results) _results[line] = outcome;
    }
}
