using System;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth;

internal static class PapyrusWorldSystemBinder
{
    internal static readonly PapyrusFormLookupPort FormLookup = new(
        RadicleFormLookup.Resolve,
        RadicleFormLookup.GlobalValue,
        RadicleFormLookup.EquipSlot,
        RadicleFormLookup.Keywords);

    internal static void BindAll(
        PapyrusRuntime runtime,
        GameSession session,
        ScriptedDoorLocks doorLocks,
        CarryState carriedForms,
        LoopingRefs refLoops)
    {
        NpcSpawnStats.ResetBaseFlags();
        PapyrusCombatHost.ResetRelations();
        session.FastTravel = new FastTravelState(PapyrusReferenceHost.TryReadMapMarker);
        session.Radio = OpenCommonwealth.Services.Audio.RadioBroadcaster.Shared;
        runtime.References.Activations = PapyrusGeneratedNativeRegistry.CreateActivations(
            runtime, session, doorLocks,
            parentKey => runtime.ActivateParents.ChildrenOf(parentKey).Select(link => (link.ChildRefKey, link.DelaySeconds)).ToArray());
        runtime.Animations = PapyrusGeneratedNativeRegistry.CreateAnimations(
            session,
            runtime.ReferencePlayback,
            (quest, alias) => runtime.SceneHost?.Aliases.Resolve(quest, alias));
        var inventory = PapyrusInventoryHost.AccessInventory(runtime.IsPlayerReference);
        var modRecords = PlayerWeaponRecords.ModRecords();
        OpenCommonwealth.Services.Papyrus.Natives.OmodPropertiesReader modRecordsReader = modKey => PlayRecordAccess.TryReadRecords(
            records => modRecords.Properties(modKey),
            out var props,
            ex => Godot.GD.PushWarning($"PapyrusWorldSystemBinder.CreateObjectMods record read failed: {ex.Message}"))
            ? props
            : null;
        session.ObjectMods = PapyrusInventoryHost.CreateObjectMods(inventory, modRecordsReader);
        var itemEvents = new ReferenceItemEvents(runtime.Registrations, (list, item) => session.FormLists?.HasForm(list, item) == true);
        runtime.References.ItemEvents = itemEvents;
        var playerGear = PapyrusInventoryHost.CreatePlayerGearSync(runtime.Equipment, runtime.IsPlayerReference);
        OpenCommonwealth.Services.Ui.PipBoy.PlayerGearSync.Current = playerGear;
        playerGear.Pull();

        runtime.SceneState.Bind();
        PapyrusQuestLaneHost.Attach(session, runtime.Flow.StoryWaiter);
        var (looks, looksReport) = PapyrusChargenUiWiring.CreateLooksAdapter(
            session,
            runtime.Registrations,
            result => runtime.ChargenNatives?.RecordCharGenResult(result));
        runtime.Looks = looks;
        PapyrusBinderLog.PrintUnbound(looksReport);

        PapyrusWorldNativeHosts.InitializeFormLists(session);
        var worldDeps = new PapyrusWorldHostDependencies(
            runtime,
            () => runtime.Session,
            runtime.References,
            runtime.IsPlayerReference,
            doorLocks,
            runtime.Keywords,
            runtime.LocRefOverlay,
            runtime.Flow.QueueScriptStoryEvent,
            runtime.ActorValueOverlay,
            () => runtime.Looks,
            carriedForms,
            refLoops);
        session.WorldHost = PapyrusWorldNativeHosts.CreateWorldHost(worldDeps, FormLookup);
        PapyrusAudioUiWiring.WirePresentationHandlers(() => runtime.IsInsideTree() ? PapyrusReferenceHost.FindPlayer(runtime.GetTree().Root) : null);
        var chargenHost = PapyrusWorldNativeHosts.CreateChargenHost(worldDeps, FormLookup);
        session.ChargenHost = chargenHost;
        var (chargen, chargenReport) = PapyrusChargenUiWiring.CreateChargenAdapter(session, chargenHost);
        runtime.ChargenNatives = chargen;
        var liveEffects = new LiveVisualEffects { Name = "LiveVisualEffects" };
        runtime.LiveEffects = liveEffects;
        if (runtime.IsInsideTree()) runtime.AddChild(liveEffects);
        var audioService = PapyrusAudioUiWiring.CreateAudioVisualService(refLoops, runtime.References.Audio.PlayScriptSound, runtime.References.Audio.StopScriptSound, liveEffects, runtime.References.Audio.SetScriptSoundVolume,
            () => OpenCommonwealth.UI.Bootstrap.PipBoyRadioFeed.Build(session));
        var actorValueService = PapyrusActorServiceWiring.CreateActorValueService(
            runtime.ActorValueOverlay,
            runtime.ActiveMagicEffects,
            RadicleActorValueBase.Read,
            PapyrusActorServiceWiring.LifeOf,
            new ActorRuntimeWiring(
                runtime.ActorRuntimeOverlay,
                runtime.Teammates,
                runtime.IsPlayerReference,
                key => ScriptRuntimeAccess.PackageReevaluator?.Invoke(key) ?? false));
        var services = AttachWorldServices(
            worldDeps, runtime, session, audioService, actorValueService, inventory, itemEvents, FormLookup);
        CompanionPackDriver.WatchSession(runtime);
        runtime.PublishTeammateStore();
        PapyrusGeneratedNativeRegistry.BindAll(session, services, chargenReport);
    }

