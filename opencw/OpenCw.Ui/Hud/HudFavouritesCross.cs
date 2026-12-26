using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Hud;

public sealed class FavouritesCrossState
{
    private FavouritesCrossModel? _model;

    public bool IsOpen => _model is { IsClosed: false };

    public CrossMode? Mode => IsOpen ? _model!.Mode : null;

    public int? Highlighted => IsOpen ? _model!.Highlighted : null;

    public FavouritesCrossModel? Model => IsOpen ? _model : null;

    public string NameLine => IsOpen ? _model!.NameLine : "";

    public void Open(FavouritesCrossModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        CloseModel();
        _model = model;
        model.Closed += OnModelClosed;
    }

    public void Close()
    {
        if (_model is { } model)
            model.Cancel();
        CloseModel();
    }

    public void Tick(double seconds)
    {
        if (IsOpen)
            _model!.Tick(seconds);
    }

    private void OnModelClosed() => CloseModel();

    private void CloseModel()
    {
        if (_model is { } model)
            model.Closed -= OnModelClosed;
        _model = null;
    }
}

public sealed class PlayerFavouritesStoreAdapter : OpenCommonwealth.Services.Ui.Lists.IFavouriteStore
{
    private readonly IFavouritesService _favourites;
    private readonly Func<string, ItemState?>? _stateOf;

    public PlayerFavouritesStoreAdapter(IFavouritesService favourites, Func<string, ItemState?>? stateOf = null)
    {
        _favourites = favourites ?? throw new ArgumentNullException(nameof(favourites));
        _stateOf = stateOf;
    }

    public IReadOnlyCollection<string> Load() =>
        _favourites.Slots
            .Select((slot, index) => slot is { } held ? index + 1 + ":" + held.ItemId : null)
            .OfType<string>()
            .ToArray();

    public void Save(IReadOnlyCollection<string> keys)
    {
        var wanted = new Dictionary<int, string>();
        foreach (var key in keys)
            if (ParseKey(key) is { } parsed)
                wanted.TryAdd(parsed.Slot, parsed.Id);
        var preserved = new Dictionary<string, ItemState>(StringComparer.OrdinalIgnoreCase);
        foreach (var held in _favourites.Slots)
            if (held is { } slot)
                preserved[slot.ItemId] = slot.State;
        var moved = new Dictionary<string, Queue<ItemState>>(StringComparer.OrdinalIgnoreCase);
        foreach (var held in _favourites.Slots.ToArray())
        {
            if (held is null)
                continue;
            if (!wanted.TryGetValue(held.Index, out var id) || !Same(held.ItemId, id))
            {
                if (!moved.TryGetValue(held.ItemId, out var queue))
                    moved[held.ItemId] = queue = new Queue<ItemState>();
                queue.Enqueue(held.State);
                _favourites.Unassign(held.Index);
            }
        }
        foreach (var (slot, id) in wanted)
            if (_favourites.At(slot) is not { } current || !Same(current.ItemId, id))
                AssignPreserving(slot, id, moved, preserved);
    }

    private void AssignPreserving(int slot, string id, IReadOnlyDictionary<string, Queue<ItemState>> moved, IReadOnlyDictionary<string, ItemState> preserved)
    {
        if (_favourites.At(slot) is { } held && Same(held.ItemId, id))
            return;
        _favourites.Assign(slot, id, PreservedState(id, moved, preserved));
    }

    private ItemState? PreservedState(string id, IReadOnlyDictionary<string, Queue<ItemState>> moved, IReadOnlyDictionary<string, ItemState> preserved)
    {
        if (moved.TryGetValue(id, out var queue) && queue.TryDequeue(out var movedState))
            return movedState;
        return preserved.TryGetValue(id, out var state) ? state : _stateOf?.Invoke(id);
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private (int Slot, string Id)? ParseKey(string key)
    {
        var split = key.IndexOf(':');
        if (split <= 0 || key.Length <= split + 1)
            return null;
        return int.TryParse(key.AsSpan(0, split), out var slot) && PlayerFavourites.IsValidSlot(slot)
            ? (slot, key[(split + 1)..])
            : null;
    }
}

public sealed class FavouriteActionService
{
    private readonly IFavouritesService _favourites;
    private readonly PlayerItems _items;
    private readonly IItemRecords _records;
    private readonly IRecordReader _reader;
    private readonly Func<PlayerEquipment?> _equipment;
    private readonly Func<InventoryEquipBinding?> _binding;
    private readonly Func<string, WeaponInfo?> _weaponInfo;

    public FavouriteActionService(IFavouritesService favourites, PlayerItems items, IItemRecords records,
        IRecordReader reader, Func<PlayerEquipment?> equipment, Func<InventoryEquipBinding?> binding,
        Func<string, WeaponInfo?> weaponInfo)
    {
        _favourites = favourites ?? throw new ArgumentNullException(nameof(favourites));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _equipment = equipment ?? throw new ArgumentNullException(nameof(equipment));
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _weaponInfo = weaponInfo ?? throw new ArgumentNullException(nameof(weaponInfo));
    }

    public Func<bool>? SecondaryThrowEnabled { get; init; }

    public Func<string, ItemState, int>? LoadedClipOf { get; init; }

    public IObjectModRecords? ObjectMods { get; init; }

    public bool Assign(int slot, string itemId, ItemState? state = null) => _favourites.Assign(slot, itemId, state);

