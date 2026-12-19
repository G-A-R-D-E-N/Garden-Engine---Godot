using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class CrimeLedger
{
    public const string SectionName = "crime.ledger.json";
    public const int SectionVersion = 1;
    public const int MaxEvents = 256;

    public const int MaxViolentEvents = 64;

    private readonly List<CrimeEvent> _events = [];
    private readonly Dictionary<string, FactionCrime> _factions = new(StringComparer.OrdinalIgnoreCase);

    public static CrimeLedger Current { get; } = new();

    public ICrimeFacts? Facts { get; set; }

    public IWitnessSource? Witnesses { get; set; }

    public CrimeFactionOverrides CrimeFactions { get; } = new();

    public Func<int, double?, int>? Formula { get; set; }

    public IReadOnlyList<CrimeEvent> Events => _events;

    public IReadOnlyDictionary<string, FactionCrime> Factions => _factions;

    public bool IsEmpty => _events.Count == 0 && _factions.Count == 0 && CrimeFactions.IsEmpty;

    public int Bounty(string faction) => _factions.TryGetValue(faction, out var crime) ? crime.Bounty : 0;

    public int CrimeGold(string faction, bool violent) =>
        _factions.TryGetValue(faction, out var crime) ? violent ? crime.Violent : crime.Nonviolent : 0;

    public bool ModifyCrimeGold(string faction, int delta, bool violent)
    {
        if (string.IsNullOrWhiteSpace(faction)) return false;
        var held = _factions.GetValueOrDefault(faction) ?? new FactionCrime(0, 0, 0, 0);
        var amount = (int)Math.Clamp((long)(violent ? held.Violent : held.Nonviolent) + delta, 0, int.MaxValue);
        _factions[faction] = violent ? held with { Violent = amount } : held with { Nonviolent = amount };
        return true;
    }

    public int StolenValue(string faction, bool witnessed) =>
        _factions.TryGetValue(faction, out var crime) ? witnessed ? crime.WitnessedValue : crime.UnwitnessedValue : 0;

    public CrimeEvent Report(CrimeKind kind, string owner, string item, int count, string refKey, bool witnessed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        var n = Math.Max(count, 1);
        var facts = Facts;
        var faction = Guarded<string>(() => facts?.FactionOf(owner));
        var unit = Math.Max(Guarded<int?>(() => facts?.ValueOf(item)) ?? 0, 0);
        var value = (int)Math.Min((long)unit * n, int.MaxValue);
        var seen = witnessed || Seen(kind);
        var crime = new CrimeEvent(kind, owner, string.IsNullOrWhiteSpace(faction) ? null : faction, item, n, value, seen, refKey ?? "");
        Add(crime);
        return crime;
    }

    public bool IsStolen(string faction, string item, int count) =>
        count > 0 && (Guarded<int?>(() => Facts?.MinValueGold) ?? 0) <= (long)Math.Max(Guarded<int?>(() => Facts?.ValueOf(item)) ?? 0, 0) * count;

    public bool HasStolen(string faction, string item) =>
        _events.Any(crime => crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket
            && string.Equals(crime.Faction, faction, StringComparison.OrdinalIgnoreCase)
            && string.Equals(crime.Item, item, StringComparison.OrdinalIgnoreCase));

    public GuardAlarmPlan GuardAlarm(string faction, CrimeKind kind = CrimeKind.Attack)
    {
        var witnesses = Witnesses is null ? [] : Seers(kind);
        var alarmed = witnesses.Where(w => string.Equals(w.CrimeFaction, faction, StringComparison.OrdinalIgnoreCase)).Select(w => w.Ref).ToList();
        return new GuardAlarmPlan(faction, alarmed, witnesses.Select(w => w.Ref).ToList(),
            Guarded<bool?>(() => Facts?.AttackOnSight(faction)) == true, Bounty(faction));
    }

    public IReadOnlyList<WitnessCandidate> Seers(CrimeKind kind)
    {
        var source = Witnesses;
        if (source is null) return [];
        try { return source.Candidates().Where(c => WitnessRules.Sees(c, kind)).ToList(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    public BountySettlement PayBounty(string faction, int availableCaps, bool escaped = false)
    {
        var due = Bounty(faction);
        if (due <= 0) return new(BountyOutcome.NoBounty, 0, 0);
        if (escaped && Guarded<int?>(() => Facts?.EscapeCrimeGold(faction)) is { } escape && escape <= due)
            return Settle(faction, escape, BountyOutcome.Escaped);
        if (availableCaps < due) return new(BountyOutcome.Insufficient, 0, due);
        return Settle(faction, due, BountyOutcome.Paid);
    }

    private BountySettlement Settle(string faction, int paid, BountyOutcome outcome)
    {
        var held = _factions.GetValueOrDefault(faction);
        if (held is null) return new(BountyOutcome.NoBounty, 0, 0);
        var remaining = Math.Max(0, held.Bounty - paid);
        var scaled = ScaleBuckets(held, remaining);
        _factions[faction] = scaled;
        if (remaining == 0) _factions.Remove(faction);
        return new(outcome, paid, remaining);
    }

    private static FactionCrime ScaleBuckets(FactionCrime held, int remaining)
    {
        var bounty = Distribute(new[] { held.Nonviolent, held.Violent }, remaining, (long)held.Nonviolent + held.Violent);
        var valueTotal = (long)held.WitnessedValue + held.UnwitnessedValue;
        long valueTarget = 0;
        if (held.Bounty > 0)
        {
            var numerator = (BigInteger)valueTotal * remaining;
            valueTarget = (long)(numerator / held.Bounty);
            if (2 * (numerator % held.Bounty) >= held.Bounty) valueTarget++;
        }
        var values = Distribute(new[] { held.WitnessedValue, held.UnwitnessedValue }, valueTarget, valueTotal);
        return new FactionCrime(bounty[0], bounty[1], values[0], values[1]);
    }

    private static int[] Distribute(int[] values, long target, long total)
    {
        var scaled = new int[values.Length];
        if (total <= 0 || target <= 0) return scaled;
        var remainders = new BigInteger[values.Length];
        long assigned = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var exact = (BigInteger)values[i] * target;
            scaled[i] = (int)(exact / total);
            remainders[i] = exact % total;
            assigned += scaled[i];
        }
        var order = Enumerable.Range(0, values.Length).OrderByDescending(i => remainders[i]).ThenBy(i => i).ToArray();
        for (long k = 0; k < target - assigned; k++) scaled[order[k]]++;
        return scaled;
    }

    public bool Seen(CrimeKind kind)
    {
        if (kind == CrimeKind.Pickpocket) return false;
        var source = Witnesses;
        return Guarded<bool?>(() => source is not null && WitnessRules.AnySees(source.Candidates(), kind)) == true;
    }

    public void Clear()
    {
        _events.Clear();
        _factions.Clear();
        CrimeFactions.Clear();
    }

    private void Add(CrimeEvent crime)
    {
        RecordEvent(crime);
        if (crime.Faction is { } faction) TallyFaction(crime, faction);
    }

    private void RecordEvent(CrimeEvent crime)
    {
        var last = _events.Count == 0 ? null : _events[^1];
        if (crime.Kind == CrimeKind.Attack && last is { Kind: CrimeKind.Attack } && Matches(last, crime))
        {
            _events[^1] = last with { Count = Saturate(last.Count, crime.Count), Value = Saturate(last.Value, crime.Value) };
            return;
        }
        _events.Add(crime);
        if (crime.Kind is CrimeKind.Attack or CrimeKind.Murder)
        {
            var overflow = _events.Count(e => e.Kind is CrimeKind.Attack or CrimeKind.Murder) - MaxViolentEvents;
            for (var i = 0; overflow > 0 && i < _events.Count - 1; i++)
                if (_events[i].Kind is CrimeKind.Attack or CrimeKind.Murder) { _events.RemoveAt(i); overflow--; i--; }
        }
        if (_events.Count > MaxEvents) _events.RemoveRange(0, _events.Count - MaxEvents);
    }

    private static bool Matches(CrimeEvent last, CrimeEvent crime) =>
        string.Equals(last.Owner, crime.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(last.Faction, crime.Faction, StringComparison.OrdinalIgnoreCase)
        && string.Equals(last.Item, crime.Item, StringComparison.OrdinalIgnoreCase)
        && string.Equals(last.Ref, crime.Ref, StringComparison.OrdinalIgnoreCase)
        && last.Witnessed == crime.Witnessed;

    private void TallyFaction(CrimeEvent crime, string faction)
    {
        var isViolent = crime.Kind is CrimeKind.Attack or CrimeKind.Murder;
        var isTallying = crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket;
        var added = AddedBounty(crime, faction);
        if (!isTallying && added == 0) return;
        var held = _factions.GetValueOrDefault(faction) ?? new FactionCrime(0, 0, 0, 0);
        _factions[faction] = held with
        {
            Nonviolent = isViolent ? held.Nonviolent : Saturate(held.Nonviolent, added),
            Violent = isViolent ? Saturate(held.Violent, added) : held.Violent,
            WitnessedValue = isTallying && crime.Witnessed ? Saturate(held.WitnessedValue, crime.Value) : held.WitnessedValue,
            UnwitnessedValue = isTallying && !crime.Witnessed ? Saturate(held.UnwitnessedValue, crime.Value) : held.UnwitnessedValue,
        };
    }

    private int AddedBounty(CrimeEvent crime, string faction)
    {
        if (!crime.Witnessed) return 0;
        var facts = Facts;
        if (facts is not null && Guarded(() => facts.TracksCrime(faction)) == false) return 0;
        if (crime.Kind == CrimeKind.Pickpocket && facts is not null && Guarded(() => facts.FactionIgnoresPickpocket(faction))) return 0;
        if (crime.Kind == CrimeKind.Theft) return TheftBounty(facts, crime, faction);
        var flat = facts is null ? null : FlatAmount(crime.Kind, Guarded(() => facts.Settings),
            Guarded(() => facts.PickpocketCrimeGold(faction)), Guarded(() => facts.FactionValues(faction)));
        return Math.Max(flat.GetValueOrDefault(), 0);
    }

    private int TheftBounty(ICrimeFacts? facts, CrimeEvent crime, string faction)
    {
        if (Formula is not { } formula) return 0;
        var minValue = facts is null ? 0 : Guarded(() => facts.Settings)?.MinValue ?? 0;
        if (crime.Value < minValue) return 0;
        var multiplier = facts is null ? null : Guarded(() => facts.StealMultiplierFor(faction));
        return Math.Max(formula(crime.Value, multiplier), 0);
    }

    private static readonly Dictionary<CrimeKind, Func<CrimeSettings?, CrimeFactionValues?, int?>> FlatAmounts = new()
    {
        [CrimeKind.Pickpocket] = static (_, values) => values?.Pickpocket,
        [CrimeKind.Trespass] = static (settings, values) => values?.Trespass ?? settings?.Trespass,
        [CrimeKind.Attack] = static (settings, values) => values?.Attack ?? settings?.Attack,
        [CrimeKind.Murder] = static (settings, values) => values?.Murder ?? settings?.Murder,
    };

    public static int? FlatAmount(CrimeKind kind, CrimeSettings? settings, int? factionPickpocket = null, CrimeFactionValues? factionValues = null)
    {
        if (!FlatAmounts.TryGetValue(kind, out var amount)) return null;
        var resolved = amount(settings, factionValues);
        if (kind != CrimeKind.Pickpocket) return resolved;
        return resolved ?? (factionPickpocket is > 0 ? factionPickpocket : settings?.Pickpocket);
    }

    public static int BountyFor(int totalValue, double? multiplier) =>
        multiplier is { } m && double.IsFinite(m) && m > 0 && totalValue > 0 ? (int)Math.Min(Math.Round(totalValue * m, MidpointRounding.AwayFromZero), int.MaxValue) : 0;

    private static int Saturate(int held, int added) => (int)Math.Min((long)held + added, int.MaxValue);

    private static T? Guarded<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(ToJson().ToJsonString()) };
    }

    private JsonObject ToJson()
    {
        var events = new JsonArray();
        foreach (var crime in _events)
        {
            var row = new JsonObject
            {
                ["kind"] = crime.Kind.ToString(), ["owner"] = crime.Owner, ["item"] = crime.Item, ["count"] = crime.Count,
                ["value"] = crime.Value, ["witnessed"] = crime.Witnessed, ["ref"] = crime.Ref,
            };
            if (crime.Faction is { } faction) row["faction"] = faction;
            events.Add(row);
        }
        var factions = new JsonArray();
        foreach (var pair in _factions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            factions.Add(new JsonObject
            {
                ["faction"] = pair.Key, ["bounty"] = pair.Value.Bounty, ["nonviolent"] = pair.Value.Nonviolent, ["violent"] = pair.Value.Violent, ["witnessed"] = pair.Value.WitnessedValue, ["unwitnessed"] = pair.Value.UnwitnessedValue,
            });
        }
        var root = new JsonObject { ["version"] = SectionVersion, ["events"] = events, ["factions"] = factions };
        if (!CrimeFactions.IsEmpty) root["crimeFactions"] = CrimeFactions.ToJson();
        return root;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var events = new List<CrimeEvent>();
        var factions = new Dictionary<string, FactionCrime>(StringComparer.OrdinalIgnoreCase);
        var overrides = new CrimeFactionOverrides();
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = ParseRoot(payload);
                events = ReadEvents(root);
                factions = ReadFactions(root);
                if (root["crimeFactions"] is { } rows) overrides.LoadJson(rows);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { throw new FormatException("crime ledger is malformed", ex); }
        }
        _events.Clear();
        _events.AddRange(events.Count > MaxEvents ? events.Skip(events.Count - MaxEvents) : events);
        _factions.Clear();
        foreach (var (faction, crime) in factions) _factions[faction] = crime;
        CrimeFactions.ReplaceWith(overrides);
    }

    private static JsonObject ParseRoot(byte[] payload)
    {
        var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("crime ledger is not an object");
        if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported crime ledger version");
        return root;
    }

    private static CrimeEvent ReadEvent(JsonNode? node)
    {
        if (node is not JsonObject obj) throw new FormatException("crime event row is malformed");
        var owner = (string?)obj["owner"];
        var item = (string?)obj["item"];
        var count = (int?)obj["count"];
        var value = (int?)obj["value"];
        var witnessed = (bool?)obj["witnessed"];
        if (!Enum.TryParse<CrimeKind>((string?)obj["kind"], out var kind) || !Enum.IsDefined(kind)
            || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(item)
            || count is not > 0 || value is not >= 0 || witnessed is null)
            throw new FormatException("crime event row is malformed");
        var faction = (string?)obj["faction"];
        return new CrimeEvent(kind, owner, string.IsNullOrWhiteSpace(faction) ? null : faction,
            item, count.Value, value.Value, witnessed.Value, (string?)obj["ref"] ?? "");
    }

    private static List<CrimeEvent> ReadEvents(JsonObject root) =>
        (root["events"] as JsonArray ?? throw new FormatException("crime ledger has no events"))
        .Select(ReadEvent).ToList();

    private static (string Key, FactionCrime Value) ReadFaction(JsonNode? node)
    {
        if (node is not JsonObject obj) throw new FormatException("crime faction row is malformed");
        var name = (string?)obj["faction"];
        var bounty = (int?)obj["bounty"];
        var nonviolent = (int?)obj["nonviolent"];
        var violent = (int?)obj["violent"];
        var witnessed = (int?)obj["witnessed"];
        var unwitnessed = (int?)obj["unwitnessed"];
        var bucketsBad = nonviolent.HasValue != violent.HasValue
            || (nonviolent.HasValue && (nonviolent.Value < 0 || violent.Value < 0
                || Saturate(nonviolent.Value, violent.Value) != bounty));
        if (string.IsNullOrWhiteSpace(name) || bucketsBad
            || bounty is not >= 0 || witnessed is not >= 0 || unwitnessed is not >= 0)
            throw new FormatException("crime faction row is malformed");
        return (name, new FactionCrime(nonviolent ?? bounty.Value, violent ?? 0, witnessed.Value, unwitnessed.Value));
    }

    private static Dictionary<string, FactionCrime> ReadFactions(JsonObject root)
    {
        var array = root["factions"] as JsonArray ?? throw new FormatException("crime ledger has no factions");
        var factions = new Dictionary<string, FactionCrime>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in array)
        {
            var (key, value) = ReadFaction(node);
            factions[key] = value;
        }
        return factions;
    }
}

