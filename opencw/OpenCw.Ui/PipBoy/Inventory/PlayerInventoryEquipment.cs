namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Trade;

public static class PlayerInventoryItems
{
    public const string WeaponSlot = "Weapon";
    public const string ArmorMaskPath = "ARMO\\FirstPersonFlags";

    public static IReadOnlyList<InventoryItem> Build(IEnumerable<InventoryStack> stacks, IItemRecords records,
                                                     PlayerEquipment? equipment = null, IRecordReader? reader = null,
                                                     Func<string, bool>? usable = null,
                                                     Func<string, IReadOnlyList<ConsumableEffect>?>? effects = null) =>
        stacks.Where(stack => stack.Count > 0).Select(stack =>
        {
            var record = records.Find(stack.Id);
            var signature = record?.Signature;
            var armorMask = signature == "ARMO" ? ArmorMaskOf(reader, stack.Id) : null;
            var slot = equipment is null ? null : signature == "WEAP" ? WeaponSlot : armorMask is { } mask ? ArmorSlot(mask) : null;
            return new InventoryItem(stack.Id, record?.Name ?? stack.Id, CategoryOf(signature), record?.Weight ?? 0, record?.Value ?? 0, stack.Count,
                                     Equipped: equipment?.IsEquipped(stack.Id) == true, EquipSlot: slot,
                                     Equippable: slot is not null, Usable: signature == "ALCH" && usable?.Invoke(stack.Id) == true,
                                     Stats: signature == "ALCH" ? EffectStats(effects?.Invoke(stack.Id), reader) : null);
        }).ToArray();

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

    private static uint? ArmorMaskOf(IRecordReader? reader, string id) =>
        uint.TryParse(reader?.Scalar(id, ArmorMaskPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) && mask != 0 ? mask : null;

    private static string ArmorSlot(uint mask) =>
        string.Create(CultureInfo.InvariantCulture, $"Armor {System.Numerics.BitOperations.TrailingZeroCount(mask)}");
}
}

namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Combat;
using global::OpenCommonwealth.Services.Ui.Trade;

public sealed class WeaponInventoryHost(WeaponController weapons, PlayerItems items, Func<string, WeaponInfo?> lookup,
                                        PlayerVitals? vitals = null, IMagicEffectRecords? magic = null,
                                        Func<string, IReadOnlyList<ConsumableEffect>?>? effects = null,
                                        Func<DroppedItem, bool>? spawn = null) : IInventoryHost
{
    public bool EquipWeapon(string id, ItemState state)
    {
        if (lookup(id) is not { } info) return false;
        var same = string.Equals(weapons.WeaponKey, id, StringComparison.OrdinalIgnoreCase) && weapons.Item.Equals(state);
        var loaded = same ? default : Loaded();
        if (!weapons.Equip(id, info, same ? weapons.Clip : 0, state)) return false;
        Refund(loaded);
        return true;
    }

    public void UnequipWeapon()
    {
        Refund(Loaded());
        weapons.Unequip();
    }

    public bool SpawnDrop(DroppedItem drop) => spawn?.Invoke(drop) == true;

    public IReadOnlyList<ConsumableEffect>? EffectsOf(string id) => effects?.Invoke(id);

    public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> applied) =>
        vitals is not null && magic is not null && VitalsEffects.Apply(vitals, applied, magic);

    public IReadOnlyList<string> Unapplied(string id, IReadOnlyList<ConsumableEffect> applied) =>
        vitals is null || magic is null ? ["no vitals store"] : VitalsEffects.Unapplied(applied, magic);

    private (string Ammo, int Rounds) Loaded() =>
        weapons.Weapon is { Kind: WeaponKind.Ranged, AmmoKey: { } ammo } ? (ammo, weapons.Clip) : default;

    private void Refund((string? Ammo, int Rounds) loaded)
    {
        if (loaded.Ammo is { } ammo) items.Add(ammo, loaded.Rounds);
    }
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
