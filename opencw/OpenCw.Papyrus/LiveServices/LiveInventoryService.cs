using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Papyrus.LiveServices;

public sealed class LiveInventoryService(
    IReferenceInventoryAccess access, ActorEquipment equipment, ObjectModStack mods, ReferenceItemEvents events,
    EquipSlotReader slotOf, Func<string, InventoryItemEntry?> itemInfo,
    Func<string, IReadOnlyCollection<string>?> keywords, Action<string, string?> onEquip) : IInventoryService
{
    public int GetItemCount(string containerRefKey, string itemKey) =>
        Valid(containerRefKey, itemKey) ? access.Count(containerRefKey, itemKey) : 0;

    public bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false)
    {
        if (!Valid(containerRefKey, itemKey) || count <= 0 || !access.TryAdd(containerRefKey, itemKey, count)) return false;
        events.ItemAdded(containerRefKey, itemKey, count, null);
        return true;
    }

    public bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null)
    {
        if (!Valid(containerRefKey, itemKey) || count <= 0 || (targetContainerRefKey is not null && string.IsNullOrWhiteSpace(targetContainerRefKey))) return false;
        var moved = access.Move(containerRefKey, targetContainerRefKey, itemKey, count);
        if (moved <= 0) return false;
        Transferred(containerRefKey, targetContainerRefKey, [(itemKey, moved)]);
        return true;
    }

    public bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false)
    {
        if (string.IsNullOrWhiteSpace(containerRefKey) || (targetContainerRefKey is not null && string.IsNullOrWhiteSpace(targetContainerRefKey))) return false;
        var before = access.Held(containerRefKey).ToArray();
        if (access.Move(containerRefKey, targetContainerRefKey, null, int.MaxValue) <= 0) return false;
        Transferred(containerRefKey, targetContainerRefKey, before);
        return true;
    }

    private void Transferred(string from, string? to, IEnumerable<(string Item, int Count)> moved)
    {
        foreach (var (item, count) in moved)
        {
            if (count <= 0) continue;
            events.ItemRemoved(from, item, count, to);
            if (to is not null) events.ItemAdded(to, item, count, from);
            if (access.Count(from, item) == 0) mods.MoveItem(from, to, item);
        }
        foreach (var item in equipment.Reconcile(from, item => access.Count(from, item))) events.ItemUnequipped(from, item);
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
        if (slotOf(itemKey) is not { Equippable: true } slot) return false;
        if (access.Count(actorRefKey, itemKey) <= 0 && !AddItem(actorRefKey, itemKey, 1, silent)) return false;
        var wasWorn = equipment.IsEquipped(actorRefKey, itemKey);
        foreach (var item in equipment.Equip(actorRefKey, itemKey, slot, preventRemoval)) events.ItemUnequipped(actorRefKey, item);
        if (!wasWorn) events.ItemEquipped(actorRefKey, itemKey);
        return true;
    }

    public bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false)
    {
        if (!Valid(actorRefKey, itemKey) || !equipment.Unequip(actorRefKey, itemKey, preventEquip)) return false;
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