public static class CrimeAlarm
{
    public static string? NearestMember(CrimeLedger ledger, Func<string, bool> isMember)
    {
        try { return ledger.Witnesses?.Candidates().Where(c => c.Alive && c.Distance <= c.SightRange && isMember(c.Ref)).MinBy(c => c.Distance)?.Ref; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GardenLog.Warn($"[Crime] faction alarm could not pick a witness: {ex.Message}");
            return null;
        }
    }

    public static GuardAlarmPlan Alarm(CrimeLedger ledger, string faction, string playerRefKey, CrimeKind kind, Action<string> engage)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(faction);
        ArgumentNullException.ThrowIfNull(engage);
        var plan = ledger.GuardAlarm(faction, kind);
        foreach (var refKey in plan.AlarmedRefs)
            if (!string.Equals(refKey, playerRefKey, StringComparison.OrdinalIgnoreCase)) engage(refKey);
        return plan;
    }
}

public static class TrespassReports
{
    public static CrimeEvent? Report(CrimeLedger ledger, ActivationTarget target, Func<ActivationTarget, bool> allows)
    {
        if (string.IsNullOrWhiteSpace(target.Owner) || target.OwnerNoCrime || string.IsNullOrWhiteSpace(target.BaseKey)) return null;
        var prior = ledger.Events.Where(crime => crime.Kind == CrimeKind.Trespass && string.Equals(crime.Ref, target.RefKey, StringComparison.OrdinalIgnoreCase)).ToList();
        if (prior.Any(crime => crime.Witnessed)) return null;
        if (allows(target)) return null;
        if (prior.Count > 0 && !ledger.Seen(CrimeKind.Trespass)) return null;
        return ledger.Report(CrimeKind.Trespass, target.Owner, target.BaseKey, 1, target.RefKey, witnessed: false);
    }
}
