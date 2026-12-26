using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed record ActiveSettlementAttack(
    string SettlementId,
    double TriggerDay,
    double AttackerStrength,
    double AttackChance);

public sealed record SettlementAttackResolution(
    string SettlementId,
    bool DefendersWin,
    double DefenseScore,
    double AttackerStrength,
    IReadOnlyList<string> DamagedObjectIds);

public sealed class SettlementAttackService
{
    public const double MinAttackChance = 0.02;
    public const double MaxAttackChance = 0.50;
    public const double BaseAttackChance = 0.02;
    public const double ResourceAttackFactor = 0.001;
    public const double DefensePopulationReduction = 0.01;
    public const double DefaultCooldownDays = 7.0;

    private readonly Dictionary<string, ActiveSettlementAttack> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _lastAttackDay = new(StringComparer.OrdinalIgnoreCase);

    public static SettlementAttackService Current { get; } = new();

    public long Revision { get; private set; }

    public static double DailyAttackChance(int food, int water, double defense, int population)
    {
        var resources = Math.Max(0, food) + Math.Max(0, water);
        var protection = Math.Max(0, defense) + Math.Max(0, population);
        var raw = BaseAttackChance + ResourceAttackFactor * resources - DefensePopulationReduction * protection;
        return Math.Clamp(raw, MinAttackChance, MaxAttackChance);
    }

    public bool IsUnderAttack(string settlementId) =>
        !string.IsNullOrWhiteSpace(settlementId) && _active.ContainsKey(settlementId);

    public ActiveSettlementAttack? ActiveOf(string settlementId) =>
        string.IsNullOrWhiteSpace(settlementId) ? null : _active.GetValueOrDefault(settlementId);

    public double? LastAttackDayOf(string settlementId) =>
        string.IsNullOrWhiteSpace(settlementId) || !_lastAttackDay.TryGetValue(settlementId, out var day) ? null : day;

    public ActiveSettlementAttack? TryTriggerDailyAttack(
        string settlementId,
        int food,
        int water,
        double defense,
        int population,
        double currentDay,
        double roll,
        double cooldownDays = DefaultCooldownDays,
        SettlementLiveStats? stats = null)
    {
        if (string.IsNullOrWhiteSpace(settlementId) || population <= 0 || !double.IsFinite(currentDay) || !double.IsFinite(roll))
            return null;
        if (_active.ContainsKey(settlementId)) return null;
        if (_lastAttackDay.TryGetValue(settlementId, out var previousDay) && currentDay - previousDay < Math.Max(0, cooldownDays))
            return null;
        var chance = DailyAttackChance(food, water, defense, population);
        if (!(roll >= 0 && roll < chance)) return null;
        var attackerStrength = Math.Clamp(Math.Max(0, food) + Math.Max(0, water), 10.0, 100.0);
        var attack = new ActiveSettlementAttack(settlementId, currentDay, attackerStrength, chance);
        _active[settlementId] = attack;
        _lastAttackDay[settlementId] = currentDay;
        Revision++;
        (stats ?? SettlementLiveStats.Current).SetRaiders(settlementId, true);
        return attack;
    }

    public SettlementAttackResolution ResolveOffScreen(
        string settlementId,
        double defense,
        int population,
        double attackerStrength,
        IReadOnlyList<string> resourceObjectIds,
        Random? rng = null,
        SettlementLiveStats? stats = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(settlementId);
        ArgumentNullException.ThrowIfNull(resourceObjectIds);
        var defenseScore = Math.Max(0, defense) + Math.Max(0, population);
        var strength = Math.Max(0, attackerStrength);
        var defendersWin = defenseScore >= strength;
        var damaged = Array.Empty<string>();
        if (!defendersWin && resourceObjectIds.Count > 0)
        {
            var pool = resourceObjectIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (pool.Count > 0)
            {
                var breachRatio = strength > 0 ? Math.Clamp((strength - defenseScore) / strength, 0.1, 1.0) : 0.25;
                var damageCount = Math.Clamp((int)Math.Ceiling(pool.Count * breachRatio), 1, pool.Count);
                var random = rng ?? Random.Shared;
                var picked = new List<string>(damageCount);
                for (var i = 0; i < damageCount && pool.Count > 0; i++)
                {
                    var index = random.Next(pool.Count);
                    picked.Add(pool[index]);
                    pool.RemoveAt(index);
                }
                damaged = picked.ToArray();
            }
        }
        ClearAttack(settlementId, stats);
        return new SettlementAttackResolution(settlementId, defendersWin, defenseScore, strength, damaged);
    }

