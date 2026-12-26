using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// A single Base Object Swapper (<c>*_SWAP.ini</c>) form swap rule.
/// </summary>
public sealed record BaseObjectSwapRule(
    string SourceForm,
    string TargetForm,
    string? LocationFilter = null,
    int ChancePercent = 100);

/// <summary>
/// Parses and evaluates Fallout 4 Base Object Swapper (<c>*_SWAP.ini</c>) files
/// (such as <c>NoMoreUselessBeds_SWAP.ini</c>) supporting global <c>[Forms]</c> sections
/// and location-scoped <c>[Forms|LocationFilter]</c> overrides.
/// </summary>
public sealed class BaseObjectSwapper
{
    private readonly Dictionary<string, List<BaseObjectSwapRule>> _global = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, List<BaseObjectSwapRule>>> _byFilter = new(StringComparer.OrdinalIgnoreCase);

    public int RuleCount { get; private set; }

    public int LoadText(string iniContent)
    {
        if (string.IsNullOrWhiteSpace(iniContent))
            return 0;

        var added = 0;
        var inFormsSection = false;
        string? activeFilter = null;

        using var reader = new StringReader(iniContent);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var header = line[1..^1].Trim();
                if (header.Equals("Forms", StringComparison.OrdinalIgnoreCase))
                {
                    inFormsSection = true;
                    activeFilter = null;
                }
                else if (header.StartsWith("Forms|", StringComparison.OrdinalIgnoreCase))
                {
                    inFormsSection = true;
                    activeFilter = header["Forms|".Length..].Trim();
                    if (activeFilter.Length == 0) activeFilter = null;
                }
                else
                {
                    inFormsSection = false;
                    activeFilter = null;
                }
                continue;
            }

            if (!inFormsSection)
                continue;

            var sep = line.IndexOf('|');
            if (sep <= 0 || sep >= line.Length - 1)
                continue;

            var source = line[..sep].Trim();
            var targetSpec = line[(sep + 1)..].Trim();
            if (source.Length == 0 || targetSpec.Length == 0)
                continue;

            var (target, chance) = ParseTargetAndChance(targetSpec);
            if (target.Length == 0)
                continue;

            AddRule(new BaseObjectSwapRule(source, target, activeFilter, chance));
            added++;
        }

        return added;
    }

    public int LoadDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return 0;

        var added = 0;
        foreach (var file in Directory.EnumerateFiles(directoryPath, "*_SWAP.ini", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            added += LoadText(File.ReadAllText(file));
        }
        return added;
    }

    public void AddRule(BaseObjectSwapRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (string.IsNullOrWhiteSpace(rule.SourceForm) || string.IsNullOrWhiteSpace(rule.TargetForm))
            return;

        if (string.IsNullOrWhiteSpace(rule.LocationFilter))
        {
            if (!_global.TryGetValue(rule.SourceForm, out var list))
                _global[rule.SourceForm] = list = new List<BaseObjectSwapRule>();
            list.Add(rule);
        }
        else
        {
            if (!_byFilter.TryGetValue(rule.LocationFilter, out var map))
                _byFilter[rule.LocationFilter] = map = new Dictionary<string, List<BaseObjectSwapRule>>(StringComparer.OrdinalIgnoreCase);
            if (!map.TryGetValue(rule.SourceForm, out var list))
                map[rule.SourceForm] = list = new List<BaseObjectSwapRule>();
            list.Add(rule);
        }
        RuleCount++;
    }

    /// <summary>
    /// Resolves the final swapped form for <paramref name="sourceForm"/>, applying global rules first
    /// and then any matching location-scoped override rules (allowing location sections to swap back).
    /// </summary>
    public string Resolve(string sourceForm, IReadOnlyCollection<string>? locationFilters = null, int rollPercent = 0)
    {
        if (string.IsNullOrWhiteSpace(sourceForm))
            return sourceForm;

        var current = sourceForm;
        if (_global.TryGetValue(current, out var globalRules) && Pick(globalRules, rollPercent) is { } globalMatch)
            current = globalMatch.TargetForm;

        if (locationFilters is not null)
        {
            foreach (var filter in locationFilters)
            {
                if (string.IsNullOrWhiteSpace(filter) || !_byFilter.TryGetValue(filter, out var scoped))
                    continue;
                if (scoped.TryGetValue(current, out var scopedRules) && Pick(scopedRules, rollPercent) is { } scopedMatch)
                    current = scopedMatch.TargetForm;
                else if (!string.Equals(current, sourceForm, StringComparison.OrdinalIgnoreCase)
                         && scoped.TryGetValue(sourceForm, out var directRules)
                         && Pick(directRules, rollPercent) is { } directMatch)
                    current = directMatch.TargetForm;
            }
        }

        return current;
    }

    private static BaseObjectSwapRule? Pick(List<BaseObjectSwapRule> rules, int rollPercent)
    {
        var clampedRoll = Math.Clamp(rollPercent, 0, 99);
        for (var i = rules.Count - 1; i >= 0; i--)
        {
            if (clampedRoll < rules[i].ChancePercent)
                return rules[i];
        }
        return null;
    }

    private static string StripComment(string line)
    {
        var semi = line.IndexOf(';');
        var hash = line.IndexOf('#');
        var cut = semi >= 0 && hash >= 0 ? Math.Min(semi, hash) : Math.Max(semi, hash);
        return cut >= 0 ? line[..cut] : line;
    }

    private static (string Target, int Chance) ParseTargetAndChance(string spec)
    {
        var open = spec.LastIndexOf('(');
        var close = spec.EndsWith(')') ? spec.Length - 1 : -1;
        if (open > 0 && close == spec.Length - 1)
        {
            var inside = spec[(open + 1)..close].Trim().TrimEnd('%');
            if (int.TryParse(inside, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
                return (spec[..open].Trim(), Math.Clamp(pct, 0, 100));
        }
        return (spec, 100);
    }
}
