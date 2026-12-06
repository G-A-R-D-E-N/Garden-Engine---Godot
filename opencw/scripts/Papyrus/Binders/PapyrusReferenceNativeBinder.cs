using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal readonly record struct PapyrusReferenceBindContext(
    GameSession Session,
    ActivateParentGraph ActivateParents,
    ReferenceAnimations AnimationPlayback,
    ScriptTimers Timers,
    ScriptTimers GameTimers,
    EventRegistrations Registrations,
    ActorEquipment Equipment,
    CarryState CarriedForms,
    Func<string, bool> IsPlayerReference,
    Func<string, int, string?> ResolveAlias,
    Func<string, PapyrusValue, bool, bool> ActivateDefault,
    PapyrusFormLookupPort FormLookup);

internal readonly record struct PapyrusReferenceBindResult(
    DeferredActivations Activations,
    ReferenceAnimationNativeAdapters Animations,
    IReferenceInventoryAccess Inventory,
    ReferenceItemEvents ItemEvents,
    AdapterReport InventoryNatives,
    AdapterReport EquipmentNatives);

internal static class PapyrusReferenceNativeBinder
{
    internal static void BindFastTravel(
        GameSession session,
        Func<string, MapMarkerState?> readMapMarker,
        Func<string, bool> queueFastTravel,
        Func<string, int, string?> resolveAlias)
    {
        session.FastTravel = new FastTravelState(readMapMarker);
        PapyrusBinderLog.PrintUnbound(new FastTravelNativeAdapters(
            session.Host,
            session.Gate,
            session.FastTravel,
            queueFastTravel,
            travelAllowed: () => !PlayerControlLock.Current.FastTravelDisabled,
            resolveAlias: resolveAlias).Bind());
    }

    internal static PapyrusReferenceBindResult BindReferences(PapyrusReferenceBindContext context)
    {
        var session = context.Session;
        var activations = new DeferredActivations(
            session.Events,
            parentKey => context.ActivateParents.ChildrenOf(parentKey).Select(link => (link.ChildRefKey, link.DelaySeconds)).ToArray());
        var animations = new ReferenceAnimationNativeAdapters(session.Host, session.Gate, context.AnimationPlayback, context.ResolveAlias);
        var linkNatives = new ReferenceLinkNativeAdapters(session.Host, session.Gate, RadicleLinkedRefs.Read).Bind();
        var open = new ReferenceOpenNativeAdapters(session.Host, session.Gate, new DoorOpenAccess(), context.AnimationPlayback).Bind();
        var activate = new ReferenceActivateNativeAdapters(session.Host, session.Gate, activations, context.ResolveAlias, context.ActivateDefault).Bind();
        var animation = animations.Bind();
        var animationEvent = new ReferenceAnimationEventNativeAdapters(session.Host, session.Gate, context.AnimationPlayback, context.ResolveAlias).Bind();
        var timer = new ReferenceTimerNativeAdapters(session.Host, session.Gate, context.Timers, context.GameTimers).Bind();
        var inventory = RadicleContainerSeed.Access(ContainerLedger.Current, PlayerItems.Current, context.IsPlayerReference);
        var modRecords = new RadicleObjectMods(key =>
            PlayRecordAccess.TryReadRecords(records => records.Environment.OmodProperties(key), out var props,
                ex => GD.PushWarning($"PapyrusReferenceNativeBinder.BindReferences record read failed: {ex.Message}")) ? props : null);
        session.ObjectMods = new ObjectModStack(modRecords.Properties, _ => false, (_, _) => false);
        PapyrusBinderLog.PrintUnbound(new ObjectModNativeAdapters(session.Host, session.Gate, session.ObjectMods, inventory).Bind());
        var itemEvents = new ReferenceItemEvents(context.Registrations, (list, item) => session.FormLists?.HasForm(list, item) == true);
        var inventoryNatives = new InventoryNativeAdapters(session.Host, session.Gate, inventory, itemEvents, context.Equipment, session.ObjectMods).Bind();
        var equipment = new EquipmentNativeAdapters(
            session.Host,
            session.Gate,
            context.Equipment,
            inventory,
            context.FormLookup.EquipSlot,
            context.FormLookup.Keywords,
            events: itemEvents,
            onEquip: (actor, item) => context.CarriedForms.Set(actor, item)).Bind();

        PapyrusBinderLog.PrintUnbound([linkNatives, open, activate, animation, animationEvent, timer, inventoryNatives, equipment]);
        return new PapyrusReferenceBindResult(activations, animations, inventory, itemEvents, inventoryNatives, equipment);
    }

    internal static IInventoryService CreateInventoryService(
        IReferenceInventoryAccess inventory,
        ActorEquipment equipment,
        ObjectModStack objectMods,
        ReferenceItemEvents itemEvents,
        CarryState carriedForms,
        PapyrusFormLookupPort formLookup) =>
        new LiveInventoryService(
            inventory,
            equipment,
            objectMods,
            itemEvents,
            formLookup.EquipSlot,
            InventoryItemInfo,
            formLookup.Keywords,
            (actor, item) => carriedForms.Set(actor, item));

    private static InventoryItemEntry? InventoryItemInfo(string key)
    {
        using var hold = new RecordReadScope();
        var item = UiRecordSources.Current()?.Items.Find(key);
        return item is null ? null : new InventoryItemEntry(key, item.Name, 0, item.Weight ?? 0,
            item.Value ?? 0, false, false, false);
    }
}
