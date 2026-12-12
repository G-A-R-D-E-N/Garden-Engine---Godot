using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OpenCommonwealth.Services.Dialogue;

// Constraint: odds and result rules follow Fallout4.exe 1.11.240 (chance 0x1406c8e40, roll 0x140415280, condition 0x1405ac440, repeat reset 0x140d75ab0).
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
    public double Chance(int difficulty, double charisma) => Math.Min(Math.Max(difficulty switch
    {
        1 or 5 => Easy.At(charisma),
        2 or 6 => Medium.At(charisma),
        3 or 7 => Hard.At(charisma),
        4 => 100,
        _ => Min,
    }, Min), Max);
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
        if (held is null || nowHours >= held.RetryAtHours)
        {
            if (chance() is not { } percent) return null;
            _results[line] = held = new Outcome(roll() < (int)percent, difficulty >= FirstRepeatable ? nowHours + RetryHours : null);
        }
        _topic = topic.Append(line).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return held.Passed;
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
