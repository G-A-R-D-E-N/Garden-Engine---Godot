using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Records;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public readonly record struct EquipSlot(uint BipedMask, bool Weapon)
{
    public bool Grenade { get; init; }

    public bool Equippable => Weapon || Grenade || BipedMask != 0;
}

public static class RadicleEquipSlots
{
    public static EquipSlot? Read(IRecordEnvironment environment, Radicle.Interop.Record record)
    {
        var signature = environment.Info(record).Signature;
        if (signature == "WEAP") return IsThrownOutsideTheHands(environment, record) ? new EquipSlot(0, false) { Grenade = true } : new EquipSlot(0, true);
        if (signature != "ARMO") return null;
        var slots = environment.ArmorBipedSlots(record);
        return slots.HasBod2 && slots.FirstPersonFlags != 0 ? new EquipSlot(slots.FirstPersonFlags, false) : null;
    }

    public static EquipSlot? Effective(EquipSlot? slot, bool separateGrenadeSlot) =>
        slot is { Grenade: true } && !separateGrenadeSlot ? new EquipSlot(0, true) : slot;

    private static readonly string[] SlotFlagNames = { "Use All Parents", "Parents Optional", "Item Slot" };
    private const int ItemSlotFlag = 4;

    private static bool IsThrownOutsideTheHands(IRecordEnvironment environment, Radicle.Interop.Record record) =>
        double.TryParse(environment.GetField(record, "WEAP\\AnimationType"), NumberStyles.Float, CultureInfo.InvariantCulture, out var animation)
        && animation is 10 or 11
        && environment.FormLinks(record, "ETYP").Any(key => environment.Winner(key) is { } slot && !TakesAHand(environment, slot));

    private static bool TakesAHand(IRecordEnvironment environment, Radicle.Interop.Record slot) =>
        (Host.RadicleLeveledFormSource.Flags(environment.GetField(slot, "EQUP\\Flags"), SlotFlagNames) & ItemSlotFlag) != 0
        || environment.FormLinks(slot, "PNAM").Count > 0;
}

public delegate EquipSlot? EquipSlotReader(string itemKey);

public sealed record SavedWornEquipment(string Actor, string Item, EquipSlot Slot, bool PreventRemoval);

public sealed record SavedBlockedEquipment(string Actor, string Item);

public sealed record ActorEquipmentSnapshot(IReadOnlyList<SavedWornEquipment> Worn, IReadOnlyList<SavedBlockedEquipment> Blocked)
{
    public IReadOnlyList<SavedBlockedEquipment> Removed { get; init; } = [];
}

public sealed class ActorEquipment
{
    private sealed record Worn(string Item, EquipSlot Slot, bool PreventRemoval);

    private readonly Dictionary<string, List<Worn>> _worn = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _blocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _removed = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string>? Changed;

    public IReadOnlyList<string> WornBy(string actor) =>
        _worn.TryGetValue(actor, out var worn) ? worn.Select(piece => piece.Item).ToArray() : Array.Empty<string>();

    public bool IsEquipped(string actor, string item) => Find(actor, item) is not null;

    public bool IsRemovalPrevented(string actor, string item) => Find(actor, item)?.PreventRemoval == true;

    public bool TrySlotOf(string actor, string item, out EquipSlot slot)
    {
        var worn = Find(actor, item);
        slot = worn?.Slot ?? default;
        return worn is not null;
    }

    public bool IsEquipBlocked(string actor, string item) => _blocked.TryGetValue(actor, out var items) && items.Contains(item);

    public uint OccupiedMask(string actor) =>
        _worn.TryGetValue(actor, out var worn) ? worn.Aggregate(0u, (mask, piece) => mask | piece.Slot.BipedMask) : 0u;

    public bool CanEquip(string actor, string item) => !IsEquipBlocked(actor, item);

    public bool IsOutfitWithheld(string actor, string item) =>
        IsEquipBlocked(actor, item) || _removed.TryGetValue(actor, out var items) && items.Contains(item);

