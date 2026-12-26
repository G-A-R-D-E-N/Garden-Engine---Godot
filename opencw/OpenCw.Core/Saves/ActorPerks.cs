using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services;

public sealed class ActorPerks
{
    public const string SectionName = "actor.perks.json";
    public const int CurrentVersion = 1;

    private readonly Dictionary<string, HashSet<string>> _perks = new(StringComparer.OrdinalIgnoreCase);

    public static ActorPerks Current { get; } = new();

    public bool IsEmpty => _perks.Count == 0;

    public bool Add(string actorRefKey, string perkKey)
    {
        var actor = NormalizeActor(actorRefKey);
        var perk = NormalizePerk(perkKey);
        if (actor.Length == 0 || perk.Length == 0) return false;
        if (!_perks.TryGetValue(actor, out var set))
            _perks[actor] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return set.Add(perk);
    }

    public bool Remove(string actorRefKey, string perkKey)
    {
        var actor = NormalizeActor(actorRefKey);
        var perk = NormalizePerk(perkKey);
        if (actor.Length == 0 || perk.Length == 0 || !_perks.TryGetValue(actor, out var set)) return false;
        var removed = set.Remove(perk);
        if (set.Count == 0) _perks.Remove(actor);
        return removed;
    }

    public bool Has(string actorRefKey, string perkKey)
    {
        var actor = NormalizeActor(actorRefKey);
        var perk = NormalizePerk(perkKey);
        return actor.Length > 0 && perk.Length > 0 && _perks.TryGetValue(actor, out var set) && set.Contains(perk);
    }

    public IReadOnlyList<string> PerksOf(string actorRefKey)
    {
        var actor = NormalizeActor(actorRefKey);
        if (actor.Length == 0 || !_perks.TryGetValue(actor, out var set)) return Array.Empty<string>();
        return set.OrderBy(perk => perk, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void Clear() => _perks.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_perks.Count == 0) return new Dictionary<string, byte[]>();
        var actors = new JsonArray();
        foreach (var (actor, set) in _perks.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (set.Count == 0) continue;
            var perkNodes = set.OrderBy(perk => perk, StringComparer.OrdinalIgnoreCase)
                .Select(perk => (JsonNode?)JsonValue.Create(perk)).ToArray();
            actors.Add(new JsonObject { ["actor"] = actor, ["perks"] = new JsonArray(perkNodes) });
        }
        if (actors.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject { ["version"] = CurrentVersion, ["actors"] = actors };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("actor perks must be an object");
                var version = root["version"]?.GetValue<int>() ?? throw new FormatException("actor perks need a version");
                if (version != CurrentVersion) throw new FormatException($"unsupported actor perks version {version}");
                foreach (var node in root["actors"] as JsonArray ?? throw new FormatException("actor perks need an actors array"))
                {
                    var actor = NormalizeActor(node?["actor"]?.GetValue<string>());
                    if (actor.Length == 0) throw new FormatException("actor perk entry needs an actor key");
                    if (!held.TryAdd(actor, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                        throw new FormatException($"actor {actor} appears twice in actor perks");
                    foreach (var perkNode in node?["perks"] as JsonArray ?? throw new FormatException("actor perk entry needs a perks array"))
                    {
                        var perk = NormalizePerk(perkNode?.GetValue<string>());
                        if (perk.Length == 0) throw new FormatException("actor perk key is empty");
                        held[actor].Add(perk);
                    }
                    if (held[actor].Count == 0) held.Remove(actor);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("actor perks are malformed", ex);
            }
        }
        _perks.Clear();
        foreach (var (actor, set) in held) _perks[actor] = set;
    }

    private static string NormalizeActor(string? key) => string.IsNullOrWhiteSpace(key) ? string.Empty : key.Trim();

    private static string NormalizePerk(string? perk)
    {
        if (string.IsNullOrWhiteSpace(perk)) return string.Empty;
        var text = perk.Trim();
        var split = text.IndexOf(':');
        if (split > 0 && split < text.Length - 1
            && uint.TryParse(text.AsSpan(0, split), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var local)
            && local <= 0xFFFFFFu)
        {
            return $"{local:X6}:{text[(split + 1)..]}";
        }
        return text;
    }
}
