using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Destruction;

public sealed record DestructionStep(double Health, bool Destroyed, int OldCount, int NewCount, IReadOnlyList<int> Reached, int? SelfDamage);

public static class DestructionRules
{
    private const double Rounding = 1e-6;

    public static double Mitigate(DestructibleData data, double damage, DamageType type)
    {
        ArgumentNullException.ThrowIfNull(data);
        foreach (var resistance in data.Resistances)
            if (resistance.Type == type)
                damage *= 1 - Math.Min(resistance.Percent / 100, 1);
        return damage;
    }

    public static int Percent(double health, double maxHealth) =>
        health <= 0 || maxHealth <= 0 ? 0 : Math.Max(1, (int)Math.Ceiling(health * 100 / maxHealth - Rounding));

    public static int StageCount(DestructibleData data, double? health, double maxHealth)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (health is not { } current) return 0;
        var percent = Percent(current, maxHealth);
        for (var i = 0; i < data.Stages.Count; i++)
            if (data.Stages[i].HealthPercent < percent)
                return i;
        return data.Stages.Count;
    }

    public static int SelfDamageAt(DestructibleData data, double? health, double maxHealth)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (health is not > 0) return 0;
        var count = StageCount(data, health, maxHealth);
        return count > 0 ? data.Stages[count - 1].SelfDamagePerSecond : 0;
    }

    public static int StageIndexAt(DestructibleData data, double? health, double maxHealth)
    {
        ArgumentNullException.ThrowIfNull(data);
        for (var i = StageCount(data, health, maxHealth) - 1; i >= 0; i--)
            if (data.Stages[i].Index != 0)
                return data.Stages[i].Index;
        return 0;
    }

    public static bool TryParseDamageStageNodeName(string? name, out int stageIndex)
    {
        stageIndex = -1;
        if (string.IsNullOrWhiteSpace(name)) return false;
        ReadOnlySpan<string> prefixes = ["damagestage", "destructionstage", "dmgstage", "stage_"];
        var trimmed = name.Trim();
        foreach (var prefix in prefixes)
        {
            var idx = trimmed.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var start = idx + prefix.Length;
            while (start < trimmed.Length && (trimmed[start] == ':' || trimmed[start] == '_' || trimmed[start] == '-' || trimmed[start] == ' '))
                start++;
            var end = start;
            while (end < trimmed.Length && char.IsDigit(trimmed[end])) end++;
            if (end > start && int.TryParse(trimmed.AsSpan(start, end - start), out var parsed) && parsed >= 0)
            {
                stageIndex = parsed;
                return true;
            }
        }
        return false;
    }

    public static bool IsBlastNodeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("Blast", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Explode", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Explosion", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> ParseDebrisModels(IReadOnlyList<Radicle.Interop.Subrecord> subrecords)
    {
        var models = new List<string>();
        if (subrecords is null) return models;
        foreach (var sub in subrecords)
        {
            if (sub.Signature != "DATA" || sub.Bytes.Length < 2) continue;
            var end = Array.IndexOf(sub.Bytes, (byte)0, 1);
            var len = end < 0 ? sub.Bytes.Length - 1 : end - 1;
            if (len <= 0) continue;
            var text = System.Text.Encoding.Latin1.GetString(sub.Bytes, 1, len).Trim();
            if (text.Length > 0 && text.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
                models.Add(text);
        }
        return models;
    }

    public static DestructionStep? Damage(DestructibleData data, double maxHealth, double? storedHealth, double damage,
        bool bypass, bool destroyed, double? actorHealth = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!(damage > 0) || !(maxHealth > 0) || (!bypass && destroyed)) return null;
        var current = storedHealth ?? maxHealth;
        if (!(current > 0)) return null;
        var oldPercent = Percent(current, maxHealth);
        var oldCount = StageCount(data, storedHealth, maxHealth);
        if (!bypass && Ignores(data, oldCount)) return null;
        var health = Math.Max(0, actorHealth ?? current - damage);
        var newPercent = Percent(health, maxHealth);
        var reached = new List<int>();
        for (var i = 0; i < data.Stages.Count; i++)
        {
            var stage = data.Stages[i];
            if (!(oldPercent > stage.HealthPercent && stage.HealthPercent >= newPercent)) continue;
            reached.Add(i);
            if (!stage.Has(DestructionStageFlags.CapDamage) && (bypass || !Ignores(data, i + 1))) continue;
            health = maxHealth * stage.HealthPercent / 100;
            break;
        }
        var nowDestroyed = destroyed || health <= 0;
        foreach (var i in reached) nowDestroyed |= data.Stages[i].Has(DestructionStageFlags.Destroy);
        int? selfDamage = reached.Count == 0 ? null : health > 0 ? data.Stages[reached[^1]].SelfDamagePerSecond : 0;
        var newCount = reached.Count == 0 ? oldCount : Math.Max(oldCount, reached[^1] + 1);
        return new DestructionStep(health, nowDestroyed, oldCount, newCount, reached, selfDamage);
    }

    private static bool Ignores(DestructibleData data, int position) =>
        position < data.Stages.Count && data.Stages[position].Has(DestructionStageFlags.IgnoreExternalDamage);
}
