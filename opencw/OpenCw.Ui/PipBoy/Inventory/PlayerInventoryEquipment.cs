namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::System.Runtime.CompilerServices;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;

public static class PlayerInventoryItems
{
    public const string WeaponSlot = "Weapon";
    public const string ArmorMaskPath = "ARMO\\FirstPersonFlags";
    public const string WeaponDamagePath = "WEAP\\BaseDamage";
    public const string ArmorRatingPath = "ARMO\\ArmorRating";
    public const string DamageStat = "Damage";
    public const string ResistStat = "Damage resist";
    public const string PhysicalKind = "Physical";

    private static readonly ConditionalWeakTable<IRecordReader, HashSet<string>> LooseModIndex = new();

    public static IReadOnlyList<InventoryItem> Build(IEnumerable<InventoryStack> stacks, IItemRecords records,
                                                     PlayerEquipment? equipment = null, IRecordReader? reader = null,
                                                     Func<string, bool>? usable = null,
                                                     Func<string, IReadOnlyList<ConsumableEffect>?>? effects = null,
                                                     IObjectModRecords? mods = null) =>
        BuildEntries(stacks.Where(stack => stack.Count > 0).Select(stack => new ItemEntry(stack.Id, ItemState.Plain, stack.Count)),
            records, equipment, reader, usable, effects, mods);

    public static IReadOnlyList<InventoryItem> BuildEntries(IEnumerable<ItemEntry> entries, IItemRecords records,
                                                     PlayerEquipment? equipment = null, IRecordReader? reader = null,
                                                     Func<string, bool>? usable = null,
                                                     Func<string, IReadOnlyList<ConsumableEffect>?>? effects = null,
                                                     IObjectModRecords? mods = null) =>
        entries.Where(entry => entry.Count > 0).Select(entry =>
        {
            var record = records.Find(entry.Id);
            var signature = record?.Signature;
            var armorMask = signature == "ARMO" ? ArmorMaskOf(reader, entry.Id) : null;
            var slot = equipment is null ? null : signature == "WEAP" ? WeaponSlot : armorMask is { } mask ? ArmorSlot(mask) : null;
            var category = InventoryCategories.Of(signature, reader, entry.Id);
            var facts = ObjectModMath.FoldItem(record?.CarryWeight ?? 0, record?.Value ?? 0, ObjectModMath.RowsFor(entry.State.Mods, mods, FormTypeOf(signature)), FormTypeOf(signature));
            return new InventoryItem(entry.Id, DisplayName(record?.Name ?? entry.Id, entry.State, reader), category, facts.Weight, facts.Value, entry.Count,
                                     Equipped: equipment?.IsEquipped(entry.Id, entry.State) == true)
            {
                EquipSlot = slot,
                Equippable = slot is not null,
                Usable = signature == "ALCH" && usable?.Invoke(entry.Id) == true,
                Stats = signature == "ALCH" ? EffectStats(effects?.Invoke(entry.Id), reader)
                    : category == InventoryCategories.Junk ? InventoryCategories.Components(reader!, entry.Id)
                    : GearStats(signature, reader, entry.Id, entry.State, mods),
                Readable = signature == "BOOK",
                State = entry.State,
                IsHolotape = signature == "NOTE",
            };
        }).ToArray();

    public static string DisplayName(string baseName, ItemState state, IRecordReader? reader)
    {
        var name = baseName;
        foreach (var mod in state.Mods)
        {
            var part = reader?.Name(mod) ?? reader?.EditorId(mod);
            if (!string.IsNullOrWhiteSpace(part) && !name.Contains(part, StringComparison.OrdinalIgnoreCase))
                name = name + " " + part.Trim();
        }
        return name;
    }

    public static IReadOnlyList<ItemStat>? EffectStats(IReadOnlyList<ConsumableEffect>? effects, IRecordReader? reader)
    {
        if (effects is not { Count: > 0 }) return null;
        var stats = new List<ItemStat>();
        foreach (var effect in effects)
        {
            var name = reader?.Name(effect.EffectId) ?? reader?.EditorId(effect.EffectId) ?? effect.EffectId;
            if (effect.Conditional) name += " (conditional)";
            stats.Add(new ItemStat(name, effect.Magnitude));
            if (effect.Duration > 0) stats.Add(new ItemStat(name + ItemStat.DurationSuffix, effect.Duration));
        }
        return stats;
    }

    public static IReadOnlyList<ItemStat>? GearStats(string? signature, IRecordReader? reader, string id, ItemState? state = null,
                                                     IObjectModRecords? mods = null) => signature switch
    {
        "WEAP" when WeaponDamage(reader, id, state, mods) is { } damage => [new ItemStat(DamageStat, damage)],
        "ARMO" when ArmorRating(reader, id, state) is { } rating => [new ItemStat(ResistStat, rating)],
        _ => null,
    };

