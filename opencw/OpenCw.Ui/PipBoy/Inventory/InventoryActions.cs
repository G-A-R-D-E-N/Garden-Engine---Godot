using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public interface IInventoryHost
{
    bool EquipWeapon(string id, ItemState state);

    void UnequipWeapon();

    bool SpawnDrop(DroppedItem drop);

    IReadOnlyList<ConsumableEffect>? EffectsOf(string id);

    bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects);

    IReadOnlyList<string> Unapplied(string id, IReadOnlyList<ConsumableEffect> effects) => [];
}

public sealed class InventoryActions
{
    private readonly PlayerItems items;
    private readonly IItemRecords records;
    private readonly IRecordReader reader;
    private readonly PlayerEquipment equipment;
    private readonly IInventoryHost host;

    public InventoryActions(
        PlayerItems items,
        IItemRecords records,
        IRecordReader reader,
        PlayerEquipment equipment,
        IInventoryHost host)
    {
        this.items = items;
        this.records = records;
        this.reader = reader;
        this.equipment = equipment;
        this.host = host;
    }
    public InventoryActionResult Apply(InventoryEvent command) => command.Kind switch
    {
        InventoryEventKind.Equip => Equip(command.ItemId, command.State),
        InventoryEventKind.Unequip => Unequip(command.ItemId, command.State),
        InventoryEventKind.Use => Use(command.ItemId, command.State),
        InventoryEventKind.Drop => Drop(command.ItemId, command.Count, command.State),
        _ => Refuse("not an inventory action"),
    };

    public InventoryActionResult Equip(string id) => Equip(id, null);

    public InventoryActionResult Equip(string id, ItemState? state)
    {
        var entry = items.Entries
            .Where(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) && (state is null || e.State.Equals(state)))
            .OrderBy(e => e.State.IsPlain ? 0 : 1)
            .FirstOrDefault();
        if (entry is null)
            return Refuse("not carried");
        var signature = records.Find(id)?.Signature;
        if (signature == "WEAP")
        {
            if (!host.EquipWeapon(entry.Id, entry.State))
                return Refuse("cannot equip this weapon");
            equipment.SetWeapon(entry.Id, entry.State);
            return Done("equipped");
        }
        if (signature == "ARMO")
        {
            if (ArmorMaskOf(id) is not { } mask)
                return Refuse("armor slots unreadable");
            equipment.Wear(entry.Id, entry.State, mask);
            return Done("equipped");
        }
        return Refuse("not equippable");
    }

    public InventoryActionResult Unequip(string id) => Unequip(id, null);

    public InventoryActionResult Unequip(string id, ItemState? state)
    {
        if (equipment.Weapon is { } weapon && string.Equals(weapon.Id, id, StringComparison.OrdinalIgnoreCase)
            && (state is null || weapon.State.Equals(state)))
        {
            host.UnequipWeapon();
            equipment.ClearWeapon();
            return Done("unequipped");
        }
        if (state is not null)
            return equipment.Remove(id, state) ? Done("unequipped") : Refuse("not equipped");
        return equipment.Remove(id) ? Done("unequipped") : Refuse("not equipped");
    }

    public InventoryActionResult Use(string id) => Use(id, null);

    public InventoryActionResult Use(string id, ItemState? state)
    {
        if (state is not null ? items.CountOf(id, state) < 1 : items.CountOf(id) < 1)
            return Refuse("not carried");
        if (records.Find(id)?.Signature != "ALCH")
            return Refuse("not usable");
        if (host.EffectsOf(id) is not { } effects)
            return Refuse("effects unreadable");
        var unapplied = host.Unapplied(id, effects);
        if (!host.ApplyEffects(id, effects))
            return Refuse(Detail("effects not applied", unapplied)) with { Skipped = unapplied };
        if (state is not null) items.Remove(id, state, 1);
        else items.Remove(id, 1);
        equipment.Reconcile(items);
        return Done(Detail("used", unapplied, "; not applied: ")) with { Skipped = unapplied };
    }

    public InventoryActionResult Drop(string id, int count) => Drop(id, count, null);

    public InventoryActionResult Drop(string id, int count, ItemState? state)
    {
        if (count <= 0)
            return Refuse("nothing to drop");
        if (records.Find(id) is not { } record || PlayerInventoryItems.BaseTypeOf(record.Signature) is not { } baseType)
            return Refuse("cannot be dropped");
        var drops = new List<DroppedItem>();
        var left = count;
        var carried = 0;
        foreach (var entry in items.Entries.Where(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) && (state is null || e.State.Equals(state))).OrderBy(e => e.State.IsPlain ? 0 : 1).ToArray())
        {
            carried += entry.Count;
            var free = entry.Count - (equipment.IsEquipped(entry.Id, entry.State) ? 1 : 0);
            var take = Math.Min(left, free);
            if (take <= 0)
                continue;
            drops.Add(new DroppedItem(entry.Id, baseType, entry.State, take));
            left -= take;
        }
        if (left > 0)
            return Refuse(carried >= count ? "unequip it first" : "not enough to drop");
        var dropped = 0;
        foreach (var drop in drops)
        {
            if (!host.SpawnDrop(drop))
                break;
            items.Remove(drop.Id, drop.State, drop.Count);
            dropped += drop.Count;
        }
        if (dropped == 0)
            return Refuse("cannot be placed here");
        return Done(string.Create(CultureInfo.InvariantCulture, $"dropped {dropped}"));
    }

    private uint? ArmorMaskOf(string id) =>
        uint.TryParse(reader.Scalar(id, PlayerInventoryItems.ArmorMaskPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) && mask != 0
            ? mask
            : null;

    private static string Detail(string head, IReadOnlyList<string> reasons, string join = ": ") =>
        reasons.Count == 0 ? head : head + join + string.Join("; ", reasons);

    private static InventoryActionResult Done(string message) => new(InventoryActionStatus.Done, message);

    private static InventoryActionResult Refuse(string message) => new(InventoryActionStatus.Refused, message);
}

public sealed class WeaponInventoryHost(WeaponController weapons, PlayerItems items, Func<string, WeaponInfo?> lookup,
                                        PlayerVitals? vitals = null, IMagicEffectRecords? magic = null,
                                        Func<string, IReadOnlyList<ConsumableEffect>?>? effects = null,
                                        Func<DroppedItem, bool>? spawn = null, IChemRecords? chems = null,
                                        Func<double>? roll = null) : IInventoryHost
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

    public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> applied)
    {
        if (vitals is null || magic is null) return false;
        var chem = chems?.Of(id) ?? ChemDefinition.None;
        string source = string.IsNullOrWhiteSpace(chem.ChemId) ? id : chem.ChemId;
        return VitalsEffects.Apply(vitals, applied, magic, chem, roll?.Invoke(), source);
    }

    public IReadOnlyList<string> Unapplied(string id, IReadOnlyList<ConsumableEffect> applied) =>
        vitals is null || magic is null ? ["no vitals store"] : VitalsEffects.Unapplied(applied, magic);

    private (string Ammo, int Rounds) Loaded() =>
        weapons.Weapon is { Kind: WeaponKind.Ranged, AmmoKey: { } ammo } ? (ammo, weapons.Clip) : default;

    private void Refund((string? Ammo, int Rounds) loaded)
    {
        if (loaded.Ammo is { } ammo) items.Add(ammo, loaded.Rounds);
    }
}
