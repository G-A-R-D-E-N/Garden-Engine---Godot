namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public static class EquipmentNativeFamilies
{
    public static readonly GameplayNativeFamily EquipFamily = Family("EquipItem");
    public static readonly GameplayNativeFamily UnequipFamily = Family("UnequipItem");
    public static readonly GameplayNativeFamily IsEquippedFamily = Family("IsEquipped");
    public static readonly GameplayNativeFamily UnequipAllFamily = Family("UnequipAll");
    public static readonly GameplayNativeFamily UnequipSlotFamily = Family("UnequipItemSlot");
    public static readonly GameplayNativeFamily WornHasKeywordFamily = Family("WornHasKeyword");

    public static readonly IReadOnlySet<NativeId> Natives = new HashSet<NativeId>
    {
        EquipFamily.Native, UnequipFamily.Native, IsEquippedFamily.Native, UnequipAllFamily.Native, UnequipSlotFamily.Native, WornHasKeywordFamily.Native,
    };

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("equipment", EquipmentNativeAdapters.SystemKey, "Actor", name);
}
}
