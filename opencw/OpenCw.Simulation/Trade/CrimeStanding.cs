using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class CrimeStanding
{
    // Invariant: a null stamp is a script's flag and never cools down; NaN is a crime's flag still waiting for its first clock reading.
    private readonly Dictionary<string, double?> _flags = new(StringComparer.OrdinalIgnoreCase);

    public int Version { get; private set; }

    public int Count => _flags.Count;

    public bool IsFlagged(string faction) => _flags.ContainsKey(faction);

    public bool CoversAny(Func<string, bool> isMember) => _flags.Keys.Any(isMember);

    public bool CoversByScript(Func<string, bool> isMember) => _flags.Any(pair => pair.Value is null && isMember(pair.Key));

    public void FlagCrime(string faction, double? gameHours)
    {
        if (_flags.TryGetValue(faction, out var held) && held is null) return;
        _flags[faction] = gameHours ?? double.NaN;
        Version++;
    }

    public void FlagScript(string faction)
    {
        _flags[faction] = null;
        Version++;
    }

    public void Lift(string faction)
    {
        if (_flags.Remove(faction)) Version++;
    }

    public IReadOnlyList<string> Cooled(double gameHours, int coolDownHours)
    {
        List<string>? cooled = null, unstamped = null;
        foreach (var (faction, stamp) in _flags)
        {
            if (stamp is not { } at) continue;
            if (double.IsNaN(at)) (unstamped ??= []).Add(faction);
            else if (gameHours >= at + coolDownHours) (cooled ??= []).Add(faction);
        }
        foreach (var faction in unstamped ?? []) _flags[faction] = gameHours;
        return cooled ?? [];
    }

    public void Clear()
    {
        _flags.Clear();
        Version++;
    }

    public void ReplaceWith(CrimeStanding other)
    {
        var rows = other._flags.ToArray();
        _flags.Clear();
        foreach (var (faction, stamp) in rows) _flags[faction] = stamp;
        Version++;
    }

    public JsonArray ToJson() => new(_flags.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
    {
        var row = new JsonObject { ["faction"] = pair.Key };
        if (pair.Value is not { } at) row["script"] = true;
        else if (double.IsFinite(at)) row["hours"] = at;
        return (JsonNode)row;
    }).ToArray());

    public void LoadJson(JsonNode node)
    {
        if (node is not JsonArray array) throw new FormatException("crime standing is not an array");
        var loaded = new CrimeStanding();
        foreach (var row in array)
        {
            var faction = row?["faction"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(faction)) throw new FormatException("crime standing row is malformed");
            if (row!["script"]?.GetValue<bool>() == true) loaded.FlagScript(faction);
            else loaded.FlagCrime(faction, row["hours"]?.GetValue<double>());
        }
        ReplaceWith(loaded);
    }
}
