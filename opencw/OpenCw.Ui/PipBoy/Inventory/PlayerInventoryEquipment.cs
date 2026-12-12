namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;

public static class PlayerInventoryItems
{
    public const string WeaponSlot = "Weapon";
    public const string ArmorMaskPath = "ARMO\\FirstPersonFlags";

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
            var facts = ObjectModMath.FoldItem(record?.Weight ?? 0, record?.Value ?? 0, ObjectModMath.RowsFor(entry.State.Mods, mods, FormTypeOf(signature)), FormTypeOf(signature));
            return new InventoryItem(entry.Id, DisplayName(record?.Name ?? entry.Id, entry.State, reader), CategoryOf(signature), facts.Weight, facts.Value, entry.Count,
                                     Equipped: equipment?.IsEquipped(entry.Id, entry.State) == true, EquipSlot: slot,
                                     Equippable: slot is not null, Usable: signature == "ALCH" && usable?.Invoke(entry.Id) == true,
                                     Stats: signature == "ALCH" ? EffectStats(effects?.Invoke(entry.Id), reader) : null)
            { State = entry.State };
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

    public static string CategoryOf(string? signature) => ItemRecordTypes.Category(signature);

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
