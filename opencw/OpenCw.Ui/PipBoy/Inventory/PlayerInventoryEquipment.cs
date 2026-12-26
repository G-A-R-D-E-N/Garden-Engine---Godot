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
    public const string EnergyKind = "Energy";
    public const string RadiationKind = "Radiation";

    private static readonly ConditionalWeakTable<IRecordReader, DefaultItemMods> DefaultModIndex = new();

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
                                                     IObjectModRecords? mods = null)
    {
        var active = entries.Where(entry => entry.Count > 0).ToArray();
        var stockCounts = BuildStockCounts(active);
        return active.Select(entry =>
        {
            var record = records.Find(entry.Id);
            var signature = record?.Signature;
            var armorMask = signature == "ARMO" ? ArmorMaskOf(reader, entry.Id) : null;
            var slot = equipment is null ? null : signature == "WEAP" ? WeaponSlot : armorMask is { } mask ? ArmorSlot(mask) : null;
            var category = InventoryCategories.Of(signature, reader, entry.Id);
            var facts = ObjectModMath.FoldItem(record?.CarryWeight ?? 0, record?.Value ?? 0, ObjectModMath.RowsFor(entry.State.Mods, mods, FormTypeOf(signature)), FormTypeOf(signature));
            return new InventoryItem(entry.Id, DisplayName(record?.Name ?? entry.Id, entry.State, reader, entry.Id), category, facts.Weight, facts.Value, entry.Count,
                                     Equipped: equipment?.IsEquipped(entry.Id, entry.State) == true)
            {
                EquipSlot = slot,
                EquipMask = armorMask ?? 0,
                Equippable = slot is not null,
                Usable = signature == "ALCH" && usable?.Invoke(entry.Id) == true,
                Stats = signature == "ALCH" ? EffectStats(effects?.Invoke(entry.Id), reader)
                    : category == InventoryCategories.Junk ? InventoryCategories.Components(reader!, entry.Id)
                    : PipBoyItemCardStats.Build(signature, reader, new ItemCardInput(entry.Id, entry.State, mods, id => stockCounts.GetValueOrDefault(id))),
                Components = category == InventoryCategories.Junk ? InventoryCategories.JunkComponents(reader!, entry.Id) : null,
                Readable = signature == "BOOK",
                State = entry.State,
                IsHolotape = signature == "NOTE",
            };
        }).ToArray();
    }

    private static Dictionary<string, int> BuildStockCounts(IReadOnlyList<ItemEntry> entries)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
            counts[entries[i].Id] = counts.GetValueOrDefault(entries[i].Id) + entries[i].Count;
        return counts;
    }

    public static string DisplayName(string baseName, ItemState state, IRecordReader? reader, string? itemId = null)
    {
        if (!string.IsNullOrWhiteSpace(state.CustomName))
            return state.CustomName.Trim();
        var name = baseName;
        if (state.Mods.Count == 0 || reader is null)
            return name;
        HashSet<string>? defaults = null;
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            var stock = DefaultMods(reader).For(reader, itemId).Mods;
            if (stock.Count > 0)
                defaults = new HashSet<string>(stock, StringComparer.OrdinalIgnoreCase);
        }
        var added = 0;
        foreach (var mod in state.Mods)
        {
            if (defaults is not null && defaults.Contains(mod))
                continue;
            var part = reader.Name(mod);
            if (string.IsNullOrWhiteSpace(part))
                continue;
            var trimmed = part.Trim();
            if (name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                continue;
            name = name + " " + trimmed;
            if (++added >= 2)
                break;
        }
        return name;
    }

    private static DefaultItemMods DefaultMods(IRecordReader reader) =>
        DefaultModIndex.GetValue(reader, static _ => new DefaultItemMods());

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
                                                     IObjectModRecords? mods = null) =>
        PipBoyItemCardStats.Build(signature, reader, new ItemCardInput(id, state, mods));

    public static IReadOnlyList<DamageTotal>? DamageTotals(PlayerEquipment? equipment, IRecordReader? reader, IObjectModRecords? mods = null) =>
        equipment?.Weapon is { } weapon
            ? PipBoyItemCardStats.WeaponDamageTotals(reader, new ItemCardInput(weapon.Id, weapon.State, mods))
            : null;

    public static IReadOnlyList<DamageTotal>? ResistTotals(PlayerEquipment? equipment, IRecordReader? reader) =>
        PipBoyItemCardStats.ArmorResistTotals(equipment, reader);

    public static string CategoryOf(string? signature) => ItemRecordTypes.Category(signature);

    public static string? BaseTypeOf(string? signature) => ItemRecordTypes.PickupBaseType(signature);

    public static string? FormTypeOf(string? signature) =>
        signature is "WEAP" ? ObjectModMath.WeaponFormType : signature is "ARMO" ? ObjectModMath.ArmorFormType : null;

    private static uint? ArmorMaskOf(IRecordReader? reader, string id) =>
        uint.TryParse(reader?.Scalar(id, ArmorMaskPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) && mask != 0 ? mask : null;

    private static string ArmorSlot(uint mask) =>
        string.Create(CultureInfo.InvariantCulture, $"Armor {mask}");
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
