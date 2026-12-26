using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Interaction;

public enum AffinityThreshold
{
    Hated = -1000,
    Disliked = -500,
    Neutral = 0,
    Liked = 500,
    Admired = 750,
    Idolized = 1000,
}

public enum AffinityReaction
{
    Neutral = 0,
    Hate = -2,
    Dislike = -1,
    Like = 1,
    Love = 2,
}

public sealed record AffinityEventResult(
    string CompanionRefKey,
    string EventId,
    AffinityReaction Reaction,
    double PreviousAffinity,
    double NewAffinity,
    AffinityThreshold PreviousThreshold,
    AffinityThreshold NewThreshold,
    bool ThresholdCrossed,
    string? GrantedPerkId,
    bool BlockedByCooldown = false);

public sealed record CompanionAffinityProfile(
    IReadOnlyDictionary<string, AffinityReaction> Preferences,
    string? IdolizedPerkId = null,
    IReadOnlyDictionary<string, double>? CustomWeights = null);

public sealed class CompanionAffinityStore
{
    public const string SectionName = "companion.affinity.json";
    public const string EventLockpick = "Lockpick";
    public const string EventHack = "Hack";
    public const string EventCraftMod = "CraftMod";
    public const string EventHealTeammate = "HealTeammate";
    public const string EventTheft = "Theft";
    public const string EventAttack = "Attack";
    public const string EventMurder = "Murder";
    public const double MinAffinity = -1000.0;
    public const double MaxAffinity = 1000.0;
    public const double DefaultCooldownGameHours = 2.0;
    public const double DefaultHateDelta = -35.0;
    public const double DefaultDislikeDelta = -7.5;
    public const double DefaultLikeDelta = 15.0;
    public const double DefaultLoveDelta = 35.0;

    private sealed class Entry
    {
        public double Affinity;
        public HashSet<AffinityThreshold> Reached { get; } = [];
        public Dictionary<string, double> Cooldowns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? GrantedPerkId;
        public bool Romanced;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CompanionAffinityProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public static CompanionAffinityStore Current { get; } = new();

    public event Action<AffinityEventResult>? EventProcessed;

    public event Action<string, AffinityThreshold, AffinityThreshold>? ThresholdCrossed;

    public bool IsEmpty => _entries.Count == 0;

    public static AffinityThreshold ThresholdOf(double affinity)
    {
        if (!double.IsFinite(affinity)) return AffinityThreshold.Neutral;
        if (affinity >= (double)AffinityThreshold.Idolized) return AffinityThreshold.Idolized;
        if (affinity >= (double)AffinityThreshold.Admired) return AffinityThreshold.Admired;
        if (affinity >= (double)AffinityThreshold.Liked) return AffinityThreshold.Liked;
        if (affinity <= (double)AffinityThreshold.Hated) return AffinityThreshold.Hated;
        if (affinity <= (double)AffinityThreshold.Disliked) return AffinityThreshold.Disliked;
        return AffinityThreshold.Neutral;
    }

    public static double DefaultDelta(AffinityReaction reaction) => reaction switch
    {
        AffinityReaction.Hate => DefaultHateDelta,
        AffinityReaction.Dislike => DefaultDislikeDelta,
        AffinityReaction.Like => DefaultLikeDelta,
        AffinityReaction.Love => DefaultLoveDelta,
        _ => 0.0,
    };

    public static double Clamp(double affinity) =>
        double.IsFinite(affinity) ? Math.Clamp(affinity, MinAffinity, MaxAffinity) : 0.0;

    public bool HasProfile(string companionRefKey) =>
        !string.IsNullOrWhiteSpace(companionRefKey) && _profiles.ContainsKey(companionRefKey);

    public void RegisterProfile(string companionRefKey, CompanionAffinityProfile profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companionRefKey);
        ArgumentNullException.ThrowIfNull(profile);
        _profiles[companionRefKey] = profile;
    }

    public double GetAffinity(string companionRefKey) =>
        !string.IsNullOrWhiteSpace(companionRefKey) && _entries.TryGetValue(companionRefKey, out var entry)
            ? entry.Affinity
            : 0.0;

    public AffinityThreshold GetThreshold(string companionRefKey) => ThresholdOf(GetAffinity(companionRefKey));

