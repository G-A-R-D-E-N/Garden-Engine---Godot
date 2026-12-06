using System;
using System.Collections.Generic;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal readonly record struct PapyrusWorldBindContext(
    GameSession Session,
    CustomEventRegistry CustomEvents,
    EventRegistrations Registrations,
    ScriptedDoorLocks DoorLocks,
    ActorValueOverlay ActorValueOverlay,
    ActiveMagicEffects ActiveMagicEffects,
    KeywordOverlay Keywords,
    ActorRuntimeOverlay ActorRuntimeOverlay,
    LocationRefTypeOverlay LocationRefTypes,
    IStartupNativeHost StartupHost,
    PapyrusFormLookupPort FormLookup,
    Action<double> MarkGameClock,
    Action<string, IReadOnlyList<PapyrusValue>> QueueScriptStoryEvent,
    Func<string, (double X, double Y, double Z)?> ReferencePosition,
    Func<string, bool> ReevaluatePackage,
    Func<string, IReadOnlyList<EngineObjectReference>> CombatTargetsOf,
    Func<string, string, bool> IsWithinBuildableArea);

internal readonly record struct PapyrusWorldBindResult(
    AdapterReport Position,
    AdapterReport ActorValue,
    AdapterReport[] Reports);

internal static class PapyrusWorldNativeBinder
{
    internal static PapyrusWorldBindResult BindCoreAndWorld(PapyrusWorldBindContext context)
    {
        var session = context.Session;
        var world = session.WorldHost = new WorldNativeHost(
            hours =>
            {
                var clock = EnvironmentController.Active?.Clock ?? throw new InvalidOperationException("Game.PassTime needs the live game clock");
                context.MarkGameClock(clock.TotalHours);
                clock.PassHours(hours);
            },
            () => EnvironmentController.Active?.Clock is { } clock ? clock.TotalHours / 24.0 : null,
            PapyrusBinderLog.Print,
            key => GlobalVariables.Current.Get(key) ?? context.FormLookup.GlobalValue(key),
            (key, value) => GlobalVariables.Current.Set(key, value),
            context.StartupHost,
            PapyrusRecordBinder.CreateObjectStateCallbacks(context.DoorLocks),
            context.Keywords,
            context.FormLookup.Keywords,
            context.LocationRefTypes,
            context.IsWithinBuildableArea,
            PapyrusRecordBinder.PlayerRefKey,
            context.FormLookup.Resolve,
            context.QueueScriptStoryEvent);
        GameTimeNativeAdapters.BindPassTime(session.Host, session.Gate, world.PassTime);
        var core = new CoreNativeAdapters(
            session.Host,
            session.Gate,
            Random.Shared.NextDouble,
            world.GameDays,
            world.PlayerRef!,
            world.Log).Bind();
        var form = new FormLookupNativeAdapters(
            session.Host,
            session.Gate,
            world.ResolveForm!,
            world.GlobalValue,
            world.SetGlobalValue).Bind();
        var customEvent = new CustomEventNativeAdapters(session.Host, session.Gate, context.CustomEvents).Bind();
        var registration = new EventRegistrationNativeAdapters(session.Host, session.Gate, context.Registrations).Bind();
        if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment))
        {
            var source = new RadicleLeveledFormSource(records.Environment);
            session.FormLists ??= new FormListRuntime(source);
            var zones = new EncounterZoneRuntime(source);
            new FormListNativeAdapters(
                session.Host,
                session.Gate,
                session.FormLists,
                new LeveledListRuntime(source, zones),
                PapyrusBinderLog.Print,
                key => PapyrusRecordBinder.FormType(key, context.FormLookup.Resolve)).Bind(includeLeveled: false);
        }
        var startup = new StartupNativeAdapters(session.Host, session.Gate, world.Startup).Bind(presentationOwnsImageSpace: true);
        var scriptEvent = new ScriptEventNativeAdapters(session.Host, session.Gate, context.Registrations).Bind();
        var objectState = new ObjectStateNativeAdapters(session.Host, session.Gate, world.ObjectState, world.Log).Bind();
        var actorValue = new ActorValueNativeAdapters(session.Host, session.Gate, context.ActorValueOverlay, RadicleActorValueBase.Read, PapyrusBinderLog.Print, context.ActiveMagicEffects).Bind();
        var keyword = new KeywordNativeAdapters(
            session.Host,
            session.Gate,
            world.Keywords,
            world.RecordKeywords,
            key => session.FormLists?.Members(key) ?? Array.Empty<string>(),
            context.QueueScriptStoryEvent).Bind();
        var position = new ReferencePositionNativeAdapters(session.Host, session.Gate, context.ReferencePosition).Bind();
        var packageNatives = new ActorPackageNativeAdapters(session.Host, session.Gate, context.ReevaluatePackage, PapyrusBinderLog.Print).Bind();
        var actorRuntime = new ActorRuntimeNativeAdapters(session.Host, session.Gate, context.ActorRuntimeOverlay, context.CombatTargetsOf, PapyrusBinderLog.Print).Bind();
        var locationWorkshop = new ReferenceLocationAndWorkshopNativeAdapters(session.Host, session.Gate, world.LocationRefTypes, world.IsWithinBuildableArea, world.Log).Bind();

        return new PapyrusWorldBindResult(
            position,
            actorValue,
            [core, form, customEvent, registration, actorValue, keyword, position, packageNatives, actorRuntime, locationWorkshop, startup, scriptEvent, objectState]);
    }
}
