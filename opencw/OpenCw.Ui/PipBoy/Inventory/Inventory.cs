using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed class InventoryModel : IPipBoyJumpSource
{
    private const string FavouritesFilter = "favourites";

    public const int SingleDropLimit = 5;
    public const string WeightStat = "Weight";
    public const string ValueStat = "Value";
    public const string ChangedMessage = "The inventory changed. Select the item again.";

    private static readonly Dictionary<InventorySort, SortKey<InventoryItem>> SortKeys = new()
    {
        [InventorySort.Name] = new SortKey<InventoryItem>("Name", (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)),
        [InventorySort.Weight] = SortKey<InventoryItem>.By("Weight", item => item.Weight),
        [InventorySort.Value] = SortKey<InventoryItem>.By("Value", item => item.Value),
        [InventorySort.ValuePerWeight] = SortKey<InventoryItem>.By("Value per weight", item => item.ValuePerWeight),
        [InventorySort.Recent] = SortKey<InventoryItem>.By("Recent", item => item.Recent),
    };

    private readonly List<InventoryItem> _items;
    private readonly MenuList<InventoryItem> _list;
    private readonly InventoryFavouriteSlots _favourites;

    public InventoryModel(
        IEnumerable<InventoryItem> items,
        int slotCount = OpenCommonwealth.Services.Ui.PipBoy.PlayerFavourites.SlotCount,
        IFavouriteStore? store = null,
        double capacity = double.PositiveInfinity,
        OpenCommonwealth.Services.Ui.PipBoy.IFavouritesService? favourites = null)
    {
        _items = items.ToList();
        _favourites = new InventoryFavouriteSlots(slotCount, store, favourites);
        Capacity = capacity;
        _list = new MenuList<InventoryItem>(_items, item => item.RowKey, item => item.Name + " " + item.Category, item => item.Category);
        SetSort(InventorySort.Name);
    }

    public MenuList<InventoryItem> View => _list;

    public IReadOnlyList<InventoryItem> Items => _items;

    public PipBoyTab Tab => PipBoyTab.Inventory;

    public string? CurrentKey => _list.Current?.RowKey;

    private double _capacity;

    public double Capacity
    {
        get => CapacitySource?.Invoke() ?? _capacity;
        set => _capacity = value;
    }

    public Func<double>? CapacitySource { get; set; }

    public string? Category { get; private set; }

    public bool FavouritesOnly { get; private set; }

    public InventorySort Sort { get; private set; }

    public bool SortDescending { get; private set; }

    public int SlotCount => _favourites.Count;

    public int Revision { get; private set; }

    public int Jumps { get; private set; }

    public IComponentSearchTags SearchTags { get; set; } = new ComponentSearchTags();

    public event Action<ComponentFavoriteEvent>? ComponentFavouriteChanged;

    public IReadOnlyList<JunkComponentEntry> JunkComponents() => JunkComponentAggregator.Build(_items, SearchTags);

    public bool IsComponentTagged(string componentId) => SearchTags.IsTagged(componentId);

    public bool HasTaggedComponent(InventoryItem item) => JunkComponentAggregator.HasTaggedComponent(item, SearchTags);

    public ComponentFavoriteEvent? ToggleComponentTag(string componentId, string componentName = "")
    {
        if (string.IsNullOrWhiteSpace(componentId))
            return null;
        var tagged = SearchTags.Toggle(componentId, componentName);
        var raised = new ComponentFavoriteEvent(componentId, componentName, tagged);
        ComponentFavouriteChanged?.Invoke(raised);
        return raised;
    }

    public QuantitySelector? Quantity { get; private set; }

    public string? Message { get; private set; }

    public WeightSummary Burden => new(_items.Sum(item => item.Weight * item.Count), Capacity);

    public IReadOnlyList<string> Categories => InventoryCategories.Sorted(_items.Select(item => item.Category));

    public void SetSearch(string? query) => _list.SetSearch(query);

    public void SetCategory(string? category)
    {
        Category = category;
        _list.SetCategory(category);
    }

    public void SetFavouritesOnly(bool on)
    {
        FavouritesOnly = on;
        _list.SetFilter(FavouritesFilter, on ? item => SlotOf(item.RowKey) > 0 : null);
    }

    public void SetSort(InventorySort sort, bool? descending = null)
    {
        Sort = sort;
        SortDescending = descending ?? sort is InventorySort.Value or InventorySort.ValuePerWeight or InventorySort.Recent;
        _list.SetSort(KeyFor(sort), SortDescending);
    }

    public bool Select(string key)
    {
        var item = _items.Find(candidate => candidate.RowKey == key) ?? _items.Find(candidate => candidate.Id == key);
        if (item is null)
            return false;
        if (!_list.Visible.Contains(item))
        {
            _list.SetSearch(null);
            SetCategory(Category is null ? null : item.Category);
            SetFavouritesOnly(false);
        }
        var index = _list.Visible.ToList().FindIndex(candidate => candidate.RowKey == item.RowKey);
        return _list.SelectVisible(index);
    }

    public bool Jump(string key)
    {
        if (!Select(key))
            return false;
        Jumps++;
        return true;
    }

    public IReadOnlyList<PipBoySearchHit> Search(IReadOnlyList<string> tokens) =>
        _items.Where(item => ListSearch.Matches(item.Name + " " + item.Category, tokens))
              .Select(item => new PipBoySearchHit(
                  PipBoyTab.Inventory,
                  item.RowKey,
                  item.Name,
                  string.Create(CultureInfo.InvariantCulture, $"{item.Category} x{item.Count}")))
              .ToArray();

    public void Upsert(InventoryItem item)
    {
        var index = _items.FindIndex(candidate => candidate.RowKey == item.RowKey);
        if (index >= 0) _items[index] = item;
        else _items.Add(item);
        if (item.Count <= 0) _favourites.Remove(item.RowKey);
        _items.RemoveAll(candidate => candidate.Count <= 0);
        Revision++;
        if (Quantity is { } open && !_items.Exists(candidate => candidate.RowKey == open.ItemId))
            Quantity = null;
        _list.Refresh();
    }

    public void Sync(IEnumerable<InventoryItem> items)
    {
        _items.Clear();
        _items.AddRange(items.Where(item => item.Count > 0));
        _favourites.RefreshFromService();
        _favourites.Prune(key => _items.Exists(item => item.RowKey == key || item.Id == key));
        Revision++;
        if (Quantity is { } open && !_items.Exists(candidate => candidate.RowKey == open.ItemId))
            Quantity = null;
        _list.Refresh();
    }

    public void SetCount(string id, int count)
    {
        var item = _items.Find(candidate => candidate.RowKey == id) ?? _items.Find(candidate => candidate.Id == id);
        if (item is not null)
            Upsert(item with { Count = count });
    }

    public void SetEquipped(string id, bool equipped)
    {
        var item = _items.Find(candidate => candidate.RowKey == id) ?? _items.Find(candidate => candidate.Id == id);
        if (item is null)
            return;
        if (equipped)
        {
            for (var i = 0; i < _items.Count; i++)
            {
                if (_items[i].Equipped && _items[i].SharesSlotWith(item))
                    _items[i] = _items[i] with { Equipped = false };
            }
        }
        Upsert(item with { Equipped = equipped });
    }

    private ItemState? EventState(InventoryItem? item)
    {
        if (item is null)
            return null;
        if (item.State is { IsPlain: false })
            return item.State;
        return _items.Any(other => !ReferenceEquals(other, item)
            && string.Equals(other.Id, item.Id, StringComparison.OrdinalIgnoreCase))
            ? ItemState.Plain
            : null;
    }

    public InventoryEvent? Use() =>
        _list.Current is { Usable: true } item ? new InventoryEvent(InventoryEventKind.Use, item.Id, State: EventState(item)) : null;

    public InventoryEvent? Read() =>
        _list.Current is { Readable: true } item ? new InventoryEvent(InventoryEventKind.Read, item.Id) : null;

    public InventoryEvent? PlayHolotape() =>
        _list.Current is { } item && IsNote(item) ? new InventoryEvent(InventoryEventKind.PlayHolotape, item.Id) : null;

    public InventoryEvent? StopHolotape() =>
        _list.Current is { } item && IsNote(item) ? new InventoryEvent(InventoryEventKind.StopHolotape, item.Id) : null;

    public InventoryEvent? InspectNote() =>
        _list.Current is { } item && IsNote(item) ? new InventoryEvent(InventoryEventKind.InspectNote, item.Id) : null;

    public static bool IsNote(InventoryItem item) => item.IsHolotape;

    public InventoryEvent? Equip() =>
        _list.Current is { Equippable: true, Equipped: false } item ? new InventoryEvent(InventoryEventKind.Equip, item.Id, State: EventState(item)) : null;

    public InventoryEvent? Unequip() =>
        _list.Current is { Equipped: true } item ? new InventoryEvent(InventoryEventKind.Unequip, item.Id, State: EventState(item)) : null;

    public InventoryEvent? Drop(int count = 1)
    {
        if (_list.Current is not { } item || count <= 0)
            return null;
        return new InventoryEvent(InventoryEventKind.Drop, item.Id, Math.Min(count, item.Count), State: item.State ?? EventState(item));
    }

    public InventoryEvent? BeginDrop()
    {
        Message = null;
        if (Quantity is not null || _list.Current is not { } item)
            return null;
        if (item.Count <= SingleDropLimit)
            return Drop(1);
        Quantity = new QuantitySelector(item.RowKey, item.Count, Revision);
        return null;
    }

    public bool StepQuantity(int direction, QuantityStep step) => Quantity?.Step(direction, step) ?? false;

    public InventoryEvent? ConfirmDrop()
    {
        if (Quantity is not { } selector)
            return null;
        Quantity = null;
        if (selector.Revision != Revision || _items.Find(item => item.RowKey == selector.ItemId) is not { } item)
        {
            Message = ChangedMessage;
            return null;
        }
        Message = null;
        return new InventoryEvent(InventoryEventKind.Drop, item.Id, selector.Value, State: item.State ?? EventState(item));
    }

    public bool CancelDrop()
    {
        if (Quantity is null)
            return false;
        Quantity = null;
        Message = null;
        return true;
    }

    public InventoryItem? ItemInSlot(int slot) =>
        IdAt(slot) is { } key ? (_items.Find(item => item.RowKey == key) ?? _items.Find(item => item.Id == key)) : null;

    public int SlotOf(string id)
    {
        _favourites.RefreshFromService();
        var exact = _favourites.SlotOf(id);
        if (exact > 0)
            return exact;
        return _items.Exists(item => item.RowKey != id && string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
            ? 0
            : _favourites.SlotOfItemId(id);
    }

    public string? IdAt(int slot)
    {
        _favourites.RefreshFromService();
        return _favourites.IdAt(slot);
    }

    public InventoryEvent? AssignFavourite(int slot)
    {
        if (_list.Current is not { } item || !_favourites.Assign(slot, item.RowKey, item.Id, item.State))
            return null;
        _list.Refresh();
        return new InventoryEvent(InventoryEventKind.AssignFavourite, item.Id, 1, slot, EventState(item));
    }

    public InventoryEvent? UnassignFavourite(int slot)
    {
        if (_favourites.Unassign(slot) is not { } key)
            return null;
        _list.Refresh();
        var item = _items.Find(candidate => candidate.RowKey == key);
        return new InventoryEvent(InventoryEventKind.UnassignFavourite, item?.Id ?? key, 1, slot, EventState(item));
    }

    public InventoryEvent? ToggleFavouriteCurrent()
    {
        if (_list.Current is not { } item)
            return null;
        var slot = SlotOf(item.RowKey);
        if (slot > 0)
            return UnassignFavourite(slot);
        var free = _favourites.FirstFreeSlot();
        return free == 0 ? null : AssignFavourite(free);
    }

    public InventoryEvent? QuickEquip(int slot)
    {
        if (ItemInSlot(slot) is not { } item)
            return null;
        if (item.Equippable)
            return new InventoryEvent(item.Equipped ? InventoryEventKind.Unequip : InventoryEventKind.Equip, item.Id, State: EventState(item));
        return item.Usable ? new InventoryEvent(InventoryEventKind.Use, item.Id, State: EventState(item)) : null;
    }

    public InventoryItem? EquippedCounterpart()
    {
        if (_list.Current is not { Equippable: true, Equipped: false } item)
            return null;
        return _items.Find(candidate => candidate.Equipped && candidate.SharesSlotWith(item));
    }

    public CompareView<InventoryItem>? CompareWithEquipped() =>
        EquippedCounterpart() is { } worn && _list.Current is { } item ? Compare(worn, item) : null;

    public static CompareView<InventoryItem> Compare(InventoryItem left, InventoryItem right)
    {
        var stats = new List<CompareStat<InventoryItem>>();
        foreach (var stat in left.StatList.Concat(right.StatList).Where(stat => stat.Text is null).DistinctBy(stat => stat.Name))
        {
            var name = stat.Name;
            stats.Add(new CompareStat<InventoryItem>(name, item => item.StatList.FirstOrDefault(s => s.Name == name)?.Value ?? 0, stat.HigherIsBetter));
        }
        stats.Add(new CompareStat<InventoryItem>(WeightStat, item => item.Weight, false));
        stats.Add(new CompareStat<InventoryItem>(ValueStat, item => item.Value, true));
        return new CompareView<InventoryItem>(left, right, stats);
    }

    private static SortKey<InventoryItem> KeyFor(InventorySort sort) =>
        SortKeys.TryGetValue(sort, out var key) ? key : throw new ArgumentOutOfRangeException(nameof(sort), sort, null);
}