    public IReadOnlyList<string> WithheldFrom(string actor) =>
        (_blocked.GetValueOrDefault(actor) ?? []).Union(_removed.GetValueOrDefault(actor) ?? [], StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool EquipBlockedByPinnedPiece(string actor, EquipSlot slot) =>
        _worn.TryGetValue(actor, out var worn) && worn.Exists(piece => piece.PreventRemoval && Conflicts(slot, piece.Slot));

    public bool CanEquipTo(string actor, string item, EquipSlot slot) =>
        !IsEquipBlocked(actor, item) && !EquipBlockedByPinnedPieceExcluding(actor, item, slot);

    public bool EquipBlockedByPinnedPieceExcluding(string actor, string item, EquipSlot slot) =>
        _worn.TryGetValue(actor, out var worn) && worn.Exists(piece => piece.PreventRemoval && !Same(piece.Item, item) && Conflicts(slot, piece.Slot));

    public bool EquipOk(string actor, string item, EquipSlot slot) =>
        IsEquipped(actor, item) || !EquipBlockedByPinnedPieceExcluding(actor, item, slot);

    public IReadOnlyList<string> Equip(string actor, string item, EquipSlot slot, bool preventRemoval)
    {
        if (!slot.Equippable) throw new ArgumentException("the item has no equip slot", nameof(slot));
        if (!_worn.TryGetValue(actor, out var worn)) _worn[actor] = worn = new List<Worn>();
        var at = worn.FindIndex(piece => Same(piece.Item, item));
        if (at >= 0)
        {
            if (_blocked.TryGetValue(actor, out var cleared)) cleared.Remove(item);
            if (_removed.TryGetValue(actor, out var returned)) returned.Remove(item);
            worn[at] = worn[at] with { PreventRemoval = preventRemoval };
            return Array.Empty<string>();
        }
        if (EquipBlockedByPinnedPieceExcluding(actor, item, slot)) return Array.Empty<string>();
        if (_blocked.TryGetValue(actor, out var blocked)) blocked.Remove(item);
        if (_removed.TryGetValue(actor, out var restored)) restored.Remove(item);
        var displaced = worn.Where(piece => !piece.PreventRemoval && Conflicts(slot, piece.Slot)).ToArray();
        foreach (var piece in displaced) worn.Remove(piece);
        foreach (var piece in displaced) Remember(_removed, actor, piece.Item);
        worn.Add(new Worn(item, slot, preventRemoval));
        Changed?.Invoke(actor);
        return displaced.Select(piece => piece.Item).ToArray();
    }

    public IReadOnlyList<string> EquipForced(string actor, string item, EquipSlot slot, bool preventRemoval) =>
        Equip(actor, item, slot, preventRemoval);

    public bool Unequip(string actor, string item, bool preventEquip = false)
    {
        if (preventEquip) Remember(_blocked, actor, item);
        if (IsRemovalPrevented(actor, item)) return false;
        Remember(_removed, actor, item);
        if (!_worn.TryGetValue(actor, out var worn) || worn.RemoveAll(piece => Same(piece.Item, item)) == 0) return false;
        Changed?.Invoke(actor);
        return true;
    }

    private static void Remember(Dictionary<string, HashSet<string>> memory, string actor, string item)
    {
        if (!memory.TryGetValue(actor, out var items)) memory[actor] = items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        items.Add(item);
    }

    public IReadOnlyList<string> UnequipSlot(string actor, int slot) =>
        slot is < 0 or > 31 ? Array.Empty<string>() : RemoveWhere(actor, piece => !piece.PreventRemoval && (piece.Slot.BipedMask & (1u << slot)) != 0, remember: true);

    public IReadOnlyList<string> UnequipAll(string actor) => RemoveWhere(actor, piece => !piece.PreventRemoval, remember: true);

    public void DropPinnedGrenades(string actor) => RemoveWhere(actor, piece => piece.Slot.Grenade && piece.PreventRemoval);

    public IReadOnlyList<string> Reconcile(string actor, Func<string, int> held) =>
        RemoveWhere(actor, piece => held(piece.Item) <= 0, remember: true);

    public ActorEquipmentSnapshot Capture() => new(
        _worn.SelectMany(pair => pair.Value.Select(piece => new SavedWornEquipment(pair.Key, piece.Item, piece.Slot, piece.PreventRemoval))).ToArray(),
        _blocked.SelectMany(pair => pair.Value.Select(item => new SavedBlockedEquipment(pair.Key, item))).ToArray())
    {
        Removed = _removed.SelectMany(pair => pair.Value.Select(item => new SavedBlockedEquipment(pair.Key, item))).ToArray(),
    };

    public void RestoreSnapshot(ActorEquipmentSnapshot snapshot)
    {
        var restoredWorn = new Dictionary<string, List<Worn>>(StringComparer.OrdinalIgnoreCase);
        var restoredBlocked = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in snapshot.Worn)
        {
            RestoreWorn(restoredWorn, entry);
        }
        foreach (var entry in snapshot.Blocked)
        {
            RestoreBlocked(restoredWorn, restoredBlocked, entry);
        }
        Clear();
        foreach (var pair in restoredWorn) _worn.Add(pair.Key, pair.Value);
        foreach (var pair in restoredBlocked) _blocked.Add(pair.Key, pair.Value);
        foreach (var entry in snapshot.Removed) Remember(_removed, entry.Actor, entry.Item);
    }

