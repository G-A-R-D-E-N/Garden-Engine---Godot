using System;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed class PapyrusNativeBinder(PapyrusRuntime runtime)
{
    private static readonly PapyrusFormLookupPort FormLookup = new(
        RadicleFormLookup.Resolve,
        RadicleFormLookup.GlobalValue,
        RadicleFormLookup.EquipSlot,
        RadicleFormLookup.Keywords);

    private IReferenceInventoryAccess? _inventory;
    private ReferenceItemEvents? _itemEvents;
    private GameSession? Session => runtime.Session;
    private SceneWorld? SceneHost => runtime.SceneHost;

    internal void BindActorSystems()
    {
        if (Session is null || runtime.Flow.ActorEventsBound) return;
        runtime.CombatNatives = PapyrusActorHostBinder.Bind(Session, runtime.Blocks, runtime.Teammates, ResolveSceneAlias);
        runtime.ActorStateNatives = PapyrusActorStateHost.BindState(Session);
        PapyrusActorStateHost.BindPerks(Session, runtime.IsPlayerReference);
        PapyrusActorStateHost.BindFaction(Session, runtime.IsPlayerReference);
        PapyrusActorStateHost.BindCrime(Session);
        PapyrusActorNativeBinder.Bind(Session);
        PapyrusCombatNativeBinder.Bind(Session);
        BindReferenceNatives();
        PapyrusReferenceNativeBinder.BindFastTravel(Session, PapyrusReferenceHost.ReadMapMarker, runtime.References.QueueFastTravel, ResolveSceneAlias);
        runtime.SceneState.Bind();
        PapyrusQuestLaneBinder.Bind(Session, runtime.Flow.StoryWaiter);
        runtime.Looks = PapyrusUiAndAudioBinder.BindLooks(Session, runtime.Registrations, result => runtime.ChargenNatives?.RecordCharGenResult(result));
        BindThirdRailNatives();
        runtime.Flow.BindActorEvents(Session);
    }

    internal void CommitSpecialActorValue(string playerKey, string statId, double value) =>
        runtime.ActorValueOverlay.Set(playerKey, PapyrusRecordBinder.ResolveActorValueKey(statId), value);

    internal void AdoptQuestNatives()
    {
        if (Session?.Host is RadicleScriptHost radicleHost && Session.Services is { } services)
        {
            QuestSceneAdoption.Enable(radicleHost, services);
            UiMenuServiceAdoption.Enable(radicleHost, services);
            FormListAndSceneServiceAdoption.Enable(radicleHost, services);
            ScriptHostLatentAdoption.Enable(radicleHost, services);
        }
    }

    private string? ResolveSceneAlias(string quest, int alias) => SceneHost?.Aliases.Resolve(quest, alias);

    private void BindReferenceNatives()
    {
        var bound = PapyrusReferenceNativeBinder.BindReferences(new PapyrusReferenceBindContext(
            Session!,
            runtime.ActivateParents,
            runtime.AnimationPlayback,
            runtime.Timers,
            runtime.GameTimers,
            runtime.Registrations,
            runtime.Equipment,
            runtime.CarriedForms,
            runtime.IsPlayerReference,
            ResolveSceneAlias,
            runtime.References.ActivateDefault,
            FormLookup));
        runtime.References.Activations = bound.Activations;
        runtime.Animations = bound.Animations;
        _inventory = bound.Inventory;
        _itemEvents = bound.ItemEvents;
        runtime.References.ItemEvents = bound.ItemEvents;
        runtime.InventoryNatives = bound.InventoryNatives;
        runtime.EquipmentNatives = bound.EquipmentNatives;
    }

    private void BindThirdRailNatives()
    {
        var world = PapyrusWorldNativeBinder.BindCoreAndWorld(new PapyrusWorldBindContext(
            Session!,
            runtime.CustomEvents,
            runtime.Registrations,
            runtime.DoorLocks,
            runtime.ActorValueOverlay,
            runtime.ActiveMagicEffects,
            runtime.Keywords,
            runtime.ActorRuntimeOverlay,
            runtime.LocationRefTypes,
            new StartupHost(runtime),
            FormLookup,
            runtime.References.MarkGameClock,
            runtime.Flow.QueueScriptStoryEvent,
            runtime.References.ReferencePosition,
            key => PapyrusRuntime.PackageReevaluator?.Invoke(key) ?? false,
            runtime.References.CombatTargetsOf,
            runtime.References.IsWithinBuildableArea));
        PapyrusUiAndAudioBinder.BindPresentation(
            Session!.Host,
            PapyrusPresentationBridge.Bind,
            () => runtime.IsInsideTree() ? PapyrusReferenceHost.FindPlayer(runtime.GetTree().Root) : null);
        var (chargen, chargenNatives) = PapyrusUiAndAudioBinder.BindChargen(
            Session,
            new ChargenHost(runtime, this),
            PapyrusPresentationBridge.BoundNatives,
            runtime.EquipmentNatives);
        runtime.ChargenNatives = chargen;
        var placer = new LiveFormPlacer(runtime.Hazards);
        var services = PlayHost.CreatePapyrusServices(
            key => PapyrusRuntimeWiring.ToEnginePosition(runtime.References.ReferencePosition(key)),
            new PlayWorldValueOwner(runtime),
            PapyrusRuntimeWiring.CreateAudioVisualService(runtime.RefLoops, runtime.References.PlayScriptSound, runtime.References.StopScriptSound),
            Session.FastTravel!,
            runtime,
            PapyrusRuntimeWiring.CreateActorValueService(runtime.ActorValueOverlay, runtime.ActiveMagicEffects, RadicleActorValueBase.Read, PapyrusActorStateHost.LifeOf, runtime.ActorRuntimeOverlay, runtime.Teammates, runtime.IsPlayerReference),
            PapyrusReferenceNativeBinder.CreateInventoryService(_inventory!, runtime.Equipment, Session.ObjectMods!, _itemEvents!, runtime.CarriedForms, FormLookup),
            placer.Place);
        if (services.ScriptHostState is LiveScriptHostState hostState)
        {
            hostState.LinkedRefSource = RadicleLinkedRefs.Read;
            hostState.FormPlacer = placer;
        }
        Session.Services = services;
        PapyrusDialogueNativeBinder.Bind(Session, runtime.Scenes, runtime.Teammates, runtime.IsPlayerReference);
        PapyrusWorkshopNativeBinder.Bind(Session, runtime, services.Inventory);
        PapyrusBinderLog.PrintUnbound(new PlaceAtMeNativeAdapters(Session.Host, Session.Gate, placer, services.WorldMutation).Bind());
        new UnsupportedNativeAdapters(Session.Host, Session.Gate, PapyrusBinderLog.Warn).Bind();
        if (Session.Host is RadicleScriptHost radicleHost)
        {
            var generatedNatives = world.Position.Natives
                .Concat(runtime.InventoryNatives?.Natives.Where(outcome => InventoryServiceNativeAdapters.Adopted.Contains(outcome.Family.Native))
                    ?? Array.Empty<AdapterOutcome>())
                .Concat(runtime.EquipmentNatives?.Natives.Where(outcome => EquipmentServiceNativeAdapters.Adopted.Contains(outcome.Family.Native))
                    ?? Array.Empty<AdapterOutcome>())
                .Concat(world.ActorValue.Natives.Where(outcome => ActorValueServiceNativeAdapters.Adopted.Contains(outcome.Family.Native)))
                .Concat(runtime.CombatNatives?.Natives.Where(outcome => ActorLifeServiceNativeAdapters.Adopted.Contains(outcome.Family.Native))
                    ?? Array.Empty<AdapterOutcome>())
                .Concat(runtime.ActorStateNatives?.Natives.Where(outcome => ActorLifeServiceNativeAdapters.Adopted.Contains(outcome.Family.Native))
                    ?? Array.Empty<AdapterOutcome>())
                .Where(outcome => outcome.State == AdapterState.Bound)
                .Select(outcome => outcome.Family.Native);
            radicleHost.EnableGeneratedDispatch(services, generatedNatives);
            CoreServiceAdoption.Enable(radicleHost, services);
            WorldServiceAdoption.Enable(radicleHost, services);
            UiAudioServiceAdoption.Enable(radicleHost, services);
            ReferenceServiceAdoption.Enable(radicleHost, services);
            ReferenceWorldServiceAdoption.Enable(radicleHost, services);
            WorldInteractionServiceAdoption.Enable(radicleHost, services);
            ScriptObjectServiceAdoption.Enable(radicleHost, services);
            QuestSceneAdoption.Enable(radicleHost, services);
            AliasServiceAdoption.Enable(radicleHost, services);
            HostEventServiceAdoption.Enable(radicleHost, services);
            DialogueServiceAdoption.Enable(radicleHost, services);
            WorkshopServiceAdoption.Enable(radicleHost, services);
            ScriptEventServiceAdoption.Enable(radicleHost, services);
            ActorFactsServiceAdoption.Enable(radicleHost, services);
            RefuseServiceAdoption.Enable(radicleHost, services);
            FormListAndSceneServiceAdoption.Enable(radicleHost, services);
            ScriptHostLatentAdoption.Enable(radicleHost, services);
        }
        PapyrusBinderLog.PrintUnbound(world.Reports);
        PapyrusBinderLog.PrintUnbound(chargenNatives);
        PapyrusBinderLog.PublishUnboundRefusals(Session.Host);
    }

    private sealed class ChargenHost(PapyrusRuntime runtime, PapyrusNativeBinder binder) : IChargenNativeHost
    {
        public bool MoveTo(string mover, string target, double[] offsets) => runtime.References.MoveReference(mover, target, offsets);
        public void Log(string message) => PapyrusBinderLog.Print(message);
        public void EnqueueMenuEvent(string menu, bool opening) => runtime.Looks?.EnqueueMenuEvent(menu, opening);
        public bool HasActorValueWriter => true;
        public void SetActorValue(string actor, string value, double amount) => binder.CommitSpecialActorValue(actor, value, amount);
        public string? PlayerRefKey() => PapyrusRecordBinder.PlayerRefKey();
        public bool HasSoundPlayer => true;
        public int? PlaySound(string sound, string? source) => runtime.References.PlayScriptSound(sound, source);
        public bool? PlayIdle(string actor, string idle) => runtime.References.PlayActorIdle(actor, idle);
        public bool? Is3DLoaded(string reference) => binder.Session?.Services is { } live ? live.WorldQuery.IsReferenceLoaded(reference) : runtime.References.IsReference3DLoaded(reference);
        public bool? TranslateTo(string reference, double x, double y, double z, double rx, double ry, double rz, double speed, double maxRotationSpeed) => runtime.References.StartReferenceTranslation(reference, x, y, z, rx, ry, rz, speed, maxRotationSpeed);
        public void StopTranslation(string reference) => runtime.References.StopReferenceTranslation(reference);
        public string? CreateLayerId() => PapyrusRecordBinder.AllocateInputLayerId();
        public bool? PlayIdleWithTarget(string actor, string idle, string target) => runtime.References.PlayActorIdleWithTarget(actor, idle, target);
        public void SetEquipped(string actor, string? item) => runtime.CarriedForms.Set(actor, item);
        public string? BaseObject(string reference) => PapyrusRecordBinder.ReferenceBaseObject(reference);
        public string? FormType(string form) => PapyrusRecordBinder.FormType(form, FormLookup.Resolve);
        public bool HasAliasResolver => true;
        public string? ResolveAlias(string quest, int aliasId) => runtime.Session.ResolveQuestAlias?.Invoke(quest, aliasId);
    }

    private sealed class StartupHost(PapyrusRuntime runtime) : IStartupNativeHost
    {
        public void Log(string message) => PapyrusBinderLog.Print(message);
        public bool HasDifficulty => false;
        public int Difficulty() => throw new InvalidOperationException();
        public bool HasIsPluginInstalled => true;
        public bool IsPluginInstalled(string name) => runtime.Session?.Services is { } live
            ? live.WorldQuery.IsPluginInstalled(name)
            : PapyrusRecordBinder.IsPluginInstalledFromLoadOrder(name);
        public bool HasSetPlayerAiDriven => false;
        public void SetPlayerAiDriven(bool driven) => throw new InvalidOperationException();
        public bool HasRequestAutoSave => true;
        public void RequestAutoSave() => PapyrusRecordBinder.QueueScriptSave(true);
        public bool HasRequestSave => true;
        public void RequestSave() => PapyrusRecordBinder.QueueScriptSave(false);
        public bool HasIsInMenuMode => true;
        public bool IsInMenuMode() => runtime.GetTree().Paused;
        public bool HasStopSoundInstance => true;
        public void StopSoundInstance(int instance) => runtime.References.StopScriptSound(instance);
        public bool HasSetCamSwitch => true;
        public void SetCamSwitch(string layer, bool enabled) => PapyrusRecordBinder.SetCamSwitch(layer, enabled);
        public bool HasSetMusicType => false;
        public void SetMusicType(string music, bool active) => throw new InvalidOperationException();
        public bool HasChangeImageSpace => true;
        public void ChangeImageSpace(string? key, bool apply, double seconds) => PapyrusStartupHookHost.ChangeImageSpace(key, apply, seconds);
        public bool HasPopImageSpace => true;
        public void PopImageSpace(string from, string? to, double strength) => PapyrusStartupHookHost.PopImageSpace(from, to, strength);
        public bool HasPreloadTargetArea => true;
        public void PreloadTargetArea(string reference) => PapyrusStartupHookHost.PreloadTargetArea(runtime, runtime.IsPlayerReference, () => runtime.Session, reference);
        public bool HasSetRadioOn => true;
        public void SetRadioOn(string reference, bool on) => PapyrusRuntimeWiring.SetRadioOn(runtime.RefLoops, reference, on);
        public bool HasIsRadioOn => true;
        public bool IsRadioOn(string reference) => runtime.RefLoops.IsOn(reference);
        public bool HasHasDirectLos => true;
        public bool HasDirectLos(string viewer, string target, string sourceNode, string targetNode) => PapyrusStartupHookHost.HasDirectLos(runtime, runtime.IsPlayerReference, viewer, target, sourceNode, targetNode);
        public bool HasIsTalking => false;
        public bool IsTalking(string reference) => throw new InvalidOperationException();
        public bool HasMergeNamingRules => false;
        public void MergeNamingRules(string target, string source) => throw new InvalidOperationException();
    }
}

