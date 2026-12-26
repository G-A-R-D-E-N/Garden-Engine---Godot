using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting.Weather;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PapyrusGeneratedNativeRegistry
{
    private static readonly HashSet<NativeId> StaticNatives =
    [
        new("InputEnableLayer", "Create"),
        new("ImageSpaceModifier", "RemoveCrossFade"),
    ];

    private static readonly NativeId[] ReferencePositionNatives =
    [
        new("ObjectReference", "GetPositionX"),
        new("ObjectReference", "GetPositionY"),
        new("ObjectReference", "GetPositionZ"),
    ];

    internal static void AdoptQuestNatives(GameSession? session)
    {
        if (session?.Host is RadicleScriptHost radicleHost && session.Services is { } services)
        {
            QuestSceneAdoption.Enable(radicleHost, services);
            UiMenuServiceAdoption.Enable(radicleHost, services);
            FormListAndSceneServiceAdoption.Enable(radicleHost, services);
            ScriptHostLatentAdoption.Enable(radicleHost, services);
        }
    }

    internal static DeferredActivations CreateActivations(PapyrusRuntime runtime, GameSession session, ScriptedDoorLocks doorLocks,
        Func<string, (string ChildRefKey, float DelaySeconds)[]> childrenOf) =>
        new(session.Events, key => runtime.Blocks.IsBlocked(key) ? [] : childrenOf(key), DeferredActivations.ChildrenOnly((child, activator) => ActivateChild(runtime, doorLocks, child, activator)));

    private static void ActivateChild(PapyrusRuntime runtime, ScriptedDoorLocks doorLocks, string child, PapyrusValue activator)
    {
        if (activator.Reference is EngineObjectReference reference && runtime.IsPlayerReference(reference.Owner?.Discriminator ?? reference.Identity))
        {
            runtime.References.ActivateDefault(child, activator, false);
            return;
        }
        if (runtime.Blocks.IsBlocked(child) || doorLocks.IsLocked(child)) return;
        if (DoorOpenAccess.Find(child) is not { } door || !door.IsInGroup("doors"))
        {
            runtime.References.ActivateDefault(child, activator, false);
            return;
        }
        if (door.IsInGroup("teleport_doors")) return;
        var doors = new DoorOpenAccess();
        if (doors.TryGetOpen(child, out var open)) doors.TrySetOpen(child, !open);
    }

    internal static ReferenceAnimationNativeAdapters CreateAnimations(GameSession session, ReferenceAnimations animationPlayback, Func<string, int, string?> resolveSceneAlias) =>
        new(session.Host, session.Gate, animationPlayback, resolveSceneAlias);

    internal static void BindAll(GameSession session, IEngineServices services, AdapterReport chargenReport, PapyrusRuntime runtime)
    {
        new UnsupportedNativeAdapters(session.Host, session.Gate, PapyrusBinderLog.Warn).Bind();
        if (session.Host is RadicleScriptHost radicleHost)
        {
            radicleHost.InputLayerReleased -= OnInputLayerReleased;
            radicleHost.InputLayerReleased += OnInputLayerReleased;
            RegisterGeneratedAdapters(radicleHost, services, session.FormLists is not null);
            EnableServiceAdoptions(radicleHost, services);
        }
        new SupplementNativeAdapters(
            session.Host,
            PapyrusBinderLog.Print,
            () => session.LeveledLists,
            resolveAlias: (quest, alias) => session.ResolveQuestAlias?.Invoke(quest, alias),
            releaseWeather: ReleaseWeather,
            overrideWeather: OverrideWeather,
            classifyWeather: ClassifyWeather,
            warnFatigue: WarnFatigue).Bind();
        PapyrusBinderLog.PrintUnbound(chargenReport);
        var owners = new PapyrusReferenceOwnerRecords(session);
        new ReferenceOverrideNativeAdapters(session.Host, ReferenceOverrides.Current, owners).Bind();
        new PapyrusWorkshopSimNatives(session.Host, services, runtime.LocRefOverlay, owners, runtime).Bind();
        if (session.Host is RadicleScriptHost formHost) InstallFormData(formHost);
        PapyrusCellTriggerHost.RegisterNatives(session.Host);
        session.Host.TryRegisterNative(new NativeId("Utility", "GetCurrentRealTime"), _ => PapyrusValue.FromFloat(Godot.Time.GetTicksMsec() / 1000.0));
    }

    private static void OnInputLayerReleased(string layerId) => PlayerControlLock.Current.Delete(layerId);

    private static bool ReleaseWeather()
    {
        if (EnvironmentController.Active is not { LiveWeather: { } weather } environment) return false;
        weather.Release(environment.Clock.CalendarHours);
        return true;
    }

    private static bool OverrideWeather(string weatherKey, bool locked, bool instant)
    {
        if (EnvironmentController.Active is not { LiveWeather: { } weather } environment) return false;
        environment.ForceWeather(weatherKey, instant, locked);
        return ClimateWeatherList.IndexOf(weather.Weathers, weatherKey) >= 0;
    }

    private static int ClassifyWeather(string weatherKey) =>
        GameLoader.TryParseKey(weatherKey, out var key) && PlayRecordAccess.TryReadRecords(
            records => (int)WeatherRecords.Classify(RecordEnvironmentAdapter.Of(records.Environment), key),
            out var classification,
            ex => PapyrusBinderLog.Warn($"Weather.GetClassification {weatherKey}: {ex.Message}"))
            ? classification
            : -1;

    private static void WarnFatigue()
    {
        if (!PlayRecordAccess.TryReadRecords(records => GmstSettings.Text(new RadicleRecordReader(records), "sFatigueWarningString"), out var text,
                ex => PapyrusBinderLog.Warn($"Game.ShowFatigueWarningOnHUD: {ex.Message}"))
            || string.IsNullOrWhiteSpace(text)) return;
        if (GameUI.Current is { } ui && GodotObject.IsInstanceValid(ui)) ui.Hud?.Toasts.Post(text, ToastKind.Warning);
    }

    // Requires: runs after every native that shadows an inherited built-in (ObjectReference.HasKeyword) is registered; the host keeps the environment alive until it is disposed or replaced.
    private static void InstallFormData(RadicleScriptHost host)
    {
        if (GameLoader.ActiveRecords is not { } records) return;
        LoadSession.TryRead(records.Environment, () => { host.InstallFormData(RecordEnvironmentAdapter.Of(records.Environment)); return true; }, out _);
    }

    private static void RegisterGeneratedAdapters(RadicleScriptHost host, IEngineServices services, bool hasFormLists)
    {
        IEnumerable<NativeId> FilterFormList(IEnumerable<NativeId> natives) =>
            hasFormLists ? natives : natives.Where(native => native.Script != "FormList");

        RegisterGeneratedNatives(host, services, CoreServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, FilterFormList(WorldServiceNativeAdapters.Adopted));
        RegisterGeneratedNatives(host, services, FilterFormList(WorldStateServiceNativeAdapters.Adopted));
        RegisterGeneratedNatives(host, services, UiAudioServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ReferenceServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ReferenceWorldServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, WorldInteractionServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, HostEventServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ScriptEventServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ScriptObjectServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, RefuseServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, LiveStartupAndRelationNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, FilterFormList(FormListAndSceneServiceNativeAdapters.Adopted));
        RegisterGeneratedNatives(host, services, ScriptHostLatentNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ScriptHostLatentNativeAdapters.UnresolvedAdopted);
        RegisterGeneratedNatives(host, services, ActorFactsServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ActorCombatServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, SpellCastNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ActorSpellNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ActorLifeServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ActorValueServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, InventoryServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, EquipmentServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, ReferencePositionNatives);
        RegisterGeneratedNatives(host, services, DialogueServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, WorkshopServiceNativeAdapters.Adopted);
        RegisterGeneratedNatives(host, services, QuestLaneServiceNativeAdapters.Adopted);
        host.TryRegisterGeneratedNative(StoryEventWaitNatives.WaitFamily.Native, services, NativeTargetKind.EngineObject);
    }

    private static void EnableServiceAdoptions(RadicleScriptHost host, IEngineServices services)
    {
        CoreServiceAdoption.Enable(host, services);
        WorldServiceAdoption.Enable(host, services);
        UiAudioServiceAdoption.Enable(host, services);
        ReferenceServiceAdoption.Enable(host, services);
        ReferenceWorldServiceAdoption.Enable(host, services);
        WorldInteractionServiceAdoption.Enable(host, services);
        ScriptObjectServiceAdoption.Enable(host, services);
        QuestSceneAdoption.Enable(host, services);
        AliasServiceAdoption.Enable(host, services);
        HostEventServiceAdoption.Enable(host, services);
        DialogueServiceAdoption.Enable(host, services);
        WorkshopServiceAdoption.Enable(host, services);
        ScriptEventServiceAdoption.Enable(host, services);
        ActorFactsServiceAdoption.Enable(host, services);
        RefuseServiceAdoption.Enable(host, services);
        LiveStartupAndRelationAdoption.Enable(host, services);
        FormListAndSceneServiceAdoption.Enable(host, services);
        ScriptHostLatentAdoption.Enable(host, services);
    }

    private static void RegisterGeneratedNatives(RadicleScriptHost host, IEngineServices services, IEnumerable<NativeId> natives)
    {
        foreach (var native in natives)
            host.TryRegisterGeneratedNative(native, services, TargetKindOf(native));
    }

    private static NativeTargetKind TargetKindOf(NativeId native)
    {
        if (native.Script is "ScriptObject")
            return NativeTargetKind.ScriptInstance;
        if (native.Script is "Game" or "Utility" or "Debug" or "Weather"
            || (native.Script == "Sound" && native.Function is "StopInstance" or "SetInstanceVolume")
            || StaticNatives.Contains(native))
            return NativeTargetKind.Static;
        return NativeTargetKind.EngineObject;
    }
}
