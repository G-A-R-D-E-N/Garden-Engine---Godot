namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class EquipmentNativeQueryHelpers
{
    private readonly EquipmentNativeHelpers _core;

    internal EquipmentNativeQueryHelpers(EquipmentNativeHelpers core)
    {
        _core = core;
    }

    internal PapyrusValue IsEquipped(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("IsEquipped takes one item");
        var item = ItemAt(arguments);
        return PapyrusValue.FromBool(item is not null && InventoryNativeAdapters.RefKey(receiver) is { } actor
            && _core.Equipment.IsEquipped(actor, item));
    }

    internal PapyrusValue UnequipAll(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("UnequipAll takes no arguments");
        if (InventoryNativeAdapters.RefKey(receiver) is not { } actor) return _core.Fail();
        foreach (var gone in _core.Equipment.UnequipAll(actor)) _core.Events?.ItemUnequipped(actor, gone);
        return PapyrusValue.None;
    }

    internal PapyrusValue UnequipSlot(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("UnequipItemSlot takes one integer slot");
        if (InventoryNativeAdapters.RefKey(receiver) is not { } actor) return _core.Fail();
        var slot = (int)Math.Clamp(arguments[0].Integer, -1, 32);
        foreach (var gone in _core.Equipment.UnequipSlot(actor, slot)) _core.Events?.ItemUnequipped(actor, gone);
        return PapyrusValue.None;
    }

    internal PapyrusValue WornHasKeyword(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("WornHasKeyword takes one keyword");
        var keyword = ItemAt(arguments);
        if (keyword is null || InventoryNativeAdapters.RefKey(receiver) is not { } actor) return PapyrusValue.FromBool(false);
        return PapyrusValue.FromBool(_core.Equipment.WornBy(actor).Any(item => HasKeyword(actor, item, keyword)));
    }

    private bool HasKeyword(string actor, string item, string keyword)
    {
        var keywords = _core.Mods?.Keywords(actor, item, _core.Combat.RecordKeywords(item)) ?? _core.Combat.RecordKeywords(item) ?? Array.Empty<string>();
        return keywords.Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    private static string? ItemAt(IReadOnlyList<PapyrusValue> arguments) =>
        InventoryNativeAdapters.Argument(arguments, 0, 1, PapyrusValueKind.Object) is { } form
            ? InventoryNativeAdapters.FormKey(form) : null;
}
}
