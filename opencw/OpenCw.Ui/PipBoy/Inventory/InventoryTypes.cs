using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public enum InventoryActionStatus { Done, Refused }

public sealed record InventoryActionResult(InventoryActionStatus Status, string Message)
{
    public IReadOnlyList<string> Skipped { get; init; } = [];

    public bool Done => Status == InventoryActionStatus.Done;
}

public sealed record DroppedItem(string Id, string BaseType, ItemState State, int Count);

public sealed record ItemStat(string Name, double Value, bool HigherIsBetter = true, string? DisplayValue = null)
{
    public const string DurationSuffix = " duration";

    public string? Text { get; init; }
}

public sealed record InventoryItem(
    string Id,
    string Name,
    string Category,
    double Weight,
    double Value,
    int Count = 1,
    bool Equipped = false)
{
    public int Recent { get; init; }

    public string? EquipSlot { get; init; }

    public uint EquipMask { get; init; }

    public bool Equippable { get; init; }

    public bool Usable { get; init; }

    public IReadOnlyList<ItemStat>? Stats { get; init; }

    public IReadOnlyList<JunkComponent>? Components { get; init; }

    public bool Readable { get; init; }

    public ItemState? State { get; init; }

    public bool IsHolotape { get; init; }

    public string EquipKey => EquipSlot ?? Category;

    public bool SharesSlotWith(InventoryItem other) =>
        EquipMask != 0 && other.EquipMask != 0 ? (EquipMask & other.EquipMask) != 0 : EquipKey == other.EquipKey;

    public string RowKey => ItemStateRow.KeyOf(Id, State);

    public double ValuePerWeight => Weight > 0 ? Value / Weight : Value > 0 ? double.PositiveInfinity : 0;

    public IReadOnlyList<ItemStat> StatList => Stats ?? Array.Empty<ItemStat>();
}

public static class ItemStateRow
{
    public static string KeyOf(string id, ItemState? state)
    {
        if (state is null || state.IsPlain)
            return id;
        var mods = string.Join(",", state.Mods.Select(Encode));
        var extra = state.StolenOwner is null && state.Charge is null && state.Enchantment is null && !state.IsQuestItem && state.FromAlias is null
            && state.ExtraAmmo is null && state.TextDisplayTokens is null
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture,
                $"|{Encode(state.StolenOwner)}|{(state.Charge is { } c ? c.ToString("R", CultureInfo.InvariantCulture) : string.Empty)}|{Encode(state.Enchantment)}|{(state.IsQuestItem ? "1" : "0")}|{Encode(state.FromAlias)}|{(state.ExtraAmmo is { } a ? a.ToString(CultureInfo.InvariantCulture) : string.Empty)}|{Encode(state.TextDisplayTokens)}");
        return string.Create(CultureInfo.InvariantCulture, $"{Encode(id)}|{state.Mods.Count}:{mods}|{state.Condition:R}|{state.Rank}|{Encode(state.CustomName)}{extra}");
    }

    private static string Encode(string? value) => value is null ? "-" : $"{value.Length}:{value}";

    public static bool Matches(string rowKey, string id, ItemState? state) =>
        string.Equals(rowKey, KeyOf(id, state), StringComparison.OrdinalIgnoreCase);
}

public enum InventorySort
{
    Name,
    Weight,
    Value,
    ValuePerWeight,
    Recent,
}

public enum InventoryEventKind
{
    Use,
    Equip,
    Unequip,
    Drop,
    AssignFavourite,
    UnassignFavourite,
    PlayHolotape,
    StopHolotape,
    InspectNote,
    Read,
}

public sealed record InventoryEvent(InventoryEventKind Kind, string ItemId, int Count = 1, int Slot = 0, ItemState? State = null)
{
    public string RowKey => ItemStateRow.KeyOf(ItemId, State);
}

public sealed record WeightSummary(double Carried, double Capacity)
{
    public double Remaining => Capacity - Carried;

    public bool IsOverEncumbered => Capacity >= 0 && Carried > Capacity;
}

internal sealed class InventoryFavouriteSlots
{
    private const string SlotPrefixSeparator = ":";

    private readonly string?[] _slots;
    private readonly IFavouriteStore? _store;
    private readonly OpenCommonwealth.Services.Ui.PipBoy.IFavouritesService? _favourites;

