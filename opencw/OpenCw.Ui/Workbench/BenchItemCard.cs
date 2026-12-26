using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;

namespace OpenCommonwealth.Services.Ui.Workbench;

internal static class BenchItemCard
{
    internal const string DamageLabel = PlayerInventoryItems.DamageStat;
    internal const string EnergyDamageLabel = "Energy damage";
    internal const string RadDamageLabel = "Rad damage";
    internal const string PoisonDamageLabel = "Poison damage";
    internal const string ResistLabel = PlayerInventoryItems.ResistStat;
    internal const string EnergyResistLabel = "Energy resist";
    internal const string RadResistLabel = "Rad resist";
    internal const string PoisonResistLabel = "Poison resist";
    internal const string AmmoLabel = "Ammo";
    private const string WeaponAmmoPath = "WEAP\\Ammo";

    internal static IReadOnlyList<CardEntry> ForItem(
        IRecordReader reader,
        string itemId,
        IReadOnlyList<string> currentMods,
        IReadOnlyList<string>? previewMods = null)
    {
        var before = reader.FailureCount;
        if (string.IsNullOrEmpty(itemId) || reader.Signature(itemId) is not { } signature)
            return [];
        var record = new RecordItems(reader).Find(itemId);
        var damageTypes = signature == "WEAP" ? WeaponDamageChannels.Types(reader) : null;
        var ctx = new SnapshotContext(reader, itemId, signature, record, damageTypes);
        var current = SnapshotOf(ctx, currentMods);
        var preview = previewMods is null ? current : SnapshotOf(ctx, previewMods);
        if (reader.FailureCount != before)
            return [];
        var comparing = previewMods is not null;
        var entries = new List<CardEntry>();
        AddCombatEntries(entries, preview, comparing ? current : null);
        if (!string.IsNullOrEmpty(preview.Ammo))
            entries.Add(new CardEntry(AmmoLabel, preview.Ammo));
        if (preview.Weight is { } weight)
            entries.Add(NumericEntry(CardEntry.WeightKey, weight, comparing ? current.Weight : null, false));
        if (preview.Value is { } value)
            entries.Add(NumericEntry(CardEntry.ValueKey, value, comparing ? current.Value : null, true));
        entries.Reverse();
        return entries;
    }

    private static void AddCombatEntries(List<CardEntry> entries, ItemSnapshot preview, ItemSnapshot? baseline)
    {
        if (preview.Damage is { } damage)
            AddWeaponEntries(entries, damage, baseline?.Damage);
        if (preview.Resist is not { } resist)
            return;
        var baseResist = baseline?.Resist;
        if (resist.Ballistic > 0 || (baseResist?.Ballistic ?? 0) > 0)
            entries.Add(NumericEntry(ResistLabel, resist.Ballistic, baseResist?.Ballistic, true));
        if (resist.Energy > 0 || (baseResist?.Energy ?? 0) > 0)
            entries.Add(NumericEntry(EnergyResistLabel, resist.Energy, baseResist?.Energy, true));
        if (resist.Radiation > 0 || (baseResist?.Radiation ?? 0) > 0)
            entries.Add(NumericEntry(RadResistLabel, resist.Radiation, baseResist?.Radiation, true));
        if (resist.Poison > 0 || (baseResist?.Poison ?? 0) > 0)
            entries.Add(NumericEntry(PoisonResistLabel, resist.Poison, baseResist?.Poison, true));
    }

    private static void AddWeaponEntries(List<CardEntry> entries, DamageResistanceProfile damage, DamageResistanceProfile? baseline)
    {
        var hasTyped = damage.Energy > 0 || damage.Radiation > 0 || damage.Poison > 0
            || (baseline?.Energy ?? 0) > 0 || (baseline?.Radiation ?? 0) > 0 || (baseline?.Poison ?? 0) > 0;
        if (damage.Ballistic > 0 || (baseline?.Ballistic ?? 0) > 0 || !hasTyped)
            entries.Add(NumericEntry(DamageLabel, damage.Ballistic, baseline?.Ballistic, true));
        if (damage.Energy > 0 || (baseline?.Energy ?? 0) > 0)
            entries.Add(NumericEntry(EnergyDamageLabel, damage.Energy, baseline?.Energy, true));
        if (damage.Radiation > 0 || (baseline?.Radiation ?? 0) > 0)
            entries.Add(NumericEntry(RadDamageLabel, damage.Radiation, baseline?.Radiation, true));
        if (damage.Poison > 0 || (baseline?.Poison ?? 0) > 0)
            entries.Add(NumericEntry(PoisonDamageLabel, damage.Poison, baseline?.Poison, true));
    }

