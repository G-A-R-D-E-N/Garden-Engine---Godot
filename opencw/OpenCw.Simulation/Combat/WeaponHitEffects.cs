using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
using ConditionFunctions = global::Radicle.Interop.ConditionFunctions;
using FormKey = global::Radicle.Interop.FormKey;
using RecipeCondition = global::Radicle.Interop.RecipeCondition;

namespace OpenCommonwealth.Services.Combat;

public sealed record HitSubject(double? HealthFraction, Func<IReadOnlyCollection<FormKey>?> Keywords);

public static class WeaponHitEffects
{
    private const string Owner = "Player";
    private const string Target = "Target";

    public static string? ImpactExplosion(IRecordReader reader, string projectileKey) =>
        ProjectileRecords.Read(reader, projectileKey) is { ExplosionKey: { } explosion } projectile && (projectile.Flags & ProjectileFlagNames.MaskOf(ProjectileFlagNames.Explosive)) != 0
            ? explosion
            : null;

    public static void ApplyOnHit(EffectApplier applier, IEffectTarget target, IRecordReader reader, IEnumerable<string> enchantments, Func<DamageType, double, double> mitigate)
    {
        var records = new RecordMagicEffects(reader);
        foreach (var effect in Effects(reader, enchantments))
        {
            if (HazardDamage.Refusal(effect, records) is not null || records.Of(effect.EffectId) is not { } info) continue;
            var magnitude = effect.Magnitude;
            if (info.ResistActorValue is { } resist)
            {
                if (DamageResistanceCurve.TypeOfResist(resist) is not { } type) continue;
                magnitude = mitigate(type, magnitude);
            }
            applier.Apply(target, new EffectSpec(info.ActorValue, EffectKind.Damage, magnitude * Math.Max(1, effect.Duration), effect.Duration));
        }
    }

    public static double DamageMultiplier(IRecordReader reader, WeaponInfo weapon, HitSubject owner, HitSubject target)
    {
        var perks = Effects(reader, weapon.Links.Enchantments)
            .Where(effect => !effect.Conditional)
            .Select(effect => SceneRecordAccess.TryParseKey(reader.Scalar(effect.EffectId, "MGEF\\PerkToApply"), out var perk) ? new HeldPerk(perk, 1) : null)
            .OfType<HeldPerk>()
            .ToArray();
        var damage = weapon.BaseDamage + weapon.AmmoDamage + weapon.TypedDamage;
        if (perks.Length == 0 || damage <= 0) return 1;
        var evaluator = new PerkEntryPointEvaluator(
            _ => perks,
            reader.PerkEntryPoints,
            (subject, conditions) => Holds(conditions, subject == Owner ? owner : target, subject == Owner ? weapon : null),
            (_, actorValue) => ActorValueOf(weapon, actorValue));
        return evaluator.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, Owner, damage, Target).Value / damage;
    }

    private static IEnumerable<ConsumableEffect> Effects(IRecordReader reader, IEnumerable<string> enchantments) =>
        enchantments.SelectMany(enchantment => new RecordAlchEffects(reader).ReadSpell(enchantment) ?? []);

    private static double? ActorValueOf(WeaponInfo weapon, string actorValue)
    {
        var amounts = weapon.Links.ActorValues.Where(entry => string.Equals(entry.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)).ToArray();
        return amounts.Length == 0 ? null : amounts.Sum(entry => entry.Amount);
    }

    private static bool? Holds(IReadOnlyList<RecipeCondition> conditions, HitSubject subject, WeaponInfo? worn)
    {
        var rows = conditions.Select(RecordCondition.From).ToArray();
        var rules = rows.Select(c => new global::OpenCommonwealth.Services.Conditions.CtdaRule(c.Row.FlagsByte, c.Row.ComparisonRaw, c.Row.Function, c.Row.RunOn, c.Row.Reference)).ToArray();
        var inputs = rows.Select((c, i) => c.Row.RunOn == 0 && Value(c, subject, worn) is { } value
            ? global::OpenCommonwealth.Services.Conditions.CtdaEvaluator.Input(rules[i], value, () => null)
            : global::OpenCommonwealth.Services.Conditions.CtdaEvaluator.Unknown).ToArray();
        return global::OpenCommonwealth.Services.Conditions.CtdaEvaluator.Evaluate(rules, inputs).Verdict switch
        {
            global::OpenCommonwealth.Services.Conditions.CtdaVerdict.True => true,
            global::OpenCommonwealth.Services.Conditions.CtdaVerdict.False => false,
            _ => null,
        };
    }

    private static double? Value(RecordCondition c, HitSubject subject, WeaponInfo? worn)
    {
        if (c.Row.Function == ConditionFunctions.Id("GetHealthPercentage")) return subject.HealthFraction;
        if (c.Param1 is not { } keyword) return null;
        if (c.Row.Function == ConditionFunctions.Id("WornHasKeyword"))
            return worn is null ? null : worn.Links.Keywords.Contains(keyword.ToString(), StringComparer.OrdinalIgnoreCase) ? 1 : 0;
        if (c.Row.Function == ConditionFunctions.Id("HasKeyword"))
            return subject.Keywords() is { } keywords ? keywords.Contains(keyword) ? 1 : 0 : null;
        return null;
    }
}

