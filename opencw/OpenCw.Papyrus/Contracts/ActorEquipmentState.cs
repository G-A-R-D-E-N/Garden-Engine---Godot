using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public readonly record struct EquipSlot(uint BipedMask, bool Weapon)
{
    public bool Equippable => Weapon || BipedMask != 0;
}

public static class RadicleEquipSlots
{
    public static EquipSlot? Read(Radicle.Interop.RadicleEnvironment environment, Radicle.Interop.Record record)
    {
        var signature = environment.Info(record).Signature;
        if (signature == "WEAP") return new EquipSlot(0, true);
        if (signature != "ARMO") return null;
        var slots = environment.ArmorBipedSlots(record);
        return slots.HasBod2 && slots.FirstPersonFlags != 0 ? new EquipSlot(slots.FirstPersonFlags, false) : null;
    }
}

public delegate EquipSlot? EquipSlotReader(string itemKey);

public sealed record SavedWornEquipment(string Actor, string Item, EquipSlot Slot, bool PreventRemoval);

public sealed record SavedBlockedEquipment(string Actor, string Item);

public sealed record ActorEquipmentSnapshot(IReadOnlyList<SavedWornEquipment> Worn, IReadOnlyList<SavedBlockedEquipment> Blocked);

public sealed class ActorEquipment
{
    private sealed record Worn(string Item, EquipSlot Slot, bool PreventRemoval);

    private readonly Dictionary<string, List<Worn>> _worn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _blocked = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> WornBy(string actor) =>
        _worn.TryGetValue(actor, out var worn) ? worn.Select(piece => piece.Item).ToArray() : Array.Empty<string>();

    public bool IsEquipped(string actor, string item) => Find(actor, item) is not null;

    public bool IsRemovalPrevented(string actor, string item) => Find(actor, item)?.PreventRemoval == true;

    public bool IsEquipBlocked(string actor, string item) => _blocked.TryGetValue(actor, out var items) && items.Contains(item);

    public uint OccupiedMask(string actor) =>
        _worn.TryGetValue(actor, out var worn) ? worn.Aggregate(0u, (mask, piece) => mask | piece.Slot.BipedMask) : 0u;

    public IReadOnlyList<string> Equip(string actor, string item, EquipSlot slot, bool preventRemoval)
    {
        if (!slot.Equippable) throw new ArgumentException("the item has no equip slot", nameof(slot));
        if (!_worn.TryGetValue(actor, out var worn)) _worn[actor] = worn = new List<Worn>();
        if (_blocked.TryGetValue(actor, out var blocked)) blocked.Remove(item);
        var at = worn.FindIndex(piece => Same(piece.Item, item));
        if (at >= 0)
        {
            worn[at] = worn[at] with { PreventRemoval = preventRemoval };
            return Array.Empty<string>();
        }
        var displaced = worn.Where(piece => (slot.Weapon && piece.Slot.Weapon) || (piece.Slot.BipedMask & slot.BipedMask) != 0).ToArray();
        foreach (var piece in displaced) worn.Remove(piece);
        worn.Add(new Worn(item, slot, preventRemoval));
        return displaced.Select(piece => piece.Item).ToArray();
    }

    public bool Unequip(string actor, string item, bool preventEquip = false)
    {
        if (preventEquip)
        {
            if (!_blocked.TryGetValue(actor, out var blocked)) _blocked[actor] = blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            blocked.Add(item);
        }
        return _worn.TryGetValue(actor, out var worn) && worn.RemoveAll(piece => Same(piece.Item, item)) > 0;
    }

    public IReadOnlyList<string> UnequipSlot(string actor, int slot) =>
        slot is < 0 or > 31 ? Array.Empty<string>() : RemoveWhere(actor, piece => (piece.Slot.BipedMask & (1u << slot)) != 0);

    public IReadOnlyList<string> UnequipAll(string actor) => RemoveWhere(actor, _ => true);

    public IReadOnlyList<string> Reconcile(string actor, Func<string, int> held) => RemoveWhere(actor, piece => held(piece.Item) <= 0);

    public ActorEquipmentSnapshot Capture() => new(
        _worn.SelectMany(pair => pair.Value.Select(piece => new SavedWornEquipment(pair.Key, piece.Item, piece.Slot, piece.PreventRemoval))).ToArray(),
        _blocked.SelectMany(pair => pair.Value.Select(item => new SavedBlockedEquipment(pair.Key, item))).ToArray());

    public void RestoreSnapshot(ActorEquipmentSnapshot snapshot)
    {
        var restored = new ActorEquipment();
        foreach (var entry in snapshot.Worn)
        {
            if (string.IsNullOrWhiteSpace(entry.Actor) || string.IsNullOrWhiteSpace(entry.Item) || !entry.Slot.Equippable
                || restored.IsEquipped(entry.Actor, entry.Item) || restored.Equip(entry.Actor, entry.Item, entry.Slot, entry.PreventRemoval).Count != 0)
                throw new FormatException("invalid or conflicting worn equipment");
        }
        foreach (var entry in snapshot.Blocked)
        {
            if (string.IsNullOrWhiteSpace(entry.Actor) || string.IsNullOrWhiteSpace(entry.Item)
                || restored.IsEquipped(entry.Actor, entry.Item) || restored.IsEquipBlocked(entry.Actor, entry.Item))
                throw new FormatException("invalid or duplicate blocked equipment");
            restored.Unequip(entry.Actor, entry.Item, true);
        }
        Clear();
        foreach (var pair in restored._worn) _worn.Add(pair.Key, pair.Value);
        foreach (var pair in restored._blocked) _blocked.Add(pair.Key, pair.Value);
    }

    public void Clear()
    {
        _worn.Clear();
        _blocked.Clear();
    }

    private IReadOnlyList<string> RemoveWhere(string actor, Func<Worn, bool> predicate)
    {
        if (!_worn.TryGetValue(actor, out var worn)) return Array.Empty<string>();
        var gone = worn.Where(predicate).ToArray();
        foreach (var piece in gone) worn.Remove(piece);
        return gone.Select(piece => piece.Item).ToArray();
    }

    private Worn? Find(string actor, string item) =>
        _worn.TryGetValue(actor, out var worn) ? worn.Find(piece => Same(piece.Item, item)) : null;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