    public string? GetGrantedPerk(string companionRefKey) =>
        !string.IsNullOrWhiteSpace(companionRefKey) && _entries.TryGetValue(companionRefKey, out var entry)
            ? entry.GrantedPerkId
            : null;

    public bool HasReached(string companionRefKey, AffinityThreshold threshold) =>
        !string.IsNullOrWhiteSpace(companionRefKey) && _entries.TryGetValue(companionRefKey, out var entry)
            && entry.Reached.Contains(threshold);

    public bool IsRomanced(string companionRefKey) =>
        !string.IsNullOrWhiteSpace(companionRefKey) && _entries.TryGetValue(companionRefKey, out var entry)
            && entry.Romanced;

    public bool SetRomanced(string companionRefKey, bool romanced)
    {
        if (string.IsNullOrWhiteSpace(companionRefKey)) return false;
        var entry = GetOrCreate(companionRefKey);
        entry.Romanced = romanced;
        return true;
    }

    public bool HasAnyRomanced(IEnumerable<string> companionRefKeys) =>
        companionRefKeys.Any(IsRomanced);

    public bool SetAffinity(string companionRefKey, double value, Action<string>? grantPerk = null)
    {
        if (string.IsNullOrWhiteSpace(companionRefKey) || !double.IsFinite(value)) return false;
        var clamped = Clamp(value);
        var entry = GetOrCreate(companionRefKey);
        if (Math.Abs(entry.Affinity - clamped) < 1e-9)
        {
            var currentThreshold = ThresholdOf(entry.Affinity);
            return TryGrantIdolizedPerk(companionRefKey, entry, currentThreshold, grantPerk) is not null;
        }
        var previousThreshold = ThresholdOf(entry.Affinity);
        entry.Affinity = clamped;
        var nextThreshold = ThresholdOf(clamped);
        if (nextThreshold != previousThreshold)
        {
            entry.Reached.Add(nextThreshold);
            TryGrantIdolizedPerk(companionRefKey, entry, nextThreshold, grantPerk);
            ThresholdCrossed?.Invoke(companionRefKey, previousThreshold, nextThreshold);
        }
        return true;
    }