    private static CardEntry NumericEntry(string label, double value, double? baseline, bool higherIsBetter)
    {
        var formatted = NumberText.Format(value);
        if (baseline is not { } before)
            return new CardEntry(label, formatted, Precision: NumberText.Decimals);
        var delta = value - before;
        var gain = higherIsBetter ? delta : -delta;
        return new CardEntry(label, formatted, delta, Math.Sign(gain), NumberText.Decimals);
    }

    private static ItemSnapshot SnapshotOf(SnapshotContext ctx, IReadOnlyList<string> mods)
    {
        var formType = PlayerInventoryItems.FormTypeOf(ctx.Signature);
        var rows = ModRows(ctx.Reader, mods, formType, ctx.ModCache);
        var facts = ObjectModMath.FoldItem(ctx.Record?.CarryWeight ?? 0, ctx.Record?.Value ?? 0, rows, formType);
        double? weight = ctx.Record?.CarryWeight is not null ? facts.Weight : null;
        double? value = ctx.Record?.Value is not null ? facts.Value : null;
        DamageResistanceProfile? damage = ctx.Signature == "WEAP" && ctx.DamageTypes is not null
            ? WeaponDamageOf(ctx.Reader, ctx.ItemId, rows, ctx.DamageTypes)
            : null;
        DamageResistanceProfile? resist = ctx.Signature == "ARMO"
            ? DamageResistanceRecords.WithModRows(ctx.Reader, DamageResistanceRecords.OfArmor(ctx.Reader, ctx.ItemId), rows)
            : null;
        var ammo = ctx.Signature == "WEAP" ? AmmoName(ctx.Reader, ctx.ItemId, rows) : null;
        return new ItemSnapshot(damage, resist, ammo, weight, value);
    }

    private static DamageResistanceProfile? WeaponDamageOf(
        IRecordReader reader,
        string itemId,
        IReadOnlyList<OmodPropertyEntry> rows,
        IReadOnlyDictionary<string, DamageType> damageTypes)
    {
        var baseDamage = Number(reader, itemId, PlayerInventoryItems.WeaponDamagePath);
        var ballistic = baseDamage is { } raw ? ObjectModMath.Fold(raw, rows, WeaponProperty.AttackDamage) : 0;
        var typed = WeaponDamageChannels.Apply(WeaponDamageChannels.Read(reader, itemId), rows);
        if (baseDamage is null && typed.Count == 0)
            return null;
        var channels = WeaponDamageChannels.Of(ballistic, typed, damageTypes) ?? [];
        return new DamageResistanceProfile(
            ChannelTotal(channels, DamageType.Ballistic),
            ChannelTotal(channels, DamageType.Energy),
            ChannelTotal(channels, DamageType.Radiation),
            ChannelTotal(channels, DamageType.Poison));
    }

    private static double ChannelTotal(IReadOnlyList<TypedDamageChannel> channels, DamageType type)
    {
        for (var i = 0; i < channels.Count; i++)
            if (channels[i].Type == type)
                return channels[i].Amount;
        return 0;
    }

    private static string? AmmoName(IRecordReader reader, string itemId, IReadOnlyList<OmodPropertyEntry> rows)
    {
        var ammoKey = RecordRows.Link(reader, itemId, WeaponAmmoPath);
        foreach (var row in rows)
        {
            if (row.Property == WeaponProperty.Ammo && row.Form is { } form && row.FunctionType == 0)
                ammoKey = form.ToString();
        }
        return string.IsNullOrEmpty(ammoKey) ? null : reader.Name(ammoKey) ?? reader.EditorId(ammoKey);
    }

    private static IReadOnlyList<OmodPropertyEntry> ModRows(
        IRecordReader reader,
        IReadOnlyList<string> mods,
        string? formType,
        Dictionary<string, IReadOnlyList<OmodPropertyEntry>> cache)
    {
        if (mods.Count == 0)
            return [];
        var rows = new List<OmodPropertyEntry>();
        for (var i = 0; i < mods.Count; i++)
        {
            var mod = mods[i];
            if (!cache.TryGetValue(mod, out var cached))
            {
                cached = DamageResistanceRecords.ModTargets(reader, mod, formType) ? reader.OmodProperties(mod) ?? [] : [];
                cache[mod] = cached;
            }
            rows.AddRange(cached);
        }
        return rows;
    }

    private static double? Number(IRecordReader reader, string id, string path) =>
        double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;

    private readonly record struct SnapshotContext(
        IRecordReader Reader,
        string ItemId,
        string Signature,
        ItemRecord? Record,
        IReadOnlyDictionary<string, DamageType>? DamageTypes)
    {
        public Dictionary<string, IReadOnlyList<OmodPropertyEntry>> ModCache { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly record struct ItemSnapshot(
        DamageResistanceProfile? Damage,
        DamageResistanceProfile? Resist,
        string? Ammo,
        double? Weight,
        double? Value);
}
