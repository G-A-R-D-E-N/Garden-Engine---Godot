using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using static OpenCommonwealth.WorkshopNativeArgs;

namespace OpenCommonwealth;

internal sealed class WorkshopComponentNatives(WorkshopNativeContext ctx)
{
    public void Bind() =>
        ctx.Reg("ObjectReference", "RemoveItemByComponent", (r, a) => Done(() => RemoveByComponent(ctx.Self(r), a)));

    private void RemoveByComponent(string holder, IReadOnlyList<PapyrusValue> arguments)
    {
        const string Key = "ObjectReference.RemoveItemByComponent";
        var component = OptionalForm(arguments, 0, "component") ?? throw Refused(Key, "the component is none", RefusalReason.InvalidArgument);
        var left = (long)Math.Max(0, Number(arguments, 1, 1));
        var silent = Flag(arguments, 2, true);
        var other = arguments.Count > 3 && arguments[3].Kind == PapyrusValueKind.Object ? NativeReferenceKeys.RefKey(arguments[3], ctx.Owners.ResolveAlias) : null;
        var inventory = ctx.Services.Inventory;
        var container = inventory.WorkshopKeyOf(holder) ?? holder;
        foreach (var stack in inventory.GetInventoryItems(container))
        {
            if (left <= 0) break;
            var perItem = inventory.ComponentYieldOf(stack.ItemKey)?.GetValueOrDefault(component) ?? 0;
            if (perItem <= 0 || stack.Count <= 0) continue;
            var count = (int)Math.Min(stack.Count, (left + perItem - 1) / perItem);
            var before = inventory.GetItemCount(container, stack.ItemKey);
            if (!inventory.RemoveItem(container, stack.ItemKey, count, silent, other))
                throw Refused(Key, $"{count} of {stack.ItemKey} could not be removed from {container}");
            left -= (long)Math.Clamp(before - inventory.GetItemCount(container, stack.ItemKey), 0, count) * perItem;
        }
    }
}