    public AffinityEventResult SendAffinityEvent(
        string companionRefKey,
        string eventId,
        double nowGameHours,
        double? cooldownHours = null,
        Action<string>? grantPerk = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(companionRefKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        var entry = GetOrCreate(companionRefKey);
        var prevAffinity = entry.Affinity;
        var prevThreshold = ThresholdOf(prevAffinity);

        if (!_profiles.TryGetValue(companionRefKey, out var profile)
            || !profile.Preferences.TryGetValue(eventId, out var reaction)
            || reaction == AffinityReaction.Neutral)
        {
            return new AffinityEventResult(companionRefKey, eventId, AffinityReaction.Neutral, prevAffinity, prevAffinity, prevThreshold, prevThreshold, false, null);
        }

        if (double.IsFinite(nowGameHours)
            && entry.Cooldowns.TryGetValue(eventId, out var readyAt)
            && nowGameHours < readyAt)
        {
            return new AffinityEventResult(companionRefKey, eventId, reaction, prevAffinity, prevAffinity, prevThreshold, prevThreshold, false, null, BlockedByCooldown: true);
        }

        var delta = profile.CustomWeights is not null && profile.CustomWeights.TryGetValue(eventId, out var custom) && double.IsFinite(custom)
            ? custom
            : DefaultDelta(reaction);
        var nextAffinity = Clamp(prevAffinity + delta);
        entry.Affinity = nextAffinity;

        var cd = cooldownHours is { } specified && double.IsFinite(specified) && specified >= 0.0
            ? specified
            : DefaultCooldownGameHours;
        if (double.IsFinite(nowGameHours) && cd > 0.0)
            entry.Cooldowns[eventId] = nowGameHours + cd;

        var nextThreshold = ThresholdOf(nextAffinity);
        var crossed = nextThreshold != prevThreshold;
        string? grantedPerk = null;
        if (crossed)
        {
            entry.Reached.Add(nextThreshold);
            grantedPerk = TryGrantIdolizedPerk(companionRefKey, entry, nextThreshold, grantPerk);
            ThresholdCrossed?.Invoke(companionRefKey, prevThreshold, nextThreshold);
        }
        else if (nextThreshold == AffinityThreshold.Idolized)
        {
            grantedPerk = TryGrantIdolizedPerk(companionRefKey, entry, nextThreshold, grantPerk);
        }

        var result = new AffinityEventResult(companionRefKey, eventId, reaction, prevAffinity, nextAffinity, prevThreshold, nextThreshold, crossed, grantedPerk);
        EventProcessed?.Invoke(result);
        return result;
    }

    private string? TryGrantIdolizedPerk(string companionRefKey, Entry entry, AffinityThreshold threshold, Action<string>? grantPerk)
    {
        if (threshold != AffinityThreshold.Idolized || !string.IsNullOrEmpty(entry.GrantedPerkId)) return null;
        if (grantPerk is null) return null;
        if (!_profiles.TryGetValue(companionRefKey, out var profile) || string.IsNullOrWhiteSpace(profile.IdolizedPerkId)) return null;
        grantPerk(profile.IdolizedPerkId);
        entry.GrantedPerkId = profile.IdolizedPerkId;
        return profile.IdolizedPerkId;
    }

    private Entry GetOrCreate(string companionRefKey)
    {
        if (!_entries.TryGetValue(companionRefKey, out var entry))
            _entries[companionRefKey] = entry = new Entry();
        return entry;
    }

    public void Clear() => _entries.Clear();

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (_entries.Count == 0) return new Dictionary<string, byte[]>();
        var root = new JsonObject();
        foreach (var key in _entries.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var entry = _entries[key];
            var reached = new JsonArray();
            foreach (var threshold in entry.Reached.OrderBy(t => (int)t))
                reached.Add((int)threshold);
            var cooldowns = new JsonObject();
            foreach (var cd in entry.Cooldowns.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                cooldowns[cd.Key] = cd.Value;
            var row = new JsonObject
            {
                ["affinity"] = entry.Affinity,
                ["reached"] = reached,
                ["cooldowns"] = cooldowns,
            };
            if (!string.IsNullOrEmpty(entry.GrantedPerkId))
                row["perk"] = entry.GrantedPerkId;
            if (entry.Romanced)
                row["romanced"] = true;
            root[key] = row;
        }
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("companion affinity is not an object");
                foreach (var (key, node) in root)
                {
                    if (string.IsNullOrWhiteSpace(key) || node is not JsonObject row)
                        throw new FormatException("companion affinity row is malformed");
                    var affinity = row["affinity"]?.GetValue<double>() ?? throw new FormatException("companion affinity has no value");
                    if (!double.IsFinite(affinity)) throw new FormatException("companion affinity is not finite");
                    var entry = new Entry { Affinity = Clamp(affinity) };
                    if (row.TryGetPropertyValue("romanced", out var romancedNode) && romancedNode is not null)
                        entry.Romanced = romancedNode.GetValue<bool>();
                    if (row.TryGetPropertyValue("reached", out var reachedNode))
                    {
                        if (reachedNode is not JsonArray reached)
                            throw new FormatException("companion affinity threshold history is malformed");
                        foreach (var item in reached)
                        {
                            var raw = item?.GetValue<int>() ?? throw new FormatException("companion affinity threshold is malformed");
                            if (Enum.IsDefined(typeof(AffinityThreshold), raw))
                                entry.Reached.Add((AffinityThreshold)raw);
                        }
                    }
                    if (row.TryGetPropertyValue("cooldowns", out var cooldownsNode))
                    {
                        if (cooldownsNode is not JsonObject cooldowns)
                            throw new FormatException("companion affinity cooldowns are malformed");
                        foreach (var (eventId, readyNode) in cooldowns)
                        {
                            var ready = readyNode?.GetValue<double>() ?? throw new FormatException("companion affinity cooldown is malformed");
                            if (!string.IsNullOrWhiteSpace(eventId) && double.IsFinite(ready))
                                entry.Cooldowns[eventId] = ready;
                        }
                    }
                    if (row.TryGetPropertyValue("perk", out var perkNode))
                        entry.GrantedPerkId = perkNode?.GetValue<string>() ?? throw new FormatException("companion affinity perk is malformed");
                    loaded[key] = entry;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("companion affinity is malformed", ex);
            }
        }
        _entries.Clear();
        foreach (var (key, entry) in loaded)
            _entries[key] = entry;
    }
}
