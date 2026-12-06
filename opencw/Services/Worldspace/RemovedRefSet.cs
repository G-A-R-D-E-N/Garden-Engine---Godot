using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.Worldspace;

public sealed partial class RemovedRefSet
{
    public const string Example = "0001A2:Fallout4.esm";

    private readonly Dictionary<string, int> _matched = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _baked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _keys = new();
    private readonly object _lock = new();

    public static RemovedRefSet Empty => new();

    public int Count => _keys.Count;

    public IReadOnlyList<string> Keys => _keys;

    public static IEnumerable<string> Split(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static RemovedRefSet Parse(IEnumerable<string> keys, out List<string> errors)
    {
        var set = new RemovedRefSet();
        errors = new List<string>();
        foreach (var key in keys)
        {
            if (FormatError(key) is { } error) errors.Add(error);
            else if (!set._matched.ContainsKey(key))
            {
                set._matched[key] = 0;
                set._keys.Add(key);
            }
        }
        return set;
    }

    public static string? FormatError(string key) => KeyShape().IsMatch(key) ? null
        : $"--remove-ref: '{key}' is not a form key; expected 6 hex digits, a colon and the plugin file name ending in .esm, .esp or .esl (for example {Example}).";

    public List<string> PluginErrors(IEnumerable<string> loadedPlugins)
    {
        var loaded = new HashSet<string>(loadedPlugins.Select(p => p[(p.LastIndexOfAny(new[] { '/', '\\' }) + 1)..]), StringComparer.OrdinalIgnoreCase);
        return _keys.Where(k => !loaded.Contains(PluginOf(k)))
            .Select(k => $"--remove-ref: '{k}' names the plugin '{PluginOf(k)}', which is not in the load order.").ToList();
    }

    public bool Matched(string? formKey)
    {
        if (formKey == null) return false;
        lock (_lock)
        {
            if (!_matched.TryGetValue(formKey, out int hits)) return false;
            _matched[formKey] = hits + 1;
            return true;
        }
    }

    public bool MatchedInBake(string? formKey)
    {
        if (formKey == null) return false;
        lock (_lock)
        {
            if (!_matched.ContainsKey(formKey)) return false;
            _baked[formKey] = BakesOf(formKey) + 1;
            return true;
        }
    }

    public int BakesOf(string key) => _baked.TryGetValue(key, out int hits) ? hits : 0;

    public IReadOnlyList<string> Report() => _keys.Select(key =>
        _matched[key] > 0 ? $"--remove-ref: {key} left out of {_matched[key]} scene(s) or layer(s) built by this run{(BakesOf(key) > 0 ? $", and skipped {BakesOf(key)} time(s) by their ground-AO and pocket bakes" : "")}."
        : BakesOf(key) > 0 ? $"--remove-ref: {key} is in no scene or layer built by this run, but their ground-AO and pocket bakes skipped it {BakesOf(key)} time(s) (it sits in a neighbouring cell)."
        : $"WARNING: --remove-ref {key} matched no reference in the cells, buckets, full LOD layer or bakes built by this run; check the key, or pass the cell that holds it.").ToList();

    private static string PluginOf(string key) => key[(key.IndexOf(':') + 1)..];

    [GeneratedRegex(@"^[0-9A-Fa-f]{6}:[^:\\/]+\.(esm|esp|esl)$", RegexOptions.IgnoreCase)]
    private static partial Regex KeyShape();
}