    private static void RestoreWorn(Dictionary<string, List<Worn>> restoredWorn, SavedWornEquipment entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Actor) || string.IsNullOrWhiteSpace(entry.Item) || !entry.Slot.Equippable)
            throw new FormatException("invalid or conflicting worn equipment");
        if (!restoredWorn.TryGetValue(entry.Actor, out var worn)) restoredWorn[entry.Actor] = worn = new List<Worn>();
        if (worn.Exists(piece => Same(piece.Item, entry.Item))) throw new FormatException("invalid or conflicting worn equipment");
        if (worn.Exists(piece => Conflicts(entry.Slot, piece.Slot))) throw new FormatException("invalid or conflicting worn equipment");
        worn.Add(new Worn(entry.Item, entry.Slot, entry.PreventRemoval));
    }

    private static void RestoreBlocked(Dictionary<string, List<Worn>> restoredWorn, Dictionary<string, HashSet<string>> restoredBlocked, SavedBlockedEquipment entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Actor) || string.IsNullOrWhiteSpace(entry.Item))
            throw new FormatException("invalid or duplicate blocked equipment");
        var wornUnpinned = restoredWorn.TryGetValue(entry.Actor, out var existing) && existing.Exists(piece => Same(piece.Item, entry.Item) && !piece.PreventRemoval);
        if (wornUnpinned) throw new FormatException("invalid or duplicate blocked equipment");
        if (!restoredBlocked.TryGetValue(entry.Actor, out var blocked)) restoredBlocked[entry.Actor] = blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!blocked.Add(entry.Item)) throw new FormatException("invalid or duplicate blocked equipment");
    }

    public void Clear()
    {
        _worn.Clear();
        _blocked.Clear();
        _removed.Clear();
    }

    private IReadOnlyList<string> RemoveWhere(string actor, Func<Worn, bool> predicate, bool remember = false)
    {
        if (!_worn.TryGetValue(actor, out var worn)) return Array.Empty<string>();
        var gone = worn.Where(predicate).ToArray();
        foreach (var piece in gone) worn.Remove(piece);
        // Constraint: removals are recorded before Changed, so an equip made by a listener clears them.
        if (remember)
            foreach (var piece in gone) Remember(_removed, actor, piece.Item);
        if (gone.Length > 0) Changed?.Invoke(actor);
        return gone.Select(piece => piece.Item).ToArray();
    }

    private Worn? Find(string actor, string item) =>
        _worn.TryGetValue(actor, out var worn) ? worn.Find(piece => Same(piece.Item, item)) : null;

    private static bool Conflicts(EquipSlot incoming, EquipSlot wornPiece) =>
        (incoming.Weapon && wornPiece.Weapon) || (incoming.Grenade && wornPiece.Grenade) || (wornPiece.BipedMask & incoming.BipedMask) != 0;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
