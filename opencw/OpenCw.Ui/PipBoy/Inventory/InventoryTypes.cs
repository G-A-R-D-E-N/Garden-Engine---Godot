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

public sealed record ItemStat(string Name, double Value, bool HigherIsBetter = true)
{
    public const string DurationSuffix = " duration";
}

public sealed record InventoryItem(
    string Id,
    string Name,
    string Category,
    double Weight,
    double Value,
    int Count = 1,
    bool Equipped = false,
    int Recent = 0,
    string? EquipSlot = null,
    bool Equippable = false,
    bool Usable = false,
    IReadOnlyList<ItemStat>? Stats = null)
{
    public ItemState? State { get; init; }

    public string EquipKey => EquipSlot ?? Category;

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
        var mods = string.Join(",", state.Mods);
        return string.Create(CultureInfo.InvariantCulture, $"{id}|{mods}|{state.Condition:R}|{state.Rank}|{state.CustomName ?? string.Empty}");
    }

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
}

public sealed record InventoryEvent(InventoryEventKind Kind, string ItemId, int Count = 1, int Slot = 0, ItemState? State = null)
{
    public string RowKey => ItemStateRow.KeyOf(ItemId, State);
}

public sealed record WeightSummary(double Carried, double Capacity)
{
    public double Remaining => Capacity - Carried;

    public bool IsOverEncumbered => Capacity > 0 && Carried > Capacity;
}

internal sealed class InventoryFavouriteSlots
{
    private const string SlotPrefixSeparator = ":";

    private readonly string?[] _slots;
    private readonly IFavouriteStore? _store;

    public InventoryFavouriteSlots(int slotCount, IFavouriteStore? store)
    {
        _slots = new string?[Math.Max(slotCount, 0)];
        _store = store;
        Load();
    }

    public int Count => _slots.Length;

    public string? IdAt(int slot) =>
        slot >= 1 && slot <= _slots.Length ? _slots[slot - 1] : null;

    public int SlotOf(string id) => Array.IndexOf(_slots, id) + 1;

    public bool Assign(int slot, string id)
    {
        if (slot < 1 || slot > _slots.Length)
            return false;
        var previous = SlotOf(id);
        if (previous > 0)
            _slots[previous - 1] = null;
        _slots[slot - 1] = id;
        Save();
        return true;
    }

    public string? Unassign(int slot)
    {
        if (slot < 1 || slot > _slots.Length || _slots[slot - 1] is not { } id)
            return null;
        _slots[slot - 1] = null;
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
        var slot = SlotOf(id);
        if (slot > 0)
            _slots[slot - 1] = null;
        Save();
    }

    public void Prune(Func<string, bool> exists)
    {
        for (var i = 0; i < _slots.Length; i++)
            if (_slots[i] is { } id && !exists(id))
                _slots[i] = null;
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

    private void Save() => _store?.Save(_slots
        .Select((id, index) => id is null ? null : string.Create(CultureInfo.InvariantCulture, $"{index + 1}{SlotPrefixSeparator}{id}"))
        .OfType<string>()
        .ToArray());
}
