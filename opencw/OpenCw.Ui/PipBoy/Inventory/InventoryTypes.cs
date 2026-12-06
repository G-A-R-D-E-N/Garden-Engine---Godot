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

public interface IInventoryHost
{
    bool EquipWeapon(string id, ItemState state);

    void UnequipWeapon();

    bool SpawnDrop(DroppedItem drop);

    IReadOnlyList<ConsumableEffect>? EffectsOf(string id);

    bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects);

    IReadOnlyList<string> Unapplied(string id, IReadOnlyList<ConsumableEffect> effects) => [];
}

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
    public string EquipKey => EquipSlot ?? Category;

    public double ValuePerWeight => Weight > 0 ? Value / Weight : Value > 0 ? double.PositiveInfinity : 0;

    public IReadOnlyList<ItemStat> StatList => Stats ?? Array.Empty<ItemStat>();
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
}

public sealed record InventoryEvent(InventoryEventKind Kind, string ItemId, int Count = 1, int Slot = 0);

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
