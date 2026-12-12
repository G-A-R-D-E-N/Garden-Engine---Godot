namespace OpenCommonwealth.Services.Papyrus.Natives
{
using OpenCommonwealth.Services.Papyrus.Vm;

internal static class EquipmentNativeBinding
{
    internal static AdapterReport Bind(IScriptHost host, EvidenceGate gate, EquipmentNativeHelpers helpers, EquipmentNativeQueryHelpers queries) =>
        NativeBinding.Bind(host, gate, EquipmentNativeAdapters.SystemKey, "bound to the actor's Garden equipment with biped slot exclusivity",
            NativeTargetKind.EngineObject, null,
            new NativeBinding.Native(EquipmentNativeFamilies.EquipFamily, helpers.Equip),
            new NativeBinding.Native(EquipmentNativeFamilies.UnequipFamily, helpers.Unequip),
            new NativeBinding.Native(EquipmentNativeFamilies.IsEquippedFamily, queries.IsEquipped),
            new NativeBinding.Native(EquipmentNativeFamilies.UnequipAllFamily, queries.UnequipAll),
            new NativeBinding.Native(EquipmentNativeFamilies.UnequipSlotFamily, queries.UnequipSlot),
            new NativeBinding.Native(EquipmentNativeFamilies.WornHasKeywordFamily, queries.WornHasKeyword));
}
}
