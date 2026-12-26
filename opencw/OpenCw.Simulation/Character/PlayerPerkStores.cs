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
    public const string WornGrant = "worn";
    public const string WeaponGrant = "weapon";

    private readonly Dictionary<string, int> _ranks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _rankRecords = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _unrepaired = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> _granted = new(StringComparer.Ordinal);

    public static PlayerPerks Current { get; } = new();

    public event Action? Changed;

    public event Action<string, int>? PerkAdded;

    public int ResetCount { get; private set; }

    public bool IsEmpty => _ranks.Count == 0;

    public bool HoldsNone => IsEmpty && !Granted.Any();

    public IReadOnlyDictionary<string, int> Ranks => _ranks;

    public IEnumerable<string> Granted => _granted.Values.SelectMany(perks => perks).Distinct(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, int> RanksWithGranted
    {
        get
        {
            var ranks = new Dictionary<string, int>(_ranks, StringComparer.OrdinalIgnoreCase);
            foreach (var perk in Granted) ranks.TryAdd(perk, 1);
            return ranks;
        }
    }

    public void Grant(string source, IEnumerable<string> perks)
    {
        var keys = perks.Select(Normalise).ToArray();
        if ((_granted.GetValueOrDefault(source) ?? []).SequenceEqual(keys, StringComparer.OrdinalIgnoreCase)) return;
        _granted[source] = keys;
        Changed?.Invoke();
    }

    public bool GrantedByWeapon(string perk) =>
        _granted.GetValueOrDefault(WeaponGrant)?.Contains(Normalise(perk), StringComparer.OrdinalIgnoreCase) == true;

    public static string Normalise(string perk) =>
        RecordKey.TryParse(perk?.Trim(), out var plugin, out var local) ? RecordKey.Format(plugin, local) : perk?.Trim() ?? string.Empty;

    public int RankOf(string perk) => _ranks.GetValueOrDefault(Normalise(perk));

    public bool Has(string perk) => RankOf(perk) > 0 || _rankRecords.ContainsKey(Normalise(perk));

    public IReadOnlyList<string> RankRecords(string perk)
    {
        var key = Normalise(perk);
        var records = new List<string>();
        foreach (var (record, head) in _rankRecords)
            if (string.Equals(head, key, StringComparison.OrdinalIgnoreCase)) records.Add(record);
        records.Sort(StringComparer.Ordinal);
        return records;
    }

    public bool Add(string perk) => Add(perk, 1, []);

    public bool Add(string perk, int rank, IEnumerable<string> rankRecords)
    {
        var key = Normalise(perk);
        if (key.Length == 0 || Has(key)) return false;
        var appliedRank = Math.Max(1, rank);
        _ranks[key] = appliedRank;
        foreach (var record in rankRecords) Attach(_rankRecords, record, key);
        PerkAdded?.Invoke(key, appliedRank);
        Changed?.Invoke();
        return true;
    }

    public bool Increment(string perk, int maxRank, IEnumerable<string>? rankRecords = null)
    {
        var key = Normalise(perk);
        if (key.Length == 0 || RankOf(key) >= Math.Max(1, maxRank)) return false;
        var nextRank = RankOf(key) + 1;
        _ranks[key] = nextRank;
        if (rankRecords is not null) _unrepaired.Remove(key);
        foreach (var record in rankRecords ?? []) Attach(_rankRecords, record, key);
        PerkAdded?.Invoke(key, nextRank);
        Changed?.Invoke();
        return true;
    }

    public IReadOnlyList<string> PendingRankRepairs => _unrepaired.ToArray();

    public int LoadCount { get; private set; }

    public bool IsRepairPending(string perk) => _unrepaired.Contains(Normalise(perk));

    public void Rekey(string from, string to)
    {
        var source = Normalise(from);
        var target = Normalise(to);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase) || !_ranks.Remove(source, out var rank)) return;
        _ranks[target] = Math.Max(RankOf(target), rank);
        _unrepaired.Remove(source);
        _unrepaired.Add(target);
    }

    public void Restore(string perk, IEnumerable<string> rankRecords)
    {
        var key = Normalise(perk);
        if (RankOf(key) == 0) return;
        foreach (var record in rankRecords) Attach(_rankRecords, record, key);
        _unrepaired.Remove(key);
    }

    private static void Attach(Dictionary<string, string> rankRecords, string record, string head)
    {
        var key = Normalise(record);
        if (key.Length > 0 && !string.Equals(key, head, StringComparison.OrdinalIgnoreCase)) rankRecords[key] = head;
    }

    public bool Remove(string perk)
    {
        var key = Normalise(perk);
        foreach (var record in RankRecords(key)) _rankRecords.Remove(record);
        _unrepaired.Remove(key);
        var ranked = _ranks.Remove(key);
        if (!_rankRecords.Remove(key) && !ranked) return false;
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        _unrepaired.Clear();
        var granted = _granted.Values.Any(perks => perks.Length > 0);
        _granted.Clear();
        ResetCount++;
        if (_ranks.Count == 0 && !granted) return;
        _ranks.Clear();
        _rankRecords.Clear();
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_ranks.Count == 0) return new Dictionary<string, byte[]>();
        var keys = new string[_ranks.Count];
        _ranks.Keys.CopyTo(keys, 0);
        Array.Sort(keys, StringComparer.Ordinal);
        var rows = new JsonArray();
        for (var i = 0; i < keys.Length; i++)
        {
            var row = new JsonObject { ["perk"] = keys[i], ["rank"] = _ranks[keys[i]] };
            if (!_unrepaired.Contains(keys[i]))
                row["records"] = new JsonArray(RankRecords(keys[i]).Select(record => (JsonNode?)JsonValue.Create(record)).ToArray());
            rows.Add((JsonNode)row);
        }
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(rows.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var held = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var heldRecords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unrecorded = new List<string>();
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
                    if (node!["records"] is null) unrecorded.Add(Normalise(perk));
                    foreach (var record in node!["records"]?.AsArray() ?? [])
                        Attach(heldRecords, record?.GetValue<string>() ?? string.Empty, Normalise(perk));
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new FormatException("player perks are malformed", ex); }
        }
        _ranks.Clear();
        foreach (var (key, rank) in held) _ranks[key] = rank;
        _rankRecords.Clear();
        foreach (var (record, head) in heldRecords) _rankRecords[record] = head;
        _unrepaired.Clear();
        _unrepaired.UnionWith(unrecorded);
        _granted.Clear();
        ResetCount++;
        LoadCount++;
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

