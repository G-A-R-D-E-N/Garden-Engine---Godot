namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.PipBoy;
using global::OpenCommonwealth.Services.Ui.Records;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;

public static class WornEnchantments
{
    public const string EnchantmentPath = "ARMO\\Enchantment";
    public const ushort EnchantmentsProperty = 0;
    public const ushort ActorValuesProperty = 10;
    public const string EffectTag = "worn:";

    public static IReadOnlyDictionary<string, double> Read(IRecordReader reader, IMagicEffectRecords magic, IEnumerable<EquippedArmor> worn,
        Func<string, IReadOnlyList<ConsumableEffect>?>? passing = null)
    {
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var spells = new RecordAlchEffects(reader);
        foreach (var piece in worn)
        {
            var enchantments = new List<string>();
            if (RecordKey.TryParse(reader.Scalar(piece.Id, EnchantmentPath), out var plugin, out var local) && local != 0)
                enchantments.Add(RecordKey.Format(plugin, local));
            var modValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in piece.State.Mods.SelectMany(mod => reader.OmodProperties(mod) ?? []))
                ApplyModRow(reader, row, enchantments, modValues);
            foreach (var (actorValue, amount) in modValues)
                AddName(totals, actorValue, amount);
            foreach (var effect in enchantments.SelectMany(id => (passing is null ? spells.ReadSpell(id) : passing(id)) ?? []))
                ApplyEffect(effect, magic, totals, passing is not null);
        }
        return totals;
    }

    public static void Apply(PlayerVitals vitals, IReadOnlyDictionary<string, double> bonuses)
    {
        ArgumentNullException.ThrowIfNull(vitals);
        if (bonuses.Count == 0)
        {
            bool hasWorn = false;
            var buffs = vitals.Buffs;
            for (int i = 0; i < buffs.Count; i++)
            {
                if (buffs[i].Effect.StartsWith(EffectTag, StringComparison.Ordinal))
                {
                    hasWorn = true;
                    break;
                }
            }
            if (!hasWorn) return;
        }
        var worn = vitals.Buffs.Where(buff => buff.Effect.StartsWith(EffectTag, StringComparison.Ordinal)).ToList();
        var held = worn.Select(buff => buff.Effect).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fresh = new List<(string ActorValue, double Amount, string Tag)>();
        foreach (var (actorValue, amount) in bonuses)
        {
            var tag = EffectTag + actorValue + "=" + amount.ToString("R", CultureInfo.InvariantCulture);
            wanted.Add(tag);
            if (!held.Contains(tag)) fresh.Add((actorValue, amount, tag));
        }
        var stale = worn.Where(buff => !wanted.Contains(buff.Effect)).ToList();
        // Order: the maximum must never dip below its final value between these steps, or current health is lost.
        Add(fresh.Where(row => row.Amount > 0));
        vitals.DispelEffects(stale.Where(buff => buff.Amount < 0).Select(buff => buff.Effect));
        Add(fresh.Where(row => row.Amount < 0));
        vitals.DispelEffects(stale.Where(buff => buff.Amount > 0).Select(buff => buff.Effect));

        void Add(IEnumerable<(string ActorValue, double Amount, string Tag)> rows)
        {
            foreach (var row in rows) vitals.AddBuffFromEffect(row.ActorValue, row.Amount, int.MaxValue, "", row.Tag);
        }
    }

    private static void ApplyModRow(IRecordReader reader, OmodPropertyEntry row, List<string> enchantments, Dictionary<string, double> values)
    {
        if (row.Form is not { } form) return;
        var key = form.ToString();
        if (row.Property == EnchantmentsProperty)
        {
            if (row.FunctionType == 0)
            {
                enchantments.Clear();
                enchantments.Add(key);
            }
            else if (row.FunctionType == 1) enchantments.RemoveAll(held => string.Equals(held, key, StringComparison.OrdinalIgnoreCase));
            else enchantments.Add(key);
        }
        else if (row.Property == ActorValuesProperty
            && reader.EditorId(key) is { Length: > 0 } actorValue
            && !string.Equals(actorValue, nameof(TrackedActorValue.Rads), StringComparison.OrdinalIgnoreCase)
            && (row.FloatValue ?? row.IntValue) is { } amount)
        {
            if (row.FunctionType == 0) values[actorValue] = amount;
            else if (row.FunctionType == 1) values[actorValue] = values.GetValueOrDefault(actorValue) * (1.0 + amount);
            else values[actorValue] = values.GetValueOrDefault(actorValue) + amount;
        }
    }

    private static void ApplyEffect(ConsumableEffect effect, IMagicEffectRecords magic, Dictionary<string, double> totals, bool evaluated)
    {
        if (effect.Conditional || magic.Of(effect.EffectId) is not { } info || !evaluated && info.Conditions != 0) return;
        if ((info.Flags & VitalsEffects.HostileFlag) != 0) return;
        var sign = (info.Flags & VitalsEffects.DetrimentalFlag) != 0 ? -1.0 : 1.0;
        if (info.Archetype is MagicEffectKind.Invisibility or MagicEffectKind.Chameleon or MagicEffectKind.NightEye
            or MagicEffectKind.DetectLife or MagicEffectKind.Light or MagicEffectKind.SlowTime)
        {
            var mag = effect.Magnitude > 0 ? effect.Magnitude : 1.0;
            AddName(totals, info.Archetype.ToString(), sign * mag);
            return;
        }
        if (!(effect.Magnitude > 0)) return;
        if (info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify or MagicEffectKind.DualValueModifier)) return;
        AddName(totals, info.ActorValueName, sign * effect.Magnitude);
        if (info.Archetype == MagicEffectKind.DualValueModifier && info.SecondActorValueEditorId is { Length: > 0 } second)
        {
            var weight = double.IsFinite(info.SecondActorValueWeight) ? info.SecondActorValueWeight : 1.0;
            AddName(totals, second, sign * effect.Magnitude * weight);
        }
    }

    private static void AddName(Dictionary<string, double> totals, string? name, double amount)
    {
        if (string.IsNullOrWhiteSpace(name)
            || string.Equals(name, nameof(TrackedActorValue.Rads), StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, nameof(TrackedActorValue.None), StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, nameof(TrackedActorValue.Untracked), StringComparison.OrdinalIgnoreCase)
            || !double.IsFinite(amount)) return;
        totals[name] = totals.GetValueOrDefault(name) + amount;
    }
}
}