    public bool ClearAttack(string settlementId, SettlementLiveStats? stats = null)
    {
        if (string.IsNullOrWhiteSpace(settlementId)) return false;
        var removed = _active.Remove(settlementId);
        if (removed) Revision++;
        (stats ?? SettlementLiveStats.Current).SetRaiders(settlementId, false);
        return removed;
    }

    public const string SectionName = "workshop.attacks.json";

    public bool IsEmpty => _active.Count == 0 && _lastAttackDay.Count == 0;

    public void Clear()
    {
        if (IsEmpty) return;
        _active.Clear();
        _lastAttackDay.Clear();
        Revision++;
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var active = new JsonObject();
        foreach (var (id, attack) in _active.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            active[id] = new JsonObject
            {
                ["triggerDay"] = attack.TriggerDay,
                ["attackerStrength"] = attack.AttackerStrength,
                ["attackChance"] = attack.AttackChance,
            };
        }
        var lastDays = new JsonObject();
        foreach (var (id, day) in _lastAttackDay.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            lastDays[id] = day;
        var root = new JsonObject { ["active"] = active, ["lastAttackDay"] = lastDays };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var active = new Dictionary<string, ActiveSettlementAttack>(StringComparer.OrdinalIgnoreCase);
        var lastDays = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                    ?? throw new FormatException("settlement attacks payload is not an object");
                if (root["active"] is not null)
                {
                    var activeObj = root["active"] as JsonObject
                        ?? throw new FormatException("settlement attacks active map is malformed");
                    foreach (var (id, node) in activeObj)
                    {
                        if (string.IsNullOrWhiteSpace(id) || node is not JsonObject row
                            || row["triggerDay"] is not JsonValue td || !td.TryGetValue<double>(out var triggerDay) || !double.IsFinite(triggerDay)
                            || row["attackerStrength"] is not JsonValue st || !st.TryGetValue<double>(out var attackerStrength) || !double.IsFinite(attackerStrength) || attackerStrength < 0
                            || row["attackChance"] is not JsonValue ch || !ch.TryGetValue<double>(out var attackChance) || !double.IsFinite(attackChance) || attackChance < 0)
                            throw new FormatException("settlement active attack entry is malformed");
                        active[id] = new ActiveSettlementAttack(id, triggerDay, attackerStrength, attackChance);
                    }
                }
                if (root["lastAttackDay"] is not null)
                {
                    var lastObj = root["lastAttackDay"] as JsonObject
                        ?? throw new FormatException("settlement attacks lastAttackDay map is malformed");
                    foreach (var (id, node) in lastObj)
                    {
                        if (string.IsNullOrWhiteSpace(id) || node is not JsonValue dv || !dv.TryGetValue<double>(out var day) || !double.IsFinite(day))
                            throw new FormatException("settlement attack day entry is malformed");
                        lastDays[id] = day;
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new FormatException("settlement attacks payload is malformed", ex);
            }
        }
        if (active.Count == _active.Count && lastDays.Count == _lastAttackDay.Count
            && active.All(pair => _active.TryGetValue(pair.Key, out var held) && held == pair.Value)
            && lastDays.All(pair => _lastAttackDay.TryGetValue(pair.Key, out var held) && held == pair.Value))
            return;
        _active.Clear();
        _lastAttackDay.Clear();
        foreach (var pair in active) _active[pair.Key] = pair.Value;
        foreach (var pair in lastDays) _lastAttackDay[pair.Key] = pair.Value;
        Revision++;
    }
}
