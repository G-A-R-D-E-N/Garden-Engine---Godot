namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class EquipmentNativeHelpers
{
    private readonly ActorEquipment _equipment;
    private readonly IReferenceInventoryAccess _access;
    private readonly IActorCombatHost _combat;
    private readonly ObjectModStack? _mods;
    private readonly ReferenceItemEvents? _events;

    internal EquipmentNativeHelpers(ActorEquipment equipment, IReferenceInventoryAccess access, IActorCombatHost combat,
        ObjectModStack? mods, ReferenceItemEvents? events)
    {
        _equipment = equipment;
        _access = access;
        _combat = combat;
        _mods = mods;
        _events = events;
    }

    public int Unapplied { get; private set; }

    internal PapyrusValue Equip(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (item, preventRemoval) = ItemAndFlag(arguments);
        if (InventoryNativeAdapters.RefKey(receiver) is not { } actor) return Fail();
        _combat.OnEquip(actor, item);
        if (item is null || _combat.SlotOf(item) is not { Equippable: true } slot) return Fail();
        return EquipActor(actor, item, slot, preventRemoval);
    }

    internal PapyrusValue Unequip(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (item, preventEquip) = ItemAndFlag(arguments);
        if (item is null || InventoryNativeAdapters.RefKey(receiver) is not { } actor) return Fail();
        if (!_equipment.Unequip(actor, item, preventEquip)) return Fail();
        _events?.ItemUnequipped(actor, item);
        return PapyrusValue.None;
    }

    private PapyrusValue EquipActor(string actor, string item, EquipSlot slot, bool preventRemoval)
    {
        if (!EnsureHeld(actor, item)) return Fail();
        return ApplyEquip(actor, item, slot, preventRemoval);
    }

    private bool EnsureHeld(string actor, string item)
    {
        if (_access.Count(actor, item) > 0) return true;
        if (!_access.TryAddItem(actor, item, 1)) return false;
        _events?.ItemAdded(actor, item, 1, null);
        return true;
    }

    private PapyrusValue ApplyEquip(string actor, string item, EquipSlot slot, bool preventRemoval)
    {
        var wasWorn = _equipment.IsEquipped(actor, item);
        foreach (var displaced in _equipment.EquipForced(actor, item, slot, preventRemoval)) _events?.ItemUnequipped(actor, displaced);
        if (!_equipment.IsEquipped(actor, item)) return Fail();
        if (!wasWorn) _events?.ItemEquipped(actor, item);
        return PapyrusValue.None;
    }

    internal PapyrusValue Fail()
    {
        Unapplied++;
        return PapyrusValue.None;
    }

    internal ActorEquipment Equipment => _equipment;
    internal ObjectModStack? Mods => _mods;
    internal IActorCombatHost Combat => _combat;
    internal ReferenceItemEvents? Events => _events;

    private static (string? Item, bool Flag) ItemAndFlag(IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 3) throw new InvalidOperationException("the native takes an item and up to two bool flags");
        var form = InventoryNativeAdapters.Argument(arguments, 0, 3, PapyrusValueKind.Object);
        var flag = InventoryNativeAdapters.Argument(arguments, 1, 3, PapyrusValueKind.Bool) is { Flag: true };
        InventoryNativeAdapters.Argument(arguments, 2, 3, PapyrusValueKind.Bool);
        return (form is { } value ? InventoryNativeAdapters.FormKey(value) : null, flag);
    }
}
}
