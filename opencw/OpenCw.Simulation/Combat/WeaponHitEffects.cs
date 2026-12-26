using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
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

    public static string? ImpactExplosion(IRecordReader reader, WeaponInfo weapon)
    {
        var projectile = weapon.ProjectileKey
            ?? (weapon.AmmoKey is { Length: > 0 } ammo && reader.Signature(ammo) == "AMMO" ? reader.Scalar(ammo, "AMMO\\Projectile") : null);
        return string.IsNullOrEmpty(projectile) ? null : ImpactExplosion(reader, projectile);
    }

    public static bool ApplyOnHit(EffectApplier applier, IEffectTarget target, IRecordReader reader, IEnumerable<string> enchantments, Func<DamageType, double, double>? mitigate,
        Action<MagicEffectActionEvent>? onSpecialEffect = null)
    {
        if (target is PlayerVitalsTarget player)
        {
            target = player.Unresisted();
            mitigate ??= player.Resisted;
        }
        var records = new RecordMagicEffects(reader);
        var saved = target as PlayerVitalsTarget;
        var before = saved?.Health;
        var affected = false;
        foreach (var (source, effect) in enchantments.SelectMany(key => Effects(reader, [key]).Select(row => (key, row))))
        {
            if (effect.Conditional || records.Of(effect.EffectId) is not { } info) continue;
            if (info.Conditions != 0 && !effect.ConditionsMet) continue;
            var hostile = (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0;
            if (MagicEffectArchetypes.IsStateArchetype(info.Archetype) || MagicEffectArchetypes.IsActionArchetype(info.Archetype)
                || info.Archetype == MagicEffectKind.Script)
            {
                if (onSpecialEffect is not null)
                {
                    onSpecialEffect(new MagicEffectActionEvent(source, effect.EffectId, info.Archetype, effect.Magnitude, effect.Duration, hostile, VitalsEffects.IsPainless(info.Flags), info.AssociatedItemKey, info.ActorValueName));
                    affected = true;
                }
                continue;
            }
            if (info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.DualValueModifier)) continue;
            if (!double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) continue;
            if (info.ActorValue is not (TrackedActorValue.Health or TrackedActorValue.Rads or TrackedActorValue.ActionPoints)) continue;
            var magnitude = effect.Magnitude;
            DamageType? unmitigated = null;
            if (hostile && info.ResistActorValue is { } resist)
            {
                if (DamageResistanceCurve.TypeOfResist(resist) is not { } type) continue;
                if (mitigate is null) unmitigated = type;
                else magnitude = mitigate(type, magnitude);
            }
            var total = magnitude * Math.Max(1, effect.Duration);
            var effectKind = hostile ? EffectKind.Damage : EffectKind.Restore;
            var taken = effect.Duration > 0 && hostile && saved is not null
                ? saved.QueueDose(info.ActorValue, total, effect.Duration, source, effect.EffectId)
                : applier.Apply(target, new EffectSpec(info.ActorValue, effectKind, total, effect.Duration) { Resist = unmitigated }).Accepted;
            affected |= taken && info.ActorValue == TrackedActorValue.Health;
        }
        return affected || saved?.Health < before;
    }

    public static double DamageMultiplier(IRecordReader reader, WeaponInfo weapon, HitSubject owner, HitSubject target, string? weaponKey = null)
    {
        var perks = Held(Perks(reader, weapon.Links.Enchantments));
        var damage = weapon.BaseDamage + weapon.AmmoDamage + weapon.TypedDamage;
        if (perks.Length == 0 || damage <= 0) return 1;
        var evaluator = new PerkEntryPointEvaluator(
            _ => perks,
            reader.PerkEntryPoints,
            (subject, conditions) => Holds(conditions, subject == Owner ? owner : target, subject == Owner ? weapon : null),
            (_, actorValue) => ActorValueOf(weapon, actorValue))
        {
            WeaponFacts = () => new WeaponConditionFacts(weaponKey, weapon.Links.Keywords),
        };
        return evaluator.Apply(PerkEntryPointEvaluator.ModWeaponAttackDamage, Owner, damage, Target).Value / damage;
    }

    public static IReadOnlyList<string> Perks(IRecordReader reader, IEnumerable<string> enchantments) =>
        Effects(reader, enchantments)
            .Where(effect => !effect.Conditional)
            .Select(effect => reader.Scalar(effect.EffectId, "MGEF\\PerkToApply"))
            .Where(perk => SceneRecordAccess.TryParseKey(perk, out _))
            .Select(perk => perk!)
            .ToArray();

    public static double IncomingDamage(IRecordReader reader, IReadOnlyList<string> perks, double damage, IConditionFacts owner, HitSubject attacker,
        Func<string, double?>? ownerValue = null)
    {
        var held = Held(perks);
        if (held.Length == 0) return damage;
        var evaluator = new PerkEntryPointEvaluator(
            _ => held,
            reader.PerkEntryPoints,
            (subject, conditions) => PerkEntryPointEvaluator.Holds(conditions, subject == Owner ? owner : new HitSubjectFacts(attacker, null)),
            (_, actorValue) => reader.EditorId(actorValue) is { } editorId ? ownerValue?.Invoke(editorId) : null);
        var taken = evaluator.IncomingDamage(Owner, damage, Target);
        return taken >= 0 ? taken : damage;
    }

    public static IConditionFacts Facts(HitSubject subject) => new HitSubjectFacts(subject, null);

    private static HeldPerk[] Held(IEnumerable<string> perks) =>
        perks.Select(perk => SceneRecordAccess.TryParseKey(perk, out var key) ? new HeldPerk(key, 1) : null)
            .OfType<HeldPerk>()
            .ToArray();

    private static IEnumerable<ConsumableEffect> Effects(IRecordReader reader, IEnumerable<string> enchantments) =>
        enchantments.SelectMany(enchantment => new RecordAlchEffects(reader).ReadSpell(enchantment) ?? []);

    private static double? ActorValueOf(WeaponInfo weapon, string actorValue)
    {
        var amounts = weapon.Links.ActorValues.Where(entry => string.Equals(entry.ActorValue, actorValue, StringComparison.OrdinalIgnoreCase)).ToArray();
        return amounts.Length == 0 ? null : amounts.Sum(entry => entry.Amount);
    }

    private static bool? Holds(IReadOnlyList<RecipeCondition> conditions, HitSubject subject, WeaponInfo? worn) =>
        PerkEntryPointEvaluator.Holds(conditions, new HitSubjectFacts(subject, worn));

    private sealed class HitSubjectFacts(HitSubject subject, WeaponInfo? worn) : IConditionFacts
    {
        public double? HealthFraction => subject.HealthFraction;

        public bool? HasKeyword(FormKey keyword) => subject.Keywords() is { } keywords ? keywords.Contains(keyword) : null;

        public bool? WornHasKeyword(FormKey keyword) => worn?.Links.Keywords.Contains(keyword.ToString(), StringComparer.OrdinalIgnoreCase);
    }
}

