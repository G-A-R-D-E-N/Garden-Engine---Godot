using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed class InventoryActions(
    PlayerItems items,
    IItemRecords records,
    IRecordReader reader,
    PlayerEquipment equipment,
    IInventoryHost host)
{
    public InventoryActionResult Apply(InventoryEvent command) => command.Kind switch
    {
        InventoryEventKind.Equip => Equip(command.ItemId),
        InventoryEventKind.Unequip => Unequip(command.ItemId),
        InventoryEventKind.Use => Use(command.ItemId),
        InventoryEventKind.Drop => Drop(command.ItemId, command.Count),
        _ => Refuse("not an inventory action"),
    };

    public InventoryActionResult Equip(string id, ItemState? state = null)
    {
        var entry = items.Entries.FirstOrDefault(e =>
            string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) && (state is null || e.State.Equals(state)));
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

    public InventoryActionResult Unequip(string id)
    {
        if (equipment.Weapon is { } weapon && string.Equals(weapon.Id, id, StringComparison.OrdinalIgnoreCase))
        {
            host.UnequipWeapon();
            equipment.ClearWeapon();
            return Done("unequipped");
        }
        return equipment.Remove(id) ? Done("unequipped") : Refuse("not equipped");
    }

    public InventoryActionResult Use(string id)
    {
        if (items.CountOf(id) < 1)
            return Refuse("not carried");
        if (records.Find(id)?.Signature != "ALCH")
            return Refuse("not usable");
        if (host.EffectsOf(id) is not { } effects)
            return Refuse("effects unreadable");
        var unapplied = host.Unapplied(id, effects);
        if (!host.ApplyEffects(id, effects))
            return Refuse(Detail("effects not applied", unapplied)) with { Skipped = unapplied };
        items.Remove(id, 1);
        equipment.Reconcile(items);
        return Done(Detail("used", unapplied, "; not applied: ")) with { Skipped = unapplied };
    }

    public InventoryActionResult Drop(string id, int count)
    {
        if (count <= 0)
            return Refuse("nothing to drop");
        if (records.Find(id) is not { } record || PlayerInventoryItems.BaseTypeOf(record.Signature) is not { } baseType)
            return Refuse("cannot be dropped");
        var drops = new List<DroppedItem>();
        var left = count;
        var carried = 0;
        foreach (var entry in items.Entries.Where(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.State.IsPlain ? 0 : 1).ToArray())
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
