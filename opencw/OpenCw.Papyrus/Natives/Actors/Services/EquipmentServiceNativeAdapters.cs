using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class EquipmentServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Actor", "EquipItem"),
        new("Actor", "UnequipItem"),
        new("Actor", "IsEquipped"),
    };

    [PapyrusNative("Actor", "EquipItem")]
    public static void EquipItem(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineFormKey item,
        bool preventRemoval = false, bool silent = false) =>
        inventory.EquipItem(Reference(receiver, "Actor.EquipItem"), item.IsEmpty ? string.Empty : item.ToString(),
            preventRemoval, silent);

    [PapyrusNative("Actor", "UnequipItem")]
    public static void UnequipItem(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineFormKey item,
        bool preventEquip = false, bool silent = false)
    {
        if (item.IsEmpty) return;
        inventory.UnequipItem(Reference(receiver, "Actor.UnequipItem"), item.ToString(), preventEquip, silent);
    }

    [PapyrusNative("Actor", "IsEquipped")]
    public static bool IsEquipped(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineFormKey item) =>
        !item.IsEmpty && inventory.IsItemEquipped(Reference(receiver, "Actor.IsEquipped"), item.ToString());

    private static string Reference(EngineValue receiver, string operation) =>
        receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsValid
            ? receiver.Reference.RefKey
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the receiver is not a reference", RefusalReason.InvalidArgument);
}
