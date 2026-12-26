using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal readonly record struct PapyrusFormLookupPort(
    Func<string, (string Key, string? Signature)?> Resolve,
    Func<string, double?> GlobalValue,
    EquipSlotReader EquipSlot,
    Func<string, IReadOnlyCollection<string>?> Keywords);

internal static class PapyrusInventoryHost
{
    internal static ScriptedDoorLocks CreateDoorLocks() =>
        new(() => DoorInteraction.Create(null)?.Doors, ContainerLedger.Current);

    internal static IReferenceInventoryAccess AccessInventory(Func<string, bool> isPlayerReference) =>
        RadicleContainerSeed.LedgerAccessFor(ContainerLedger.Current, PlayerItems.Current, isPlayerReference);

    internal static ObjectModStack CreateObjectMods(IReferenceInventoryAccess access, OmodPropertiesReader properties, KeywordFormPredicate isKeyword, Func<string, byte>? priorityOf = null) =>
        new(properties, isKeyword, (_, row) => row.Value1Form is not null)
        {
            MirrorAccess = access,
            PriorityOf = priorityOf,
            WithModState = (state, mod) => state is ItemState item && !item.Has(mod) ? item.With(mod) : state,
            WithoutModState = (state, mod) => state is ItemState item && item.Has(mod) ? item.Without(mod) : state,
            ModsReader = (state, _) => state is ItemState item ? item.Mods.ToArray() : null,
        };

    internal static OpenCommonwealth.Services.Ui.PipBoy.PlayerGearSync CreatePlayerGearSync(ActorEquipment equipment, Func<string, bool> isPlayerReference) =>
        new(equipment, PlayerIdentity.PlayerRefKey, isPlayerReference,
            () => LivePlayer()?.Equipment,
            () => LivePlayer() is { } player && OpenCommonwealth.UI.UiRecordSources.Current() is { } sources ? player.EquipBinding(sources) : null);

    private static PlayerController? LivePlayer() =>
        ActorRegistry.Player?.Node is PlayerController player && Godot.GodotObject.IsInstanceValid(player) ? player : null;

    internal static LiveInventoryService CreateInventoryService(
        IReferenceInventoryAccess inventory,
        ActorEquipment equipment,
        ObjectModStack objectMods,
        ReferenceItemEvents itemEvents,
        CarryState carriedForms,
        PapyrusFormLookupPort formLookup,
        Func<string, bool> isPlayerReference) =>
        new LiveInventoryService(
            inventory,
            equipment,
            objectMods,
            itemEvents,
            formLookup.EquipSlot,
            PapyrusWorkshopHost.InventoryItemInfo,
            formLookup.Keywords,
            (actor, item) => carriedForms.Set(actor, item))
        {
            WorldItems = key => FindWorldItem(key, isPlayerReference),
            Warn = message => Godot.GD.PushWarning(message),
        };

    private static WorldItem? FindWorldItem(string refKey, Func<string, bool> isPlayerReference)
    {
        if (ReferenceEnable.Find(refKey) is not { } node || node.IsQueuedForDeletion()) return null;
        var target = ActivationTargets.From(node);
        if (!ItemPickup.ItemBaseTypes.Contains(target.BaseType) || target.BaseKey.Length == 0 || ContainerLedger.Current.IsTaken(target.RefKey)) return null;
        var dropped = target.RefKey.StartsWith(DroppedItemStates.TokenPrefix, StringComparison.Ordinal);
        return new WorldItem(target.BaseKey, Math.Max(1, target.Count), holder =>
        {
            ScriptRuntimeAccess.Of(node)?.ContainerChanged(node, isPlayerReference(holder) ? LivePlayer() : ReferenceEnable.Find(holder));
            if (dropped)
            {
                DroppedItemStates.Current.Take(target.RefKey);
                node.QueueFree();
                return;
            }
            ContainerLedger.Current.MarkTaken(target.RefKey);
            TakenReference.SetTaken(node, true);
        }, dropped ? DroppedItemStates.Current.StateOf(target.RefKey) : null);
    }
}
