using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.LiveServices;

public sealed record WorldItem(string Item, int Count, Action<string> MoveTo, object? State = null);

public sealed class LiveInventoryService(
    IReferenceInventoryAccess access, ActorEquipment equipment, ObjectModStack mods, ReferenceItemEvents events,
    EquipSlotReader slotOf, Func<string, InventoryItemEntry?> itemInfo,
    Func<string, IReadOnlyCollection<string>?> keywords, Action<string, string?> onEquip) : IInventoryService
{
    public Func<string, WorldItem?>? WorldItems { get; set; }

    public Action<string>? Warn { get; set; }

    public Func<string, string, bool>? Consume { get; set; }

    public bool AddReference(string containerRefKey, string itemRefKey, bool silent = false)
    {
        var found = WorldItems?.Invoke(itemRefKey);
        if (found is null && access.ReferenceHolding(itemRefKey) is { } held
            && (In(containerRefKey, itemRefKey) is not null || RemoveItem(held.Holder, itemRefKey, held.Count, silent, containerRefKey))) return true;
        if (found is null)
        {
            Warn?.Invoke($"AddItem could not move {itemRefKey} into {containerRefKey}: the item is not loaded or already taken");
            return false;
        }
        if (!Add(containerRefKey, found.Item, found.Count, found.State, itemRefKey))
        {
            Warn?.Invoke($"AddItem could not move {itemRefKey} into {containerRefKey}: the container refused {found.Count} x {found.Item}");
            return false;
        }
        access.HoldReference(itemRefKey, (containerRefKey, found.Item, found.Count));
        found.MoveTo(containerRefKey);
        return true;
    }

    public int GetItemCount(string containerRefKey, string itemKey)
    {
        if (!Valid(containerRefKey, itemKey)) return 0;
        return In(containerRefKey, itemKey) is { } held
            ? Math.Min(held.Count, access.Count(containerRefKey, held.Item))
            : access.Count(containerRefKey, itemKey);
    }

    public bool HoldsReference(string containerRefKey, string itemRefKey) =>
        Valid(containerRefKey, itemRefKey) && In(containerRefKey, itemRefKey) is not null;

    public bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false) =>
        Add(containerRefKey, itemKey, count, null);

    private bool Add(string containerRefKey, string itemKey, int count, object? state, string? itemReference = null)
    {
        if (!Valid(containerRefKey, itemKey) || count <= 0 || !access.TryAddItem(containerRefKey, itemKey, count, state)) return false;
        events.ItemAdded(containerRefKey, itemKey, count, null, itemReference);
        return true;
    }

    public bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null)
    {
        if (!Valid(containerRefKey, itemKey) || count <= 0 || (targetContainerRefKey is not null && string.IsNullOrWhiteSpace(targetContainerRefKey))) return false;
        var held = In(containerRefKey, itemKey);
        var item = held?.Item ?? itemKey;
        var moved = access.MoveItems(containerRefKey, targetContainerRefKey, item, Math.Min(count, held?.Count ?? count));
        if (moved <= 0) return false;
        if (held is not null) access.HoldReference(itemKey, targetContainerRefKey is null ? null : (targetContainerRefKey, item, moved));
        Transferred(containerRefKey, targetContainerRefKey, [(item, moved)], held is null ? null : itemKey);
        return true;
    }

    private (string Holder, string Item, int Count)? In(string containerRefKey, string itemRefKey) =>
        access.ReferencesIn(containerRefKey).Contains(itemRefKey, StringComparer.OrdinalIgnoreCase)
            && access.ReferenceHolding(itemRefKey) is { } held && access.Count(containerRefKey, held.Item) > 0 ? held : null;

    public bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false)
    {
        if (string.IsNullOrWhiteSpace(containerRefKey) || (targetContainerRefKey is not null && string.IsNullOrWhiteSpace(targetContainerRefKey))) return false;
        var before = access.Held(containerRefKey).ToArray();
        if (access.MoveItems(containerRefKey, targetContainerRefKey, null, int.MaxValue) <= 0) return false;
        Transferred(containerRefKey, targetContainerRefKey, before);
        return true;
    }

    private void Transferred(string from, string? to, IEnumerable<(string Item, int Count)> moved, string? itemReference = null)
    {
        foreach (var (item, count) in moved)
        {
            if (count <= 0) continue;
            events.ItemRemoved(from, item, count, to, itemReference);
            if (to is not null) events.ItemAdded(to, item, count, from, itemReference);
            if (access.Count(from, item) == 0) mods.MoveItem(from, to, item);
            Follow(from, to, item);
        }
        foreach (var item in equipment.Reconcile(from, item => access.Count(from, item))) events.ItemUnequipped(from, item);
    }

    private void Follow(string from, string? to, string item)
    {
        var left = access.Count(from, item);
        foreach (var reference in access.ReferencesIn(from))
        {
            if (access.ReferenceHolding(reference) is not { } held || !string.Equals(held.Item, item, StringComparison.OrdinalIgnoreCase)) continue;
            if (left >= held.Count)
            {
                left -= held.Count;
                continue;
            }
            access.HoldReference(reference, left > 0 ? (from, item, left) : to is null ? null : (to, item, held.Count));
            left = 0;
        }
    }

    public bool EquipItem(string actorRefKey, string itemKey, bool preventRemoval = false, bool silent = false)
    {
        if (string.IsNullOrWhiteSpace(actorRefKey)) return false;
        if (string.IsNullOrEmpty(itemKey))
        {
            onEquip(actorRefKey, null);
            return false;
        }
        if (string.IsNullOrWhiteSpace(itemKey)) return false;
        onEquip(actorRefKey, itemKey);
        if (Consume?.Invoke(actorRefKey, itemKey) == true)
        {
            if (access.Count(actorRefKey, itemKey) > 0) RemoveItem(actorRefKey, itemKey, 1, silent);
            events.ItemEquipped(actorRefKey, itemKey);
            return true;
        }
        if (slotOf(itemKey) is not { Equippable: true } slot) return false;
        if (access.Count(actorRefKey, itemKey) <= 0 && !AddItem(actorRefKey, itemKey, 1, silent)) return false;
        var wasWorn = equipment.IsEquipped(actorRefKey, itemKey);
        var displaced = equipment.EquipForced(actorRefKey, itemKey, slot, preventRemoval);
        if (!equipment.IsEquipped(actorRefKey, itemKey)) return false;
        foreach (var item in displaced.Where(item => !equipment.IsEquipped(actorRefKey, item))) events.ItemUnequipped(actorRefKey, item);
        if (!wasWorn) events.ItemEquipped(actorRefKey, itemKey);
        return true;
    }

    public bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false)
    {
        if (!Valid(actorRefKey, itemKey) || !equipment.Unequip(actorRefKey, itemKey, preventEquip) || equipment.IsEquipped(actorRefKey, itemKey)) return false;
        events.ItemUnequipped(actorRefKey, itemKey);
        return true;
    }

    public bool IsItemEquipped(string actorRefKey, string itemKey) => Valid(actorRefKey, itemKey) && equipment.IsEquipped(actorRefKey, itemKey);

    public IReadOnlyList<InventoryItemEntry> GetInventoryItems(string containerRefKey) =>
        string.IsNullOrWhiteSpace(containerRefKey) ? Array.Empty<InventoryItemEntry>() : access.Held(containerRefKey).Select(stack =>
        {
            var info = itemInfo(stack.Item) ?? new InventoryItemEntry(stack.Item, stack.Item, 0, 0, 0, false, false, false);
            return info with { Count = stack.Count, IsEquipped = equipment.IsEquipped(containerRefKey, stack.Item) };
        }).ToArray();

    public double GetTotalWeight(string containerRefKey) => GetInventoryItems(containerRefKey).Sum(item => item.Count * item.Weight);

    public bool HasKeywordInInventory(string containerRefKey, string keywordKey) =>
        !string.IsNullOrWhiteSpace(containerRefKey) && !string.IsNullOrWhiteSpace(keywordKey) && access.Held(containerRefKey).Any(stack =>
            (mods.Keywords(containerRefKey, stack.Item, keywords(stack.Item)) ?? Array.Empty<string>()).Contains(keywordKey, StringComparer.OrdinalIgnoreCase));

    public void UnequipAll(string actorRefKey)
    {
        foreach (var item in equipment.UnequipAll(actorRefKey)) events.ItemUnequipped(actorRefKey, item);
    }

    public void UnequipSlot(string actorRefKey, int slot)
    {
        foreach (var item in equipment.UnequipSlot(actorRefKey, slot)) events.ItemUnequipped(actorRefKey, item);
    }

    public bool WornHasKeyword(string actorRefKey, string keywordKey) =>
        equipment.WornBy(actorRefKey).Any(item =>
            (keywords(item) ?? Array.Empty<string>()).Contains(keywordKey, StringComparer.OrdinalIgnoreCase));

    public bool AttachModToInventoryItem(string holderRefKey, string itemKey, string modKey) =>
        access.Count(holderRefKey, itemKey) > 0 && mods.Attach(holderRefKey, itemKey, modKey);

    private static bool Valid(string container, string item) => !string.IsNullOrWhiteSpace(container) && !string.IsNullOrWhiteSpace(item);

    public IWorkshopNativeHost? Workshop { get; set; }

    public string? WorkshopKeyOf(string refKey) => Benches("WorkshopKeyOf").WorkshopKey(refKey);

    public IReadOnlyDictionary<string, int>? ComponentYieldOf(string itemKey) => Benches("ComponentYieldOf").ComponentYield(itemKey);

    public IReadOnlyList<string> WorkshopOwnedObjects(string workshopKey, string actorKey) => Benches("WorkshopOwnedObjects").ObjectsOwnedBy(workshopKey, actorKey);

    private IWorkshopNativeHost Benches(string member) => Workshop ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative,
        "IInventoryService." + member, "no workshop host is attached to the live inventory", RefusalReason.MissingService);
}
