using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed record JunkComponent(string Id, string Name, int Count);

public sealed record ComponentFavoriteEvent(string ComponentId, string ComponentName, bool IsTagged);

public interface IComponentSearchTags
{
    IReadOnlyCollection<string> TaggedIds { get; }

    event Action<ComponentFavoriteEvent>? Changed;

    bool IsTagged(string componentId);

    bool Toggle(string componentId, string componentName = "");
}

public sealed class ComponentSearchTags : IComponentSearchTags
{
    public const string TagGlyph = " [*]";
    public const int ScrapperHighlightMinRank = 2;

    private readonly HashSet<string> _tagged = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _workshopTagged = new(StringComparer.OrdinalIgnoreCase);

    public static ComponentSearchTags Current { get; } = new();

    public static Func<string, bool>? ItemTagChecker { get; set; }

    public static bool ItemContainsTaggedComponent(string? itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
            return false;
        if (Current.IsTagged(itemId))
            return true;
        return ItemTagChecker?.Invoke(itemId) == true;
    }

    public static bool ShouldHighlightForScrapper(string? itemId, int scrapperRank) =>
        scrapperRank >= ScrapperHighlightMinRank && ItemContainsTaggedComponent(itemId);

    public IReadOnlyCollection<string> TaggedIds =>
        _workshopTagged.Count == 0
            ? _tagged
            : _tagged.Union(_workshopTagged, StringComparer.OrdinalIgnoreCase).ToArray();

    public event Action<ComponentFavoriteEvent>? Changed;

    public bool IsTagged(string componentId) =>
        !string.IsNullOrWhiteSpace(componentId)
        && (_tagged.Contains(componentId) || _workshopTagged.Contains(componentId));

    public bool Toggle(string componentId, string componentName = "")
    {
        if (string.IsNullOrWhiteSpace(componentId))
            return false;
        var tagged = !IsTagged(componentId);
        if (tagged)
        {
            _tagged.Add(componentId);
        }
        else
        {
            _tagged.Remove(componentId);
            _workshopTagged.Remove(componentId);
        }
        Changed?.Invoke(new ComponentFavoriteEvent(componentId, componentName, tagged));
        return tagged;
    }

    public void SetTagged(string componentId, bool tagged, string componentName = "")
    {
        if (string.IsNullOrWhiteSpace(componentId))
            return;
        var wasTagged = IsTagged(componentId);
        if (tagged)
            _tagged.Add(componentId);
        else
            _tagged.Remove(componentId);
        var nowTagged = IsTagged(componentId);
        if (nowTagged != wasTagged)
            Changed?.Invoke(new ComponentFavoriteEvent(componentId, componentName, nowTagged));
    }

    public void SetWorkshopTagged(string componentId, bool tagged, string componentName = "")
    {
        if (string.IsNullOrWhiteSpace(componentId))
            return;
        var wasTagged = IsTagged(componentId);
        if (tagged)
            _workshopTagged.Add(componentId);
        else
            _workshopTagged.Remove(componentId);
        var nowTagged = IsTagged(componentId);
        if (nowTagged != wasTagged)
            Changed?.Invoke(new ComponentFavoriteEvent(componentId, componentName, nowTagged));
    }

    public void Clear()
    {
        _tagged.Clear();
        _workshopTagged.Clear();
    }
}

public sealed record ComponentOwner(string RowKey, string ItemId, string Name, int ItemCount, int ComponentCount);

public sealed record JunkComponentEntry(
    string Id,
    string Name,
    int Count,
    bool Tagged,
    IReadOnlyList<ComponentOwner> Owners);

public static class JunkComponentAggregator
{
    private sealed class Bucket(string id, string name)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public long Total { get; set; }
        public List<ComponentOwner> Owners { get; } = [];
    }

    public static IReadOnlyList<JunkComponentEntry> Build(IEnumerable<InventoryItem> items, IComponentSearchTags? tags)
    {
        var buckets = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.Count <= 0 || !string.Equals(item.Category, InventoryCategories.Junk, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var part in ComponentsOf(item))
                Accumulate(buckets, item, part);
        }
        return buckets.Values
            .OrderBy(bucket => bucket.Name, StringComparer.OrdinalIgnoreCase)
            .Select(bucket => new JunkComponentEntry(
                bucket.Id,
                bucket.Name,
                (int)Math.Min(bucket.Total, int.MaxValue),
                tags?.IsTagged(bucket.Id) == true,
                bucket.Owners.OrderBy(owner => owner.Name, StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToArray();
    }

    public static bool HasTaggedComponent(InventoryItem item, IComponentSearchTags? tags)
    {
        if (tags is null || !string.Equals(item.Category, InventoryCategories.Junk, StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var part in ComponentsOf(item))
            if (tags.IsTagged(part.Id))
                return true;
        return false;
    }

    private static void Accumulate(Dictionary<string, Bucket> buckets, InventoryItem item, JunkComponent part)
    {
        if (part.Count <= 0 || string.IsNullOrWhiteSpace(part.Id))
            return;
        if (!buckets.TryGetValue(part.Id, out var bucket))
        {
            bucket = new Bucket(part.Id, string.IsNullOrWhiteSpace(part.Name) ? part.Id : part.Name);
            buckets[part.Id] = bucket;
        }
        bucket.Total += (long)part.Count * item.Count;
        bucket.Owners.Add(new ComponentOwner(item.RowKey, item.Id, item.Name, item.Count, part.Count));
    }

    private static IEnumerable<JunkComponent> ComponentsOf(InventoryItem item)
    {
        if (item.Components is { Count: > 0 } explicitParts)
            return explicitParts;
        return item.StatList
            .Where(stat => double.IsFinite(stat.Value) && stat.Value >= 1 && !string.IsNullOrWhiteSpace(stat.Name))
            .Select(stat => new JunkComponent(stat.Name, stat.Name, (int)Math.Floor(stat.Value)));
    }
}
