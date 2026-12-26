using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Character;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed record InventoryEquipDependencies(
    PlayerItems Items,
    PlayerEquipment Equipment,
    WeaponController Weapons,
    IInventoryHost Host,
    Func<string, IReadOnlyList<ConsumableEffect>?>? Effects = null,
    PipBoyHolotapeService? Holotapes = null);

public sealed record InventoryEquipRecords(
    IItemRecords Items,
    IRecordReader Reader,
    IObjectModRecords? Mods = null);

public sealed class InventoryEquipBinding
{
    private readonly InventoryEquipDependencies _dependencies;
    private readonly InventoryEquipRecords _records;
    private readonly InventoryActions _actions;
    private InventoryModel? _model;

    public InventoryEquipBinding(InventoryEquipDependencies dependencies, InventoryEquipRecords records)
    {
        _dependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _actions = new InventoryActions(dependencies.Items, records.Items, records.Reader, dependencies.Equipment, dependencies.Host);
    }

    public InventoryEquipBinding(
        PlayerItems items,
        IItemRecords records,
        IRecordReader reader,
        PlayerEquipment equipment,
        WeaponController weapons,
        IInventoryHost host,
        Func<string, IReadOnlyList<ConsumableEffect>?>? effects = null,
        IObjectModRecords? mods = null)
        : this(
            new InventoryEquipDependencies(items, equipment, weapons, host, effects),
            new InventoryEquipRecords(records, reader, mods))
    {
    }

    public InventoryModel NewModel(IFavouriteStore? store = null, IFavouritesService? favourites = null) =>
        _model = new InventoryModel(Build(), PlayerFavourites.SlotCount, store, favourites: favourites);

    public PipBoyHolotapeService? Holotapes => _dependencies.Holotapes;

    public ListedWeaponPerks? Perks { get; set; }

    public InventoryActionResult? Handle(InventoryEvent command)
    {
        if (command.Kind is InventoryEventKind.PlayHolotape or InventoryEventKind.StopHolotape or InventoryEventKind.InspectNote)
            return HandleHolotape(command);
        if (command.Kind is not (InventoryEventKind.Equip or InventoryEventKind.Unequip or InventoryEventKind.Use or InventoryEventKind.Drop or InventoryEventKind.Read))
            return null;
        SyncHeld();
        var result = command.Kind == InventoryEventKind.Use
            ? _dependencies.Items.Reporting(() => _actions.Apply(command))
            : _actions.Apply(command);
        _model?.Sync(Build());
        return result;
    }

    private InventoryActionResult? HandleHolotape(InventoryEvent command)
    {
        if (_dependencies.Holotapes is not { } holotapes)
            return null;
        var raised = command.Kind switch
        {
            InventoryEventKind.PlayHolotape => holotapes.Play(command.ItemId),
            InventoryEventKind.StopHolotape => holotapes.Stop(),
            _ => holotapes.Inspect(command.ItemId),
        };
        return raised is null
            ? new InventoryActionResult(InventoryActionStatus.Refused, holotapes.Error ?? "holotape unavailable")
            : new InventoryActionResult(InventoryActionStatus.Done, command.Kind == InventoryEventKind.StopHolotape ? "stopped" : "playing");
    }

    private IReadOnlyList<InventoryItem> Build()
    {
        SyncHeld();
        var items = PlayerInventoryItems.BuildEntries(_dependencies.Items.Entries, _records.Items, _dependencies.Equipment, _records.Reader, id => _dependencies.Effects?.Invoke(id) is not null, _dependencies.Effects, _records.Mods);
        return Perks is { } perks ? items.Select(perks.Apply).ToArray() : items;
    }

    private void SyncHeld()
    {
        _dependencies.Weapons.SyncHeld();
        if (_dependencies.Weapons.WeaponKey is { } key)
            _dependencies.Equipment.SetWeapon(key, _dependencies.Weapons.Item);
        else
            _dependencies.Equipment.ClearWeapon();
        _dependencies.Equipment.Reconcile(_dependencies.Items);
    }
}
