using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class WorkshopServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ObjectReference", "StoreInWorkshop"),
        new("ObjectReference", "GetWorkshopOwnedObjects"),
        new("ObjectReference", "GetComponentCount"),
        new("MiscObject", "GetObjectComponentCount"),
    };

    [PapyrusNative("ObjectReference", "StoreInWorkshop")]
    public static void StoreInWorkshop(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue item, int count = 1)
    {
        if (item.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("ObjectReference.StoreInWorkshop takes an item form and an optional integer count");
        var holder = ObjectKey(receiver);
        var workshopKey = inventory.WorkshopKeyOf(holder)
            ?? throw new InvalidOperationException($"ObjectReference.StoreInWorkshop: {holder} is not a workshop in the loaded scene");
        if (count < 1)
            throw new InvalidOperationException($"ObjectReference.StoreInWorkshop count {count} is outside 1..{int.MaxValue}");
        var itemKey = ObjectKey(item);
        if (!inventory.AddItem(workshopKey, itemKey, count, true))
            throw new InvalidOperationException($"ObjectReference.StoreInWorkshop could not store {itemKey} in {workshopKey}");
    }

    [PapyrusNative("ObjectReference", "GetWorkshopOwnedObjects")]
    public static EngineValue GetWorkshopOwnedObjects(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue actor)
    {
        if (actor.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("ObjectReference.GetWorkshopOwnedObjects takes one actor");
        var holder = ObjectKey(receiver);
        var workshopKey = inventory.WorkshopKeyOf(holder)
            ?? throw new InvalidOperationException($"ObjectReference.GetWorkshopOwnedObjects: {holder} is not a workshop in the loaded scene");
        return EngineValue.FromArray(inventory.WorkshopOwnedObjects(workshopKey, ObjectKey(actor))
            .Select(key => EngineValue.FromReference(new EngineRefHandle(key) { ScriptType = "ObjectReference" })).ToArray());
    }

    [PapyrusNative("ObjectReference", "GetComponentCount")]
    public static int GetComponentCount(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue component = default)
    {
        if (component.Kind is not (EngineValueKind.Reference or EngineValueKind.None))
            throw new InvalidOperationException("ObjectReference.GetComponentCount takes an optional component form");
        var part = component.Kind == EngineValueKind.None ? null : ObjectKey(component);
        long total = 0;
        var holder = ObjectKey(receiver);
        foreach (var stack in inventory.GetInventoryItems(inventory.WorkshopKeyOf(holder) ?? holder))
        {
            if (stack.Count <= 0 || inventory.ComponentYieldOf(stack.ItemKey) is not { } perItem) continue;
            total += (part is null ? perItem.Values.Sum(amount => (long)amount) : perItem.GetValueOrDefault(part)) * stack.Count;
        }
        return (int)Math.Min(total, int.MaxValue);
    }

    [PapyrusNative("MiscObject", "GetObjectComponentCount")]
    public static int GetObjectComponentCount(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue component)
    {
        if (component.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("MiscObject.GetObjectComponentCount takes one component form");
        return inventory.ComponentYieldOf(ObjectKey(receiver))?.GetValueOrDefault(ObjectKey(component)) ?? 0;
    }

    private static string ObjectKey(EngineValue value) =>
        value.Kind == EngineValueKind.Reference && value.Reference.IsValid
            ? value.Reference.RefKey
            : value.Kind == EngineValueKind.Reference && value.Reference.OwnerKind is { } kind
                ? throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key")
                : throw new InvalidOperationException("the receiver is not an object reference");
}
