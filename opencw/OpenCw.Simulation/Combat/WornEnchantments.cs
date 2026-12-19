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

    public static IReadOnlyDictionary<string, double> Read(IRecordReader reader, IMagicEffectRecords magic, IEnumerable<EquippedArmor> worn)
    {
        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var spells = new RecordAlchEffects(reader);
        foreach (var piece in worn)
        {
            var enchantments = new List<string>();
            if (RecordKey.TryParse(reader.Scalar(piece.Id, EnchantmentPath), out var plugin, out var local) && local != 0)
                enchantments.Add(RecordKey.Format(plugin, local));
            var modValues = new Dictionary<TrackedActorValue, double>();
            foreach (var row in piece.State.Mods.SelectMany(mod => reader.OmodProperties(mod) ?? []))
                ApplyModRow(reader, row, enchantments, modValues);
            foreach (var (actorValue, amount) in modValues)
                Add(totals, actorValue, amount);
            foreach (var effect in enchantments.SelectMany(id => spells.ReadSpell(id) ?? []))
                ApplyEffect(effect, magic, totals);
        }
        return totals;
    }

    public static void Apply(PlayerVitals vitals, IReadOnlyDictionary<string, double> bonuses)
    {
        ArgumentNullException.ThrowIfNull(vitals);
        var held = vitals.Buffs.Select(buff => buff.Effect).Where(effect => effect.StartsWith(EffectTag, StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (actorValue, amount) in bonuses)
        {
            var tag = EffectTag + actorValue + "=" + amount.ToString("R", CultureInfo.InvariantCulture);
            wanted.Add(tag);
            if (!held.Contains(tag)) vitals.AddBuffFromEffect(actorValue, amount, int.MaxValue, "", tag);
        }
        vitals.DispelEffects(held.Where(tag => !wanted.Contains(tag)));
    }

    private static void ApplyModRow(IRecordReader reader, OmodPropertyEntry row, List<string> enchantments, Dictionary<TrackedActorValue, double> values)
    {
        if (row.Form is not { } form) return;
        var key = form.ToString();
        if (row.Property == EnchantmentsProperty)
        {
            if (row.FunctionType == 1) enchantments.RemoveAll(held => string.Equals(held, key, StringComparison.OrdinalIgnoreCase));
            else enchantments.Add(key);
        }
        else if (row.Property == ActorValuesProperty && row.FunctionType != 1
            && Enum.TryParse<TrackedActorValue>(reader.EditorId(key), true, out var actorValue)
            && (row.FloatValue ?? row.IntValue) is { } amount)
            values[actorValue] = row.FunctionType == 0 ? amount : values.GetValueOrDefault(actorValue) + amount;
    }

    private static void ApplyEffect(ConsumableEffect effect, IMagicEffectRecords magic, Dictionary<string, double> totals)
    {
        if (effect.Conditional || !(effect.Magnitude > 0) || magic.Of(effect.EffectId) is not { Conditions: 0 } info) return;
        if (info.Archetype is not (MagicEffectKind.ValueModifier or MagicEffectKind.PeakValueModifier or MagicEffectKind.Fortify)) return;
        if ((info.Flags & VitalsEffects.HostileFlag) != 0) return;
        Add(totals, info.ActorValue, (info.Flags & VitalsEffects.DetrimentalFlag) != 0 ? -effect.Magnitude : effect.Magnitude);
    }

    private static void Add(Dictionary<string, double> totals, TrackedActorValue actorValue, double amount)
    {
        if (actorValue is TrackedActorValue.None or TrackedActorValue.Untracked or TrackedActorValue.Rads || !double.IsFinite(amount)) return;
        var name = actorValue.ToString();
        totals[name] = totals.GetValueOrDefault(name) + amount;
    }
}
}