    private static IEngineServices AttachWorldServices(
        PapyrusWorldHostDependencies deps,
        PapyrusRuntime runtime,
        GameSession session,
        IAudioVisualService audioService,
        IActorStateService actorValueService,
        IReferenceInventoryAccess inventory,
        ReferenceItemEvents itemEvents,
        PapyrusFormLookupPort formLookup)
    {
        var placer = new LiveFormPlacer(runtime.Hazards, () => session.LeveledLists);
        var doors = new PapyrusWorldDoors(deps.GetSession, deps.DoorLocks, runtime.ReferencePlayback.OpenState, runtime.Hazards);
        var queries = new PapyrusWorldQueryBridge(deps.GetSession, deps.References, runtime.Blocks);
        var items = PapyrusInventoryHost.CreateInventoryService(inventory, runtime.Equipment, session.ObjectMods!, itemEvents, deps.CarriedForms, formLookup, runtime.IsPlayerReference);
        items.Consume = (actor, item) => PapyrusActorServiceWiring.Consume(runtime.ActiveMagicEffects, actorValueService, actor, item);
        var services = PlaySessionServices.CreatePapyrusServices(
            key => deps.References.ReferencePosition(key) is { } pos ? new EngineVector3(pos.X, pos.Y, pos.Z) : null,
            new PapyrusWorldValueOwner(doors, queries),
            audioService,
            session.FastTravel!,
            runtime,
            actorValueService,
            items,
            PlayerControlLock.Current,
            placer.Place);
        if (services.ScriptHostState is LiveScriptHostState hostState)
        {
            hostState.LinkedRefSource = (key, keyword) =>
                ReferenceOverrides.Current.TryGetLink(key, keyword, out var held) ? held : RadicleLinkedRefs.Read(key, keyword);
            hostState.ParentCellSource = key => deps.IsPlayerReference(key) || ActorRegistry.Find(key) is not null
                ? PlayTravelHost.CurrentInteriorCell
                : RadicleFormLookup.PlacementWithCell(key)?.CellKey;
            hostState.CurrentLocationSource = key =>
            {
                var cell = deps.IsPlayerReference(key) ? PlayerCellLocation.CellKey()
                    : ActorRegistry.Find(key)?.Node is { } actor ? PlayerCellLocation.CellKeyOf(actor)
                    : (ContainerLedger.Current.Companions.Current is { Spot: { } spot } held && held.RefKey == key ? spot.Cell : null)
                        ?? (ReferenceEnable.Find(key) is { } placed ? PlayerCellLocation.CellKeyOf(placed) : null)
                        ?? (session.PersistentPositionOf(key) is null ? RadicleFormLookup.PlacementWithCell(key)?.CellKey : null);
                return cell is not null && PlayerCellLocation.LocationOf(cell) is { Length: > 0 } location ? location : null;
            };
            hostState.SitStateSource = key => deps.IsPlayerReference(key)
                && PapyrusReferenceLookup.FindPlayer(deps.HostNode.GetTree().Root) is PlayerController { IsSeatedOnFurniture: true } ? 3 : 0;
            hostState.FormPlacer = placer;
        }
        session.Services = services;
        PapyrusDialogueHost.Attach(session, runtime.Teammates, deps.IsPlayerReference);
        runtime.Teammates.Revoked += key =>
        {
            ContainerLedger.Current.Companions.Dismiss(key);
            CompanionPackDriver.EndForced(runtime, key);
            actorValueService.EvaluatePackages(key);
        };
        if (services.Inventory is LiveInventoryService liveInventory) liveInventory.Workshop = new PapyrusWorkshopHost(runtime);
        return services;
    }

    internal static void AdoptQuestNatives(GameSession? session) =>
        PapyrusGeneratedNativeRegistry.AdoptQuestNatives(session);
}
