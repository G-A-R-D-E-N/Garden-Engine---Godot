using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public interface IInventoryCatalog
{
    InventoryItemEntry? FindItem(string itemKey);
    bool HasKeyword(string itemKey, string keywordKey);
}

public sealed class InventoryService(IInventoryCatalog? catalog = null) : IInventoryService
{
    private readonly Dictionary<string, Dictionary<string, int>> _containers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _equipped = new(StringComparer.OrdinalIgnoreCase);

    public int GetItemCount(string containerRefKey, string itemKey) =>
        Valid(containerRefKey, itemKey) && _containers.TryGetValue(containerRefKey, out var items)
            ? items.GetValueOrDefault(itemKey)
            : 0;

    public bool AddItem(string containerRefKey, string itemKey, int count, bool silent = false)
    {
        if (!Valid(containerRefKey, itemKey) || count <= 0) return false;
        if (!_containers.TryGetValue(containerRefKey, out var items))
        {
            items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            _containers[containerRefKey] = items;
        }
        items[itemKey] = (int)Math.Min((long)items.GetValueOrDefault(itemKey) + count, int.MaxValue);
        return true;
    }

    public bool RemoveItem(string containerRefKey, string itemKey, int count, bool silent = false, string? targetContainerRefKey = null)
    {
        if (count <= 0 || GetItemCount(containerRefKey, itemKey) < count) return false;
        if (targetContainerRefKey is not null)
        {
            if (string.IsNullOrWhiteSpace(targetContainerRefKey)) return false;
            if (string.Equals(containerRefKey, targetContainerRefKey, StringComparison.OrdinalIgnoreCase)) return true;
            if ((long)GetItemCount(targetContainerRefKey, itemKey) + count > int.MaxValue) return false;
        }
        var items = _containers[containerRefKey];
        var left = items[itemKey] - count;
        if (left == 0)
        {
            items.Remove(itemKey);
            _equipped.GetValueOrDefault(containerRefKey)?.Remove(itemKey);
        }
        else items[itemKey] = left;
        if (!string.IsNullOrWhiteSpace(targetContainerRefKey)) AddItem(targetContainerRefKey, itemKey, count, silent);
        return true;
    }

    public bool RemoveAllItems(string containerRefKey, string? targetContainerRefKey = null, bool keepOwnership = false)
    {
        if (string.IsNullOrWhiteSpace(containerRefKey)) return false;
        if (targetContainerRefKey is not null && string.IsNullOrWhiteSpace(targetContainerRefKey)) return false;
        if (string.Equals(containerRefKey, targetContainerRefKey, StringComparison.OrdinalIgnoreCase)) return true;
        if (!_containers.TryGetValue(containerRefKey, out var items)) return true;
        if (targetContainerRefKey is not null && items.Any(entry => (long)GetItemCount(targetContainerRefKey, entry.Key) + entry.Value > int.MaxValue)) return false;
        _containers.Remove(containerRefKey);
        _equipped.Remove(containerRefKey);
        if (targetContainerRefKey is null) return true;
        foreach (var (itemKey, count) in items) AddItem(targetContainerRefKey, itemKey, count, true);
        return true;
    }

    public bool EquipItem(string actorRefKey, string itemKey, bool preventRemoval = false, bool silent = false)
    {
        if (GetItemCount(actorRefKey, itemKey) <= 0) return false;
        if (!_equipped.TryGetValue(actorRefKey, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _equipped[actorRefKey] = set;
        }
        set.Add(itemKey);
        return true;
    }

    public bool UnequipItem(string actorRefKey, string itemKey, bool preventEquip = false, bool silent = false) =>
        Valid(actorRefKey, itemKey) && _equipped.TryGetValue(actorRefKey, out var set) && set.Remove(itemKey);

    public bool IsItemEquipped(string actorRefKey, string itemKey) =>
        Valid(actorRefKey, itemKey) && _equipped.TryGetValue(actorRefKey, out var set) && set.Contains(itemKey);

    public IReadOnlyList<InventoryItemEntry> GetInventoryItems(string containerRefKey)
    {
        if (string.IsNullOrWhiteSpace(containerRefKey) || !_containers.TryGetValue(containerRefKey, out var items))
        {
            return Array.Empty<InventoryItemEntry>();
        }
        var entries = new List<InventoryItemEntry>(items.Count);
        foreach (var (itemKey, count) in items)
        {
            var info = catalog?.FindItem(itemKey);
            entries.Add(new InventoryItemEntry(
                itemKey,
                info?.DisplayName ?? itemKey,
                count,
                info?.Weight ?? 0.0,
                info?.Value ?? 0,
                IsItemEquipped(containerRefKey, itemKey),
                info?.IsQuestItem ?? false,
                info?.IsFavorite ?? false));
        }
        return entries;
    }

    public double GetTotalWeight(string containerRefKey)
    {
        var total = 0.0;
        foreach (var entry in GetInventoryItems(containerRefKey)) total += entry.Weight * entry.Count;
        return total;
    }

    public bool HasKeywordInInventory(string containerRefKey, string keywordKey)
    {
        if (catalog is null || string.IsNullOrWhiteSpace(keywordKey)) return false;
        foreach (var entry in GetInventoryItems(containerRefKey))
        {
            if (catalog.HasKeyword(entry.ItemKey, keywordKey)) return true;
        }
        return false;
    }

    private static bool Valid(string container, string item) =>
        !string.IsNullOrWhiteSpace(container) && !string.IsNullOrWhiteSpace(item);
}