    public InventoryFavouriteSlots(int slotCount, IFavouriteStore? store, OpenCommonwealth.Services.Ui.PipBoy.IFavouritesService? favourites = null)
    {
        _slots = new string?[Math.Max(slotCount, 0)];
        _store = store;
        _favourites = favourites;
        Load();
        SyncFromService();
    }

    private void SyncFromService()
    {
        if (_favourites is null)
            return;
        for (var i = 0; i < _slots.Length; i++)
            _slots[i] = i < _favourites.Slots.Count && _favourites.Slots[i] is { } held
                ? ItemStateRow.KeyOf(held.ItemId, held.State)
                : null;
    }

    public void RefreshFromService() => SyncFromService();

    public int Count => _slots.Length;

    public string? IdAt(int slot) =>
        slot >= 1 && slot <= _slots.Length ? _slots[slot - 1] : null;

    public int SlotOf(string id) => Array.IndexOf(_slots, id) + 1;

    public int SlotOfItemId(string itemId)
    {
        if (_favourites is null)
            return 0;
        for (var i = 0; i < _slots.Length && i < _favourites.Slots.Count; i++)
            if (_favourites.Slots[i] is { } held && Same(held.ItemId, itemId))
                return i + 1;
        return 0;
    }

    public bool Assign(int slot, string id, ItemState? state = null) =>
        Assign(slot, ItemStateRow.KeyOf(id, state), id, state);

    public bool Assign(int slot, string key, string itemId, ItemState? state)
    {
        SyncFromService();
        if (slot < 1 || slot > _slots.Length)
            return false;
        var previous = SlotOf(key);
        if (previous == 0 && state is null)
            previous = SlotOfItemId(itemId);
        if (previous > 0)
            _slots[previous - 1] = null;
        _slots[slot - 1] = key;
        if (_favourites is not null)
            _favourites.Assign(slot, itemId, state ?? PreservedState(slot, itemId, previous));
        Save();
        return true;
    }

    private ItemState? PreservedState(int slot, string id, int previousSlot)
    {
        if (_favourites is null)
            return null;
        if (previousSlot > 0 && _favourites.At(previousSlot) is { } held && Same(held.ItemId, id))
            return held.State;
        if (_favourites.At(slot) is { } occupant && Same(occupant.ItemId, id))
            return occupant.State;
        return null;
    }

    public string? Unassign(int slot)
    {
        SyncFromService();
        if (slot < 1 || slot > _slots.Length || _slots[slot - 1] is not { } id)
            return null;
        _slots[slot - 1] = null;
        if (_favourites is not null)
            _favourites.Unassign(slot);
        Save();
        return id;
    }

    public int FirstFreeSlot()
    {
        var index = Array.IndexOf(_slots, null);
        return index < 0 ? 0 : index + 1;
    }

    public void Remove(string id)
    {
        SyncFromService();
        var slot = SlotOf(id);
        if (slot > 0)
        {
            _slots[slot - 1] = null;
            if (_favourites is not null)
                _favourites.Unassign(slot);
        }
        Save();
    }

    public void Prune(Func<string, bool> exists)
    {
        SyncFromService();
        var changed = false;
        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] is { } id && !exists(id))
            {
                _slots[i] = null;
                changed = true;
            }
        }
        if (changed && _favourites is not null)
            _favourites.Prune(exists);
        Save();
    }

    private void Load()
    {
        if (_store is null)
            return;
        foreach (var entry in _store.Load())
        {
            var split = entry.IndexOf(SlotPrefixSeparator, StringComparison.Ordinal);
            if (split <= 0 || !int.TryParse(entry.AsSpan(0, split), NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
                continue;
            var id = entry[(split + 1)..];
            if (slot < 1 || slot > _slots.Length || id.Length == 0 || _slots[slot - 1] is not null || Array.IndexOf(_slots, id) >= 0)
                continue;
            _slots[slot - 1] = id;
        }
    }

    private void Save()
    {
        if (_store is null)
            return;
        SyncFromService();
        var entries = _favourites is not null
            ? _favourites.Slots
                .Select((held, index) => held is null ? null : string.Create(CultureInfo.InvariantCulture, $"{index + 1}{SlotPrefixSeparator}{held.ItemId}"))
                .OfType<string>()
                .ToArray()
            : _slots
                .Select((id, index) => id is null ? null : string.Create(CultureInfo.InvariantCulture, $"{index + 1}{SlotPrefixSeparator}{id}"))
                .OfType<string>()
                .ToArray();
        _store.Save(entries);
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
