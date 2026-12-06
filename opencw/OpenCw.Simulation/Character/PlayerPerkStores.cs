namespace OpenCommonwealth.Services.Ui.Character
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::System.Text;
    using global::System.Text.Json;
    using global::System.Text.Json.Nodes;
    using global::OpenCommonwealth.Services.Ui.Records;

public sealed class PlayerPerks
{
    public const string SectionName = "player.perks.json";

    private readonly Dictionary<string, int> _ranks = new(StringComparer.OrdinalIgnoreCase);

    public static PlayerPerks Current { get; } = new();

    public event Action? Changed;

    public bool IsEmpty => _ranks.Count == 0;

    public IReadOnlyDictionary<string, int> Ranks => _ranks;

    public static string Normalise(string perk) =>
        RecordKey.TryParse(perk?.Trim(), out var plugin, out var local) ? RecordKey.Format(plugin, local) : perk?.Trim() ?? string.Empty;

    public int RankOf(string perk) => _ranks.GetValueOrDefault(Normalise(perk));

    public bool Has(string perk) => RankOf(perk) > 0;

    public bool Add(string perk)
    {
        var key = Normalise(perk);
        if (key.Length == 0 || _ranks.ContainsKey(key)) return false;
        _ranks[key] = 1;
        Changed?.Invoke();
        return true;
    }

    public bool Remove(string perk)
    {
        if (!_ranks.Remove(Normalise(perk))) return false;
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        if (_ranks.Count == 0) return;
        _ranks.Clear();
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_ranks.Count == 0) return new Dictionary<string, byte[]>();
        var rows = new JsonArray(_ranks.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (JsonNode)new JsonObject { ["perk"] = pair.Key, ["rank"] = pair.Value }).ToArray());
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                foreach (var node in JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonArray ?? throw new FormatException("player perks are not a list"))
                {
                    var perk = node?["perk"]?.GetValue<string>();
                    var rank = node?["rank"]?.GetValue<int>();
                    if (string.IsNullOrWhiteSpace(perk) || rank is not > 0) throw new FormatException("player perk row is malformed");
                    held[Normalise(perk)] = rank.Value;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player perks are malformed", ex); }
        }
        _ranks.Clear();
        foreach (var (key, rank) in held) _ranks[key] = rank;
        Changed?.Invoke();
    }
}
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Ui.Character;
    using global::OpenCommonwealth.Services.Ui.Trade;
    using global::OpenCommonwealth.Services.Ui.Workbench;
    using global::Radicle.Interop;

public sealed class RadicleBarterPerks(IRecordSource source, PlayerPerks player, string vendorBaseKey, IRecipeFacts? playerFacts) : IBarterPerkSource
{
    private readonly Dictionary<FormKey, PerkEntryPointsRecord?> _entries = new();
    private IReadOnlyList<HeldPerk>? _vendor;

    public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? PlayerHeld() : (_vendor ??= VendorHeld());

    public IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? playerFacts : null;

    public PerkEntryPointsRecord? EntryPoints(FormKey perk)
    {
        if (_entries.TryGetValue(perk, out var cached)) return cached;
        PerkEntryPointsRecord? read;
        try
        {
            read = source.Environment.PerkEntryPoints(perk);
        }
        catch (RadicleException)
        {
            read = null;
        }
        _entries[perk] = read;
        return read;
    }

    private List<HeldPerk> PlayerHeld()
    {
        var held = new List<HeldPerk>();
        foreach (var (key, rank) in player.Ranks)
            if (rank > 0 && RecordKey.TryParse(key, out var plugin, out var local))
                held.Add(new HeldPerk(new FormKey(plugin, local), rank));
        return held;
    }

    private IReadOnlyList<HeldPerk> VendorHeld()
    {
        try
        {
            if (!RecordKey.TryParse(vendorBaseKey, out var plugin, out var local)
                || source.Environment.Winner(new FormKey(plugin, local)) is not { } npc)
                return [];
            return source.Environment.NpcGameplay(npc).Perks.Select(p => new HeldPerk(p.Perk, (int)Math.Min(p.Rank, int.MaxValue))).ToList();
        }
        catch (RadicleException)
        {
            return [];
        }
    }
}
}
