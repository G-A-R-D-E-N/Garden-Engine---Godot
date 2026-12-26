using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Combat;

public sealed record VatsCameraFacts
{
    public bool Hit { get; init; }
    public bool Critical { get; init; }
    public bool Fatal { get; init; }
    public bool Dismember { get; init; }
    public double? Distance { get; init; }
    public int QueuedTargets { get; init; }
    public double PlaybackSeconds { get; init; }
    public double RandomPercent { get; init; }
}

public static class VatsCameraConditions
{
    private const string AreaSuffix = "AreaFree";
    private const byte SwapSubjectAndTarget = 0x10;
    private static readonly ConcurrentDictionary<ushort, string> Names = new();

    private static readonly Dictionary<string, double> Directions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Front"] = 0, ["Right"] = 90, ["BackRight"] = 135, ["Back"] = 180, ["BackLeft"] = 225, ["Left"] = 270,
    };

    public static string NameOf(ushort function) =>
        Names.GetOrAdd(function, static id => ConditionFunctions.Info(id)?.Name ?? $"function {id}");

    public static bool Passes(
        IReadOnlyList<RecordCondition> conditions,
        VatsCameraFacts facts,
        Func<RecordCondition, string, bool, double?> world,
        Func<FormKey, double?> global,
        Action<string>? unsupported = null)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(global);
        if (conditions.Count == 0) return true;
        var rules = new CtdaRule[conditions.Count];
        var inputs = new CtdaInput[rules.Length];
        for (var i = 0; i < rules.Length; i++)
        {
            var condition = conditions[i];
            var row = condition.Row;
            var swapped = (row.FlagsByte & SwapSubjectAndTarget) != 0;
            rules[i] = new CtdaRule((byte)(row.FlagsByte & ~SwapSubjectAndTarget), row.ComparisonRaw, row.Function, row.RunOn, row.Reference);
            var name = NameOf(row.Function);
            var value = row.RunOn <= 1 ? Value(condition, name, (row.RunOn == 1) != swapped, facts, world) : null;
            if (value is null) unsupported?.Invoke(name == "GetVATSValue" ? $"{name} {row.Param1}" : name);
            inputs[i] = CtdaEvaluator.Input(rules[i], value, () => condition.Global is { } key ? global(key) : null);
        }
        return CtdaEvaluator.Evaluate(rules, inputs).Verdict == CtdaVerdict.True;
    }

    private static double? Value(RecordCondition condition, string name, bool onTarget, VatsCameraFacts facts, Func<RecordCondition, string, bool, double?> world) => name switch
    {
        "GetVATSValue" => VatsValue(condition.Row.Param1, facts),
        "GetRandomPercent" => facts.RandomPercent,
        "GetVATSQueuedTargetsUnique" => facts.QueuedTargets,
        "GetCameraPlaybackTime" => facts.PlaybackSeconds,
        _ => world(condition, name, onTarget),
    };

    // Constraint: the index is GetVATSValue's engine enum; an index this runtime cannot answer must stay unknown.
    private static double? VatsValue(int index, VatsCameraFacts facts) => index switch
    {
        4 => facts.Distance,
        7 => facts.Hit ? 1 : 0,
        8 => facts.Critical ? 1 : 0,
        11 => facts.Fatal ? 1 : 0,
        12 => 0,
        13 => facts.Dismember ? 1 : 0,
        16 or 17 or 21 => 0,
        _ => null,
    };

    public static double? Area(string name, Func<double, double?> areaFree, Func<double, double?> targetVisible)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!name.StartsWith("GetVATS", StringComparison.Ordinal)) return null;
        var rest = name["GetVATS".Length..];
        if (rest == "RightMinusLeft" + AreaSuffix) return areaFree(Directions["Right"]) - areaFree(Directions["Left"]);
        if (rest.EndsWith(AreaSuffix, StringComparison.Ordinal))
            return Directions.TryGetValue(rest[..^AreaSuffix.Length], out var area) ? areaFree(area) : null;
        const string visible = "TargetVisible";
        return rest.EndsWith(visible, StringComparison.Ordinal) && Directions.TryGetValue(rest[..^visible.Length], out var sight)
            ? targetVisible(sight)
            : null;
    }

    public static double AreaReach(IEnumerable<CameraPath> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var reach = paths.SelectMany(path => path.Conditions.Concat(path.Shots.SelectMany(shot => shot.Conditions)))
            .Where(condition => NameOf(condition.Row.Function).EndsWith(AreaSuffix, StringComparison.Ordinal))
            .Select(condition => Math.Abs((double)condition.ComparisonFloat))
            .Where(double.IsFinite)
            .DefaultIfEmpty(0)
            .Max();
        return reach + 1;
    }
}
