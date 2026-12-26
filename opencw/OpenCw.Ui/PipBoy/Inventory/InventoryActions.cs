using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public interface IInventoryHost
{
    bool EquipWeapon(string id, ItemState state);

    bool IsThrowable(string id) => false;

    void UnequipWeapon();

    bool SpawnDrop(DroppedItem drop);

    IReadOnlyList<ConsumableEffect>? EffectsOf(string id);

    bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> effects);

    IReadOnlyList<string> Unapplied(string id, IReadOnlyList<ConsumableEffect> effects) => [];

    void Consumed(string id) { }

    bool IsRemovalPrevented(string id) => false;
}

public sealed class InventoryActions
{
    private readonly PlayerItems _items;
    private readonly IItemRecords _records;
    private readonly IRecordReader _reader;
    private readonly PlayerEquipment _equipment;
    private readonly IInventoryHost _host;

    public InventoryActions(PlayerItems items, IItemRecords records, IRecordReader reader, PlayerEquipment equipment, IInventoryHost host)
    {
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _equipment = equipment ?? throw new ArgumentNullException(nameof(equipment));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public InventoryActionResult Apply(InventoryEvent command) => command.Kind switch
    {
        InventoryEventKind.Equip => Equip(command.ItemId, command.State),
        InventoryEventKind.Unequip => Unequip(command.ItemId, command.State),
        InventoryEventKind.Use => Use(command.ItemId, command.State),
        InventoryEventKind.Drop => Drop(command.ItemId, command.Count, command.State),
        InventoryEventKind.Read => Read(command.ItemId),
        _ => Refuse("not an inventory action"),
    };

    public InventoryActionResult Equip(string id) => Equip(id, null);

    public InventoryActionResult Equip(string id, ItemState? state)
    {
        if (FindEntry(id, state) is not { } entry)
            return Refuse("not carried");
        var signature = _records.Find(id)?.Signature;
        if (signature == "WEAP")
            return EquipWeapon(entry);
        if (signature == "ARMO")
            return EquipArmor(entry);
        return Refuse("not equippable");
    }

    public InventoryActionResult Unequip(string id) => Unequip(id, null);

    public InventoryActionResult Unequip(string id, ItemState? state)
    {
        if (_equipment.Throwable is { } thrown && Same(thrown.Id, id) && (state is null || thrown.State.Equals(state)))
        {
            _equipment.ClearThrowable();
            return Done("unequipped");
        }
        if (IsHeldWeapon(id, state))
            return UnequipWeapon();
        if (state is not null)
            return _equipment.Remove(id, state) ? Done("unequipped") : Refuse("not equipped");
        return _equipment.Remove(id) ? Done("unequipped") : Refuse("not equipped");
    }

    public InventoryActionResult Use(string id) => Use(id, null);

    public InventoryActionResult Use(string id, ItemState? state)
    {
        if (CarriedCount(id, state) < 1)
            return Refuse("not carried");
        if (_records.Find(id)?.Signature != "ALCH")
            return Refuse("not usable");
        if (_host.EffectsOf(id) is not { } effects)
            return Refuse("effects unreadable");
        var unapplied = _host.Unapplied(id, effects);
        if (!_host.ApplyEffects(id, effects))
            return Refuse(Detail("effects not applied", unapplied)) with { Skipped = unapplied };
        Consume(id, state);
        _equipment.Reconcile(_items);
        _host.Consumed(id);
        return Done(Detail("used", unapplied, "; not applied: ")) with { Skipped = unapplied };
    }

    public static Func<string, bool>? BookReader { get; set; }

    public InventoryActionResult Read(string id)
    {
        if (_items.CountOf(id) < 1)
            return Refuse("not carried");
        if (_records.Find(id)?.Signature != "BOOK")
            return Refuse("not readable");
        return BookReader?.Invoke(id) == true ? Done("reading") : Refuse("cannot open it");
    }

    public InventoryActionResult Drop(string id, int count) => Drop(id, count, null);

    public InventoryActionResult Drop(string id, int count, ItemState? state)
    {
        if (count <= 0)
            return Refuse("nothing to drop");
        if (!TryPlanDrop(id, count, state, out var drops, out var carved))
            return carved;
        return ExecuteDrops(drops);
    }

    private ItemEntry? FindEntry(string id, ItemState? state) => _items.Entries
        .Where(entry => Same(entry.Id, id) && (state is null || entry.State.Equals(state)))
        .OrderBy(entry => entry.State.IsPlain ? 0 : 1)
        .FirstOrDefault();

    private InventoryActionResult EquipWeapon(ItemEntry entry)
    {
        if (_host.IsThrowable(entry.Id))
            return EquipThrowable(entry);
        if (!_host.EquipWeapon(entry.Id, entry.State))
            return Refuse("cannot equip this weapon");
        _equipment.SetWeapon(entry.Id, entry.State);
        return Done("equipped");
    }

    private InventoryActionResult EquipThrowable(ItemEntry entry)
    {
        if (_equipment.Weapon is { } held && _host.IsThrowable(held.Id))
            UnequipWeapon();
        _equipment.SetThrowable(entry.Id, entry.State);
        return Done("equipped");
    }

    private InventoryActionResult EquipArmor(ItemEntry entry)
    {
        if (ArmorMaskOf(entry.Id) is not { } mask)
            return Refuse("armor slots unreadable");
        _equipment.Wear(entry.Id, entry.State, mask);
        return Done("equipped");
    }

    private bool IsHeldWeapon(string id, ItemState? state) =>
        _equipment.Weapon is { } weapon && Same(weapon.Id, id) && (state is null || weapon.State.Equals(state));

    private InventoryActionResult UnequipWeapon()
    {
        _host.UnequipWeapon();
        _equipment.ClearWeapon();
        return Done("unequipped");
    }

    private int CarriedCount(string id, ItemState? state) =>
        state is null ? _items.CountOf(id) : _items.CountOf(id, state);

    private void Consume(string id, ItemState? state)
    {
        if (state is not null)
            _items.Remove(id, state, 1);
        else
            _items.Remove(id, 1);
    }

    private bool TryPlanDrop(string id, int count, ItemState? state, out List<DroppedItem> drops, out InventoryActionResult refused)
    {
        drops = [];
        refused = Refuse("cannot be dropped");
        refused = !TryBaseType(id, out var baseType) ? refused : PlanDrops(id, count, state, baseType, drops);
        return refused.Done;
    }

    private bool TryBaseType(string id, out string baseType)
    {
        var record = _records.Find(id);
        var found = record is not null ? PlayerInventoryItems.BaseTypeOf(record.Signature) : null;
        baseType = found ?? "";
        return found is not null;
    }

    private InventoryActionResult PlanDrops(string id, int count, ItemState? state, string baseType, List<DroppedItem> drops)
    {
        var left = count;
        var blockedByPin = false;
        foreach (var entry in _items.Entries.Where(e => Same(e.Id, id) && (state is null || e.State.Equals(state))).OrderBy(e => _equipment.IsEquipped(e.Id, e.State) ? 1 : 0).ThenBy(e => e.State.IsPlain ? 0 : 1).ToArray())
        {
            var pinned = _equipment.IsEquipped(entry.Id, entry.State) && _host.IsRemovalPrevented(entry.Id);
            var available = pinned ? Math.Max(0, entry.Count - 1) : entry.Count;
            if (pinned && left > available) blockedByPin = true;
            var take = Math.Min(left, available);
            if (take <= 0)
                continue;
            drops.Add(new DroppedItem(entry.Id, baseType, entry.State, take));
            left -= take;
        }
        return left > 0 ? Refuse(blockedByPin ? "cannot be removed" : "not enough to drop") : Done("planned");
    }

    private InventoryActionResult ExecuteDrops(List<DroppedItem> drops)
    {
        var dropped = 0;
        foreach (var drop in drops)
        {
            if (!_host.SpawnDrop(drop))
                break;
            var emptied = _items.CountOf(drop.Id, drop.State) <= drop.Count;
            _items.Remove(drop.Id, drop.State, drop.Count);
            if (emptied && _equipment.IsEquipped(drop.Id, drop.State))
                Unequip(drop.Id, drop.State);
            dropped += drop.Count;
        }
        if (dropped == 0)
            return Refuse("cannot be placed here");
        return Done(string.Create(CultureInfo.InvariantCulture, $"dropped {dropped}"));
    }

    private uint? ArmorMaskOf(string id) =>
        uint.TryParse(_reader.Scalar(id, PlayerInventoryItems.ArmorMaskPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) && mask != 0
            ? mask
            : null;

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string Detail(string head, IReadOnlyList<string> reasons, string join = ": ") =>
        reasons.Count == 0 ? head : head + join + string.Join("; ", reasons);

    private static InventoryActionResult Done(string message) => new(InventoryActionStatus.Done, message);

    private static InventoryActionResult Refuse(string message) => new(InventoryActionStatus.Refused, message);
}

public sealed record WeaponHostOptions(
    PlayerVitals? Vitals = null,
    IMagicEffectRecords? Magic = null,
    Func<string, IReadOnlyList<ConsumableEffect>?>? Effects = null,
    Func<DroppedItem, bool>? Spawn = null,
    IChemRecords? Chems = null,
    Func<double>? Roll = null,
    KeywordDispel? Dispel = null)
{
    public Action<string>? Consumed { get; init; }
    public Func<double, double>? AddictionOdds { get; init; }
    public Func<string, double, double>? AddictionOddsForItem { get; init; }
    public Func<ConsumableEffect, ConsumableEffect>? Scale { get; init; }
    public Action<string, ChemDefinition>? Addicted { get; init; }
    public bool SecondaryThrow { get; init; }
    public Func<string, EquipSlot?>? EquipSlot { get; init; }
    public PlayerLimbs? Limbs { get; init; }
    public Func<string, bool>? IsRemovalPrevented { get; init; }
    public Func<bool>? CureDiseases { get; init; }
    public Func<string, ConsumableEffect, bool, bool>? StartScript { get; init; }
    public bool TrackScriptInVitals { get; init; } = true;
}

public sealed class WeaponInventoryHost : IInventoryHost
{
    private readonly WeaponController _weapons;
    private readonly PlayerItems _items;
    private readonly Func<string, WeaponInfo?> _lookup;
    private readonly bool _secondaryThrow;
    private readonly Func<string, EquipSlot?>? _equipSlot;
    private readonly PlayerVitals? _vitals;
    private readonly IMagicEffectRecords? _magic;
    private readonly Func<string, IReadOnlyList<ConsumableEffect>?>? _effects;
    private readonly Func<DroppedItem, bool>? _spawn;
    private readonly IChemRecords? _chems;
    private readonly Func<double>? _roll;
    private readonly Action<string>? _consumed;
    private readonly Func<double, double>? _addictionOdds;
    private readonly Func<string, double, double>? _addictionOddsForItem;
    private readonly Func<ConsumableEffect, ConsumableEffect>? _scale;
    private readonly Action<string, ChemDefinition>? _addicted;
    private readonly PlayerLimbs? _limbs;
    private readonly KeywordDispel? _dispel;
    private readonly Func<string, bool>? _isRemovalPrevented;
    private readonly Func<bool>? _cureDiseases;
    private readonly Func<string, ConsumableEffect, bool, bool>? _startScript;
    private readonly bool _trackScriptInVitals;

    public WeaponInventoryHost(WeaponController weapons, PlayerItems items, Func<string, WeaponInfo?> lookup,
        WeaponHostOptions? options = null)
    {
        _weapons = weapons ?? throw new ArgumentNullException(nameof(weapons));
        _items = items ?? throw new ArgumentNullException(nameof(items));
        _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        options ??= new WeaponHostOptions();
        _vitals = options.Vitals;
        _magic = options.Magic;
        _effects = options.Effects;
        _spawn = options.Spawn;
        _secondaryThrow = options.SecondaryThrow;
        _equipSlot = options.EquipSlot;
        _chems = options.Chems;
        _roll = options.Roll;
        _consumed = options.Consumed;
        _addictionOdds = options.AddictionOdds;
        _addictionOddsForItem = options.AddictionOddsForItem;
        _scale = options.Scale;
        _addicted = options.Addicted;
        _limbs = options.Limbs;
        _dispel = options.Dispel;
        _isRemovalPrevented = options.IsRemovalPrevented;
        _cureDiseases = options.CureDiseases;
        _startScript = options.StartScript;
        _trackScriptInVitals = options.TrackScriptInVitals;
    }

    public bool EquipWeapon(string id, ItemState state)
    {
        if (_lookup(id) is not { } info) return false;
        var same = string.Equals(_weapons.WeaponKey, id, StringComparison.OrdinalIgnoreCase) && _weapons.Item.Equals(state);
        if (!_weapons.Equip(id, info, same ? _weapons.Clip : 0, state)) return false;
        _weapons.TryRefillClip();
        return true;
    }

    public bool IsThrowable(string id) =>
        _secondaryThrow && _lookup(id) is { NotPlayable: false } && _equipSlot?.Invoke(id) is { Grenade: true };

    public void UnequipWeapon()
    {
        _weapons.Unequip();
    }

    public bool SpawnDrop(DroppedItem drop) => _spawn?.Invoke(drop) == true;

    public IReadOnlyList<ConsumableEffect>? EffectsOf(string id) => _effects?.Invoke(id);

    public bool ApplyEffects(string id, IReadOnlyList<ConsumableEffect> applied)
    {
        if (_vitals is null || _magic is null) return false;
        var chem = _chems?.Of(id) ?? ChemDefinition.None;
        string source = string.IsNullOrWhiteSpace(chem.ChemId) ? id : chem.ChemId;
        if (_scale is { } scale) applied = applied.Select(scale).ToArray();
        var restored = _limbs?.Restore(applied, _magic) == true;
        var dispelled = _dispel?.Run(applied) == true;
        var curedDiseases = false;
        var addictions = _vitals.Addictions.Count;
        Func<double, double>? odds = _addictionOddsForItem is { } perItem ? chance => perItem(id, chance) : _addictionOdds;
        var used = _vitals.Refresh(source, effect => _magic.Of(effect) is { } info && (info.Flags & VitalsEffects.NoRefreshFlag) == 0,
            () => VitalsEffects.ApplyWithHooks(_vitals, applied, _magic, chem, _roll?.Invoke(), source, odds,
                _cureDiseases is null ? null : () => curedDiseases = _cureDiseases.Invoke(),
                _startScript is null ? null : (effect, hostile) => _startScript(source, effect, hostile),
                _trackScriptInVitals));
        if (_vitals.Addictions.Count > addictions) _addicted?.Invoke(id, chem);
        return used || restored || dispelled || curedDiseases;
    }

    public void Consumed(string id) => _consumed?.Invoke(id);

    public bool IsRemovalPrevented(string id) => _isRemovalPrevented?.Invoke(id) == true;

    public IReadOnlyList<string> Unapplied(string id, IReadOnlyList<ConsumableEffect> applied)
    {
        if (_vitals is null || _magic is null) return ["no vitals store"];
        var limbRows = _limbs?.Restores(applied, _magic).Select(row => row.Effect).ToArray() ?? [];
        var rest = applied.Where(effect => !limbRows.Contains(effect) && _dispel?.Handles(effect) != true).ToArray();
        var reasons = rest.Length == 0 && applied.Count > 0 ? [] : VitalsEffects.Unapplied(rest, _magic).ToList();
        if (_startScript is null)
            reasons.AddRange(rest.Where(e => _magic.Of(e.EffectId)?.Archetype == MagicEffectKind.Script && VitalsEffects.Unapplied([e], _magic).Count == 0)
                .Select(e => $"{_magic.Label(e.EffectId)}: script delivery unavailable"));
        return reasons;
    }

}