public static class WeaponDamageChannels
{
    public const ushort DamageTypeValuesProperty = 77;

    public static IReadOnlyList<WeaponTypedDamage> Read(IRecordReader reader, string weaponKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var suffix = "";
        var types = reader.List(weaponKey, "WEAP\\DamageType");
        if (types is not { Count: > 0 })
        {
            suffix = "WithCurve";
            types = reader.List(weaponKey, "WEAP\\DamageType" + suffix);
        }
        if (types is not { Count: > 0 }) return [];
        var amounts = reader.List(weaponKey, "WEAP\\DamageAmount" + suffix);
        var rows = new List<WeaponTypedDamage>(types.Count);
        for (var i = 0; i < types.Count && i < amounts?.Count; i++)
            if (RecordRows.Format(types[i]) is { } type
                && double.TryParse(amounts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount) && amount > 0)
                rows.Add(new WeaponTypedDamage(type, amount));
        return rows;
    }

    public static WeaponInfo Modded(WeaponInfo info, IEnumerable<OmodPropertyEntry> rows)
    {
        Dictionary<string, double>? typed = null;
        foreach (var row in rows)
        {
            if (row.Property != DamageTypeValuesProperty || row.Value1Form is not { } form || row.FloatValue is not { } value || !float.IsFinite(value)) continue;
            typed ??= info.Typed.GroupBy(entry => entry.TypeKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Amount), StringComparer.OrdinalIgnoreCase);
            var key = RecordKey.Format(form);
            var current = typed.GetValueOrDefault(key);
            typed[key] = row.FunctionType switch { 0 => value, 1 => current * (1 + value), 2 => current + value, _ => current };
        }
        return typed is null ? info : info with { Typed = typed.Where(entry => entry.Value > 0).Select(entry => new WeaponTypedDamage(entry.Key, entry.Value)).ToList() };
    }

    public static IReadOnlyDictionary<string, DamageType> Types(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var types = new Dictionary<string, DamageType>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in reader.Winners("DMGT"))
            if (TypeOf(reader, key) is { } type)
                types[key] = type;
        return types;
    }

    private static DamageType? TypeOf(IRecordReader reader, string damageType) =>
        ResistOf(reader, damageType) is { } resist ? DamageResistanceCurve.TypeOfResist(reader.EditorId(resist)) : null;

    private static string? ResistOf(IRecordReader reader, string damageType)
    {
        if (RadicleRecordReader.TryGetEnvironment(reader) is not { } env) return reader.Scalar(damageType, "DMGT\\ActorValue");
        return RecordKey.TryParse(damageType, out var plugin, out var local) && env.Winner(new FormKey(plugin, local)) is { } record
            && env.DamageTypeActorValue(record) is { } actorValue ? RecordKey.Format(actorValue) : null;
    }

    public static IReadOnlyList<TypedDamageChannel>? Of(double ballistic, IReadOnlyList<WeaponTypedDamage> typed, IReadOnlyDictionary<string, DamageType> types)
    {
        var channels = new List<TypedDamageChannel>(typed.Count + 1);
        if (ballistic > 0) channels.Add(new TypedDamageChannel(DamageType.Ballistic, ballistic));
        channels.AddRange(typed.Select(entry => new TypedDamageChannel(types.GetValueOrDefault(entry.TypeKey, DamageType.Ballistic), entry.Amount)));
        // Invariant: one channel per type; resistance depends on the channel's total.
        return channels.GroupBy(channel => channel.Type).Select(group => new TypedDamageChannel(group.Key, group.Sum(channel => channel.Amount))).ToList();
    }
}