internal sealed class PlayWorldValueOwner(PapyrusRuntime runtime) : IWorldValueOwner
{
    private readonly DoorOpenAccess _doors = new();

    public bool IsDoorLocked(string key) => IsReference(key) && runtime.DoorLocks.IsLocked(key);

    public int GetLockLevel(string key) => UiRecordSources.Current() is { } sources
        ? new RadicleLockFacts(sources.Records, _ => false).Level(key) ?? 0 : 0;

    public bool SetDoorLocked(string key, bool locked, bool isLockOperation)
    {
        if (!IsReference(key)) return false;
        runtime.DoorLocks.SetLocked(key, locked);
        return true;
    }

    public double GetGlobalValue(string key) => GlobalVariables.Current.Get(key) ?? RadicleFormLookup.GlobalValue(key) ?? 0;

    public bool SetGlobalValue(string key, double value) =>
        RadicleFormLookup.Resolve(key)?.Signature == "GLOB" && GlobalVariables.Current.Set(key, value);

    public bool? IsReferenceEnabled(string key) => ActorEnableState.IsEnabled(key);

    public bool? IsReferenceLoaded(string key) => runtime.References.IsReference3DLoaded(key);

    public bool? IsPluginInstalled(string name) => GameLoader.HasLoadOrder
        ? GameLoader.PluginPaths.Any(path => string.Equals(System.IO.Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
        : throw new InvalidOperationException("Game.IsPluginInstalled: no load order is loaded");

    public bool? SetReferenceEnabled(string key, bool enabled)
    {
        SpawnService.QueueEnabled(key, enabled);
        return true;
    }

    public bool? DeleteReference(string key)
    {
        SpawnService.QueueEnabled(key, false);
        return true;
    }

    public bool? SetOpenState(string key, bool open) => _doors.TrySetOpen(key, open);

    public bool? ActivateReference(string targetRefKey, string? activatorRefKey, bool defaultProcessingOnly)
    {
        var activator = string.IsNullOrWhiteSpace(activatorRefKey)
            ? PapyrusValue.None
            : PapyrusValue.FromObject(new EngineObjectReference(activatorRefKey));
        if (!defaultProcessingOnly) runtime.References.Activations?.Enqueue(targetRefKey, activator);
        return runtime.References.ActivateDefault(targetRefKey, activator, defaultProcessingOnly);
    }

    public bool? IsActivationBlocked(string key) => runtime.Blocks.IsBlocked(key);

    public bool? SetActivationBlocked(string key, bool blocked, bool hideActivateText)
    {
        runtime.Blocks.Set(key, blocked, hideActivateText);
        return true;
    }

    public bool? RequestFastTravel(string destinationRefKey) => runtime.References.QueueFastTravel(destinationRefKey);

    public bool? AddMapMarkerToMap(string markerRefKey, bool allowFastTravel) =>
        runtime.Session?.FastTravel is { } travel ? travel.AddToMap(markerRefKey, allowFastTravel) : null;

    public bool? SetMapMarkerFastTravel(string markerRefKey, bool enabled) =>
        runtime.Session?.FastTravel is { } travel ? travel.SetMarkerTravel(markerRefKey, enabled) : null;

    public bool? CanFastTravelToMarker(string markerRefKey) =>
        runtime.Session?.FastTravel is { } travel ? travel.Marker(markerRefKey) is { CanTravel: true } : null;

    public bool TryGetLinkedReference(string refKey, string? keywordKey, out string? targetRefKey)
    {
        targetRefKey = RadicleLinkedRefs.Read(refKey, keywordKey);
        return true;
    }

    public int? GetOpenState(string key) =>
        _doors.TryGetOpen(key, out var open)
            ? (open ? ReferenceOpenStates.Open : ReferenceOpenStates.Closed)
            : runtime.AnimationPlayback.OpenState(key) ?? 0;

    private bool IsReference(string key) => RadicleFormLookup.Resolve(key)?.Signature is "REFR" or "ACHR"
        || runtime.Session?.Host is RadicleScriptHost host
            && host.HasReferenceIdentity(key, candidate => IsLiveDynamicReference(candidate, runtime.Hazards.Contains, IsRegisteredActor));

    internal static bool IsLiveDynamicReference(string key, Func<string, bool> isHazard, Func<string, bool> isActor) =>
        isHazard(key) || isActor(key);

    private static bool IsRegisteredActor(string key) => ActorRegistry.Find(key) is not null;
}

internal sealed class LiveFormPlacer(HazardHost hazards) : IFormPlacer
{
    public string? ScriptType(string baseFormKey) => hazards.Supports(baseFormKey) ? null : "Actor";

    public bool Supports(string baseFormKey)
    {
        if (hazards.Supports(baseFormKey)) return true;
        return PlayHost.TryReadRecords(records => new RadicleRecordReader(records).Signature(baseFormKey) == "NPC_", out var npc,
            ex => GD.PushWarning($"LiveFormPlacer.Supports record read failed: {ex.Message}")) && npc;
    }

    public string? Place(string receiverRefKey, string baseFormKey)
    {
        if (hazards.Supports(baseFormKey)) return hazards.Place(receiverRefKey, baseFormKey);
        if ((ReferenceEnable.Find(receiverRefKey) ?? ActorRegistry.Find(receiverRefKey)?.Node) is not { } anchor || anchor.GetParent() is not { } parent) return null;
        var actor = SpawnService.Place(baseFormKey, anchor.GlobalTransform, parent);
        if (actor is null) return null;
        var token = actor.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        if (ActorRegistry.Find(token)?.Node == actor) return token;
        SpawnService.Remove(actor);
        return null;
    }
}