public static class WeaponDamageChannels
{
    public const ushort DamageTypeValuesProperty = 77;

    public static bool TryReadFor(IRecordReader? reader, string? weaponKey, out IReadOnlyList<WeaponTypedDamage>? typed)
    {
        typed = null;
        if (string.IsNullOrEmpty(weaponKey)) return true;
        if (reader is null) return false;
        var failures = reader.FailureCount;
        if (reader.Signature(weaponKey) != "WEAP") return false;
        var rows = Read(reader, weaponKey);
        if (reader.FailureCount != failures) return false;
        typed = rows;
        return true;
    }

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

    public static IReadOnlyList<WeaponTypedDamage> Apply(IReadOnlyList<WeaponTypedDamage> current, IEnumerable<OmodPropertyEntry> rows, int rank = 1)
    {
        Dictionary<string, double>? baseTotals = null;
        Dictionary<string, double>? typed = null;
        foreach (var row in rows)
        {
            if (row.Property != DamageTypeValuesProperty || row.Value1Form is not { } form) continue;
            if (typed is null)
            {
                baseTotals = current.GroupBy(entry => entry.TypeKey, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Amount), StringComparer.OrdinalIgnoreCase);
                typed = new Dictionary<string, double>(baseTotals, StringComparer.OrdinalIgnoreCase);
            }
            var key = RecordKey.Format(form);
            var existing = typed.GetValueOrDefault(key);
            var baseAmount = baseTotals!.GetValueOrDefault(key);
            typed[key] = ObjectModMath.ApplyNumeric(existing, baseAmount, row, rank);
        }
        return typed is null ? current : typed.Where(entry => entry.Value > 0).Select(entry => new WeaponTypedDamage(entry.Key, entry.Value)).ToList();
    }

    public static WeaponInfo Modded(WeaponInfo info, IEnumerable<OmodPropertyEntry> rows)
    {
        var applied = Apply(info.Typed, rows);
        return ReferenceEquals(applied, info.Typed) ? info : info with { Typed = applied };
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

    internal static DamageType? TypeOf(IRecordReader reader, string damageType) =>
        reader.DamageTypeActorValue(damageType) is { } resist ? DamageResistanceCurve.TypeOfResist(reader.EditorId(resist)) : null;

    public static IReadOnlyList<TypedDamageChannel>? Of(double ballistic, IReadOnlyList<WeaponTypedDamage> typed, IReadOnlyDictionary<string, DamageType> types)
    {
        var channels = new List<TypedDamageChannel>(typed.Count + 1);
        if (ballistic > 0) channels.Add(new TypedDamageChannel(DamageType.Ballistic, ballistic));
        channels.AddRange(typed.Select(entry => new TypedDamageChannel(types.GetValueOrDefault(entry.TypeKey, DamageType.Ballistic), entry.Amount)));
        // Invariant: one channel per type; resistance depends on the channel's total.
        return channels.GroupBy(channel => channel.Type).Select(group => new TypedDamageChannel(group.Key, group.Sum(channel => channel.Amount))).ToList();
    }
}