public sealed class RadicleBarterPerks : IBarterPerkSource
{
    private readonly IRecordReader _records;
    private readonly PlayerPerks _player;
    private readonly string _vendorBaseKey;
    private readonly IRecipeFacts? _playerFacts;
    private readonly Dictionary<FormKey, PerkEntryPointsRecord?> _entries = new();
    private IReadOnlyList<HeldPerk>? _vendor;
    private long _thrownFailures;

    public RadicleBarterPerks(IRecordSource source, PlayerPerks player, string vendorBaseKey, IRecipeFacts? playerFacts)
        : this(new RadicleRecordReader(source), player, vendorBaseKey, playerFacts)
    {
    }

    public RadicleBarterPerks(IRecordReader records, PlayerPerks player, string vendorBaseKey, IRecipeFacts? playerFacts)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(player);
        _records = records;
        _player = player;
        _vendorBaseKey = vendorBaseKey;
        _playerFacts = playerFacts;
    }

    public IReadOnlyList<HeldPerk> Held(BarterActor actor) => actor == BarterActor.Player ? PlayerHeld() : (_vendor ??= VendorHeld());

    public IRecipeFacts? Facts(BarterActor actor) => actor == BarterActor.Player ? _playerFacts : null;

    public long ReadFailures => _thrownFailures + _records.FailureCount;

    public PerkEntryPointsRecord? EntryPoints(FormKey perk)
    {
        var record = Cached(perk);
        // Constraint: a weapon's attack damage perks are applied per target by WeaponHitEffects.DamageMultiplier.
        return record?.Effects is { } effects && _player.GrantedByWeapon(RecordKey.Format(perk))
            ? record with { Effects = effects.Where(effect => effect.EntryPoint != PerkEntryPointEvaluator.ModWeaponAttackDamage).ToArray() }
            : record;
    }

    private PerkEntryPointsRecord? Cached(FormKey perk)
    {
        if (_entries.TryGetValue(perk, out var cached)) return cached;
        PerkEntryPointsRecord? read;
        var before = _records.FailureCount;
        try
        {
            read = _records.PerkEntryPoints(perk);
        }
        catch (RadicleException)
        {
            _thrownFailures++;
            return null;
        }
        if (read is null && _records.FailureCount > before) return null;
        _entries[perk] = read;
        return read;
    }

    private List<HeldPerk> PlayerHeld()
    {
        var held = new List<HeldPerk>();
        foreach (var (key, rank) in _player.Ranks)
        {
            if (rank <= 0) continue;
            var records = _player.RankRecords(key);
            Hold(held, key, records.Count + 1 >= rank ? 1 : rank);
            foreach (var record in records) Hold(held, record, 1);
        }
        foreach (var perk in _player.Granted) Hold(held, perk, 1);
        return held;
    }

    private static void Hold(List<HeldPerk> held, string key, int rank)
    {
        if (!RecordKey.TryParse(key, out var plugin, out var local)) return;
        var perk = new FormKey(plugin, local);
        if (!held.Exists(row => row.Perk.Equals(perk))) held.Add(new HeldPerk(perk, rank));
    }

    private IReadOnlyList<HeldPerk> VendorHeld()
    {
        try
        {
            return _records.NpcPerks(_vendorBaseKey) ?? [];
        }
        catch (RadicleException)
        {
            return [];
        }
    }
}
}