    public bool AssignRowKey(int slot, string rowKey)
    {
        var entry = _items.Entries.FirstOrDefault(candidate => ItemStateRow.Matches(rowKey, candidate.Id, candidate.State))
            ?? _items.Entries.FirstOrDefault(candidate => Same(candidate.Id, rowKey));
        return entry is not null
            ? _favourites.Assign(slot, entry.Id, entry.State)
            : _favourites.Assign(slot, rowKey, null);
    }

    public ItemState? StateOf(string itemId) =>
        _items.Entries.FirstOrDefault(entry => Same(entry.Id, itemId))?.State;

    public IReadOnlyList<FavoriteEntry?> Entries() =>
        _favourites.Slots.ToArray().Select(slot => slot is null ? null : EntryOf(slot)).ToArray();

    public FavouritesCrossModel? OpenQuick(bool anotherModalOpen = false, bool treePaused = false) =>
        FavouritesCrossModel.TryOpen(CrossMode.Quick, Entries(), anotherModalOpen, treePaused);

    public FavouritesCrossModel? OpenAssign(bool anotherModalOpen = false, bool treePaused = false) =>
        FavouritesCrossModel.TryOpen(CrossMode.Assign, Entries(), anotherModalOpen, treePaused);

    public InventoryActionResult QuickUse(int slot)
    {
        if (_favourites.At(slot) is not { } held)
            return Refused("empty favourite slot");
        if (ResolveCarried(held) is not { } resolved)
            return Refused("empty favourite slot");
        if (IsThrowable(resolved.ItemId))
            return QuickUseThrowable(resolved);
        if (_binding() is not { } binding)
            return Refused("unavailable");
        if (KindOf(resolved) is not { } kind)
            return Refused("not a favourite item");
        var result = binding.Handle(new InventoryEvent(kind, resolved.ItemId) { State = resolved.State }) ?? Refused("unavailable");
        if (_items.CountOf(resolved.ItemId, resolved.State) <= 0)
            ResolveCarried(resolved);
        return result;
    }

    private bool IsThrowable(string itemId) =>
        (SecondaryThrowEnabled?.Invoke() ?? true)
        && _records.Find(itemId)?.Signature == "WEAP"
        && _weaponInfo(itemId) is { NotPlayable: false, Kind: WeaponKind.Thrown or WeaponKind.Mine };

    private InventoryActionResult QuickUseThrowable(FavouriteSlot held)
    {
        if (_equipment() is not { } equipment)
            return Refused("unavailable");
        if (equipment.Throwable is { } thrown && Same(thrown.Id, held.ItemId) && thrown.State.Equals(held.State))
        {
            equipment.ClearThrowable();
            return new InventoryActionResult(InventoryActionStatus.Done, "unequipped");
        }
        equipment.SetThrowable(held.ItemId, held.State);
        return new InventoryActionResult(InventoryActionStatus.Done, "equipped");
    }

    private InventoryEventKind? KindOf(FavouriteSlot held)
    {
        if (_equipment()?.IsEquipped(held.ItemId, held.State) == true)
            return InventoryEventKind.Unequip;
        var signature = _records.Find(held.ItemId)?.Signature;
        if (signature is "WEAP" or "ARMO")
            return InventoryEventKind.Equip;
        return signature is "ALCH" ? InventoryEventKind.Use : null;
    }

    private FavouriteSlot? ResolveCarried(FavouriteSlot held)
    {
        if (_items.CountOf(held.ItemId, held.State) > 0)
            return held;
        var migrated = _items.Entries.FirstOrDefault(e => Same(e.Id, held.ItemId) && e.Count > 0 && _favourites.SlotOf(e.Id, e.State) == 0);
        if (migrated is not null)
        {
            _favourites.Assign(held.Index, held.ItemId, migrated.State);
            return new FavouriteSlot(held.Index, held.ItemId, migrated.State);
        }
        _favourites.Unassign(held.Index);
        return null;
    }

    private FavoriteEntry? EntryOf(FavouriteSlot held)
    {
        if (ResolveCarried(held) is not { } resolved)
            return null;
        var count = _items.CountOf(resolved.ItemId, resolved.State);
        var (ammoName, ammoCount) = AmmoOf(resolved);
        return new FavoriteEntry(_records.Find(resolved.ItemId)?.Name ?? resolved.ItemId, count,
            ammoName, ammoCount, FavouritesCrossModel.LabelOf(resolved.Index), true,
            _equipment()?.IsEquipped(resolved.ItemId, resolved.State) == true, IconOf(resolved.ItemId));
    }

    private (string? Name, int Count) AmmoOf(FavouriteSlot held)
    {
        var info = _weaponInfo(held.ItemId);
        if (info is not null && held.State.Mods.Count > 0 && ObjectMods is not null)
            info = ObjectModMath.Apply(info, held.State.Mods, ObjectMods);
        var ammo = info?.AmmoKey;
        if (ammo is null)
            return (null, 0);
        var loaded = LoadedClipOf is { } clip ? Math.Max(0, clip(held.ItemId, held.State)) : 0;
        return (_records.Find(ammo)?.Name, (int)Math.Min(int.MaxValue, (long)_items.CountOf(ammo) + loaded));
    }

    private int IconOf(string itemId)
    {
        var marks = new HashSet<ItemIconId>();
        foreach (var keyword in _reader.KeywordsOf(itemId))
            if (_reader.EditorId(keyword) is { } editorId && Enum.TryParse<ItemIconId>(editorId, true, out var mark))
                marks.Add(mark);
        return (int)ItemIconMap.Of(_reader.Signature(itemId) ?? "", marks);
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static InventoryActionResult Refused(string message) => new(InventoryActionStatus.Refused, message);
}
