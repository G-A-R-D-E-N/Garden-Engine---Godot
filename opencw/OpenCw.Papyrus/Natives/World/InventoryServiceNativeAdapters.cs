using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class InventoryServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ObjectReference", "AddItem"),
        new("ObjectReference", "RemoveItem"),
        new("ObjectReference", "RemoveAllItems"),
        new("ObjectReference", "GetItemCount"),
    };

    private const string AddKey = "ObjectReference.AddItem";
    private const string RemoveKey = "ObjectReference.RemoveItem";
    private const string RemoveAllKey = "ObjectReference.RemoveAllItems";
    private const string CountKey = "ObjectReference.GetItemCount";

    [PapyrusNative("ObjectReference", "AddItem")]
    public static void AddItem(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue item,
        int count = 1, bool silent = false)
    {
        if (ItemKey(item, AddKey) is not { } key)
        {
            inventory.AddReference(Reference(receiver, AddKey), item.Reference.RefKey, silent);
            return;
        }
        if (key.IsEmpty || count <= 0) return;
        inventory.AddItem(Reference(receiver, AddKey), key.ToString(), count, silent);
    }

    [PapyrusNative("ObjectReference", "RemoveItem")]
    public static void RemoveItem(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue item,
        int count = 1, bool silent = false, EngineRefHandle other = default)
    {
        var key = ItemKey(item, RemoveKey);
        if (key is { IsEmpty: true } || count <= 0) return;
        var target = Reference(receiver, RemoveKey);
        if (key is null && !inventory.HoldsReference(target, item.Reference.RefKey)) return;
        inventory.RemoveItem(target, key?.ToString() ?? item.Reference.RefKey, count, silent, Optional(other));
    }

    [PapyrusNative("ObjectReference", "RemoveAllItems")]
    public static void RemoveAllItems(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver,
        EngineRefHandle other = default, bool keepOwnership = false) =>
        inventory.RemoveAllItems(Reference(receiver, RemoveAllKey), Optional(other), keepOwnership);

    [PapyrusNative("ObjectReference", "GetItemCount")]
    public static int GetItemCount(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue item = default)
    {
        var target = Reference(receiver, CountKey);
        if (ItemKey(item, CountKey) is not { } key)
            return inventory.HoldsReference(target, item.Reference.RefKey) ? inventory.GetItemCount(target, item.Reference.RefKey) : 0;
        return key.IsEmpty
            ? inventory.GetInventoryItems(target).Sum(entry => entry.Count)
            : inventory.GetItemCount(target, key.ToString());
    }

    private static EngineFormKey? ItemKey(EngineValue item, string operation) =>
        item.Kind == EngineValueKind.Reference && (item.Reference.FormOwner == false || item.Reference.BaseKey is not null)
            ? null
            : CompatibilityDispatch.ArgFormKey([item], 0, false, operation);

    private static string Reference(EngineValue receiver, string operation) =>
        receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsValid
            ? receiver.Reference.RefKey
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the receiver is not a reference", RefusalReason.InvalidArgument);

    private static string? Optional(EngineRefHandle handle) => handle.IsValid && !string.IsNullOrWhiteSpace(handle.RefKey)
        ? handle.RefKey
        : null;
}
