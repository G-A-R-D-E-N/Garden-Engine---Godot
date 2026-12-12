using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class WorkshopNativeAdapters(IScriptHost host, EvidenceGate gate, IWorkshopNativeHost workshop, IInventoryService inventory)
{
    public const string SystemKey = "system.workshop";
    public static readonly GameplayNativeFamily StoreFamily = NativeBinding.Family("workshop", SystemKey, "ObjectReference", "StoreInWorkshop");
    public static readonly GameplayNativeFamily OwnedObjectsFamily = NativeBinding.Family("workshop", SystemKey, "ObjectReference", "GetWorkshopOwnedObjects");
    public static readonly GameplayNativeFamily ComponentCountFamily = NativeBinding.Family("workshop", SystemKey, "ObjectReference", "GetComponentCount");
    public static readonly GameplayNativeFamily ObjectComponentCountFamily = NativeBinding.Family("workshop", SystemKey, "MiscObject", "GetObjectComponentCount");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "workshop stash and component counts over the live inventory",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(StoreFamily, StoreInWorkshop),
        new NativeBinding.Native(OwnedObjectsFamily, GetWorkshopOwnedObjects),
        new NativeBinding.Native(ComponentCountFamily, GetComponentCount),
        new NativeBinding.Native(ObjectComponentCountFamily, GetObjectComponentCount));

    private PapyrusValue StoreInWorkshop(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2 || arguments[0].Kind != PapyrusValueKind.Object || (arguments.Count == 2 && arguments[1].Kind != PapyrusValueKind.Int))
            throw new InvalidOperationException("ObjectReference.StoreInWorkshop takes an item form and an optional integer count");
        var workshopKey = workshop.WorkshopKey(NativeReferenceKeys.ObjectKey(receiver))
            ?? throw new InvalidOperationException($"ObjectReference.StoreInWorkshop: {NativeReferenceKeys.ObjectKey(receiver)} is not a workshop in the loaded scene");
        var count = arguments.Count == 2 ? arguments[1].Integer : 1;
        if (count is < 1 or > int.MaxValue)
            throw new InvalidOperationException($"ObjectReference.StoreInWorkshop count {count} is outside 1..{int.MaxValue}");
        var itemKey = NativeReferenceKeys.ObjectKey(arguments[0]);
        if (!inventory.AddItem(workshopKey, itemKey, (int)count, true))
            throw new InvalidOperationException($"ObjectReference.StoreInWorkshop could not store {itemKey} in {workshopKey}");
        return PapyrusValue.None;
    }

    private PapyrusValue GetWorkshopOwnedObjects(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Object)
            throw new InvalidOperationException("ObjectReference.GetWorkshopOwnedObjects takes one actor");
        var workshopKey = workshop.WorkshopKey(NativeReferenceKeys.ObjectKey(receiver))
            ?? throw new InvalidOperationException($"ObjectReference.GetWorkshopOwnedObjects: {NativeReferenceKeys.ObjectKey(receiver)} is not a workshop in the loaded scene");
        return PapyrusValue.FromArray(workshop.ObjectsOwnedBy(workshopKey, NativeReferenceKeys.ObjectKey(arguments[0]))
            .Select(key => PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "ObjectReference" })).ToArray());
    }

    private PapyrusValue GetComponentCount(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind is not (PapyrusValueKind.Object or PapyrusValueKind.None)))
            throw new InvalidOperationException("ObjectReference.GetComponentCount takes an optional component form");
        var component = arguments.Count == 0 || arguments[0].Kind == PapyrusValueKind.None ? null : NativeReferenceKeys.ObjectKey(arguments[0]);
        long total = 0;
        var holder = NativeReferenceKeys.ObjectKey(receiver);
        foreach (var stack in inventory.GetInventoryItems(workshop.WorkshopKey(holder) ?? holder))
        {
            if (stack.Count <= 0 || workshop.ComponentYield(stack.ItemKey) is not { } perItem) continue;
            total += (component is null ? perItem.Values.Sum(part => (long)part) : perItem.GetValueOrDefault(component)) * stack.Count;
        }
        return PapyrusValue.FromInt((int)Math.Min(total, int.MaxValue));
    }

    private PapyrusValue GetObjectComponentCount(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Object)
            throw new InvalidOperationException("MiscObject.GetObjectComponentCount takes one component form");
        var perItem = workshop.ComponentYield(NativeReferenceKeys.ObjectKey(receiver));
        return PapyrusValue.FromInt(perItem?.GetValueOrDefault(NativeReferenceKeys.ObjectKey(arguments[0])) ?? 0);
    }
}