    public static IReadOnlyList<DamageTotal>? DamageTotals(PlayerEquipment? equipment, IRecordReader? reader, IObjectModRecords? mods = null) =>
        equipment?.Weapon is { } weapon && WeaponDamage(reader, weapon.Id, weapon.State, mods) is { } damage ? [new DamageTotal(PhysicalKind, damage)] : null;

    public static IReadOnlyList<DamageTotal>? ResistTotals(PlayerEquipment? equipment, IRecordReader? reader) =>
        equipment is null || reader is null ? null : [new DamageTotal(PhysicalKind, equipment.Armor.Sum(worn => ArmorRating(reader, worn.Id, worn.State) ?? 0))];

    private static double? WeaponDamage(IRecordReader? reader, string id, ItemState? state, IObjectModRecords? mods) =>
        Number(reader, id, WeaponDamagePath) is not { } damage ? null
            : state is null ? damage
            : ObjectModMath.Fold(damage, ObjectModMath.RowsOf(state.Mods, mods), WeaponProperty.AttackDamage);

    private static double? ArmorRating(IRecordReader? reader, string id, ItemState? state)
    {
        if (Number(reader, id, ArmorRatingPath) is not { } rating) return null;
        if (reader is null || state is null || !state.Mods.Any()) return rating;
        return rating + DamageResistanceRecords.OfArmor(reader, id, state.Mods).Ballistic - DamageResistanceRecords.OfArmor(reader, id).Ballistic;
    }

    private static double? Number(IRecordReader? reader, string id, string path) =>
        double.TryParse(reader?.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    public static string CategoryOf(string? signature) => ItemRecordTypes.Category(signature);

    public static string CategoryOf(string id, string? signature, IRecordReader? reader)
    {
        if (signature != "MISC" || reader is null) return CategoryOf(signature);
        if (LooseMods(reader).Contains(id)) return ItemRecordTypes.ModsCategory;
        return OpenCommonwealth.Services.Ui.Workbench.ScrapYield.Of(reader, id) is { Count: > 0 } ? ItemRecordTypes.JunkCategory : CategoryOf(signature);
    }

    private static HashSet<string> LooseMods(IRecordReader reader)
    {
        if (LooseModIndex.TryGetValue(reader, out var cached)) return cached;
        var failures = reader.FailureCount;
        var loose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in reader.Winners(OpenCommonwealth.Services.Ui.Workbench.RecordBenchRecipes.ModSignature))
        {
            if (RecordRows.Link(reader, mod, OpenCommonwealth.Services.Ui.Workbench.RecordBenchRecipes.LooseModPath) is { } item)
                loose.Add(item);
        }
        if (reader.FailureCount == failures) LooseModIndex.AddOrUpdate(reader, loose);
        return loose;
    }

    public static string? BaseTypeOf(string? signature) => ItemRecordTypes.PickupBaseType(signature);

    public static string? FormTypeOf(string? signature) =>
        signature is "WEAP" ? ObjectModMath.WeaponFormType : signature is "ARMO" ? ObjectModMath.ArmorFormType : null;

    private static uint? ArmorMaskOf(IRecordReader? reader, string id) =>
        uint.TryParse(reader?.Scalar(id, ArmorMaskPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) && mask != 0 ? mask : null;

    private static string ArmorSlot(uint mask) =>
        string.Create(CultureInfo.InvariantCulture, $"Armor {System.Numerics.BitOperations.TrailingZeroCount(mask)}");
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;

public enum QuantityStep
{
    Fine,
    Medium,
    Coarse,
}

public sealed class QuantitySelector
{
    public const string Title = "HOW MANY?";

    public QuantitySelector(string itemId, int stack, int revision)
    {
        ItemId = itemId;
        Max = Math.Max(stack, 1);
        Revision = revision;
        Value = Max;
    }

    public string ItemId { get; }

    public int Max { get; }

    public int Revision { get; }

    public int Value { get; private set; }

    public int StepSize(QuantityStep step) => step switch
    {
        QuantityStep.Fine => 1,
        QuantityStep.Medium => Math.Max(Max / 20, 1),
        _ => Math.Max(Max / 4, 1),
    };

    public bool Step(int direction, QuantityStep step) => Set(Value + Math.Sign(direction) * StepSize(step));

    public bool Set(int value)
    {
        var next = Math.Clamp(value, 1, Max);
        if (next == Value) return false;
        Value = next;
        return true;
    }
}
}
