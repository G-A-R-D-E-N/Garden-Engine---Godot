using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Ui.Character;

namespace OpenCommonwealth;

internal static class PapyrusWorldNativeHosts
{
    internal static void InitializeFormLists(GameSession session)
    {
        if (GameLoader.ActiveRecords is { } records && LoadSession.IsCurrent(records.Environment))
        {
            var source = new RadicleLeveledFormSource(
                RecordEnvironmentAdapter.Of(records.Environment),
                key => GlobalVariables.Current.Get(key));
            session.FormLists ??= new FormListRuntime(source);
            session.LeveledLists ??= new LeveledListRuntime(source, new EncounterZoneRuntime(source));
            LeveledSpawnHost.DeterminePending(session.LeveledLists);
        }
    }

    internal static WorldNativeHost CreateWorldHost(PapyrusWorldHostDependencies deps, PapyrusFormLookupPort formLookup) =>
        new(
            hours =>
            {
                var clock = EnvironmentController.Active?.Clock ?? throw new InvalidOperationException("Game.PassTime needs the live game clock");
                deps.References.MarkGameClock(clock.TotalHours);
                clock.PassHours(hours);
            },
            () => EnvironmentController.Active?.Clock is { } clock ? clock.DaysPassed : null,
            PapyrusBinderLog.Print,
            key => GlobalVariables.Current.Get(key) ?? formLookup.GlobalValue(key),
            (key, value) => GlobalVariables.Current.Set(key, value),
            new PapyrusStartupHost(deps),
            PapyrusRecordBinder.CreateObjectStateCallbacks(deps.DoorLocks),
            deps.Keywords,
            formLookup.Keywords,
            deps.LocRefOverlay,
            deps.References.IsWithinBuildableArea,
            PapyrusRecordBinder.LoadedPlayerRefKey,
            formLookup.Resolve,
            deps.QueueStoryEvent,
            RadicleFormLookup.GoldValue,
            RadicleFormLookup.GameSettingFloat);

    internal static IChargenNativeHost CreateChargenHost(PapyrusWorldHostDependencies deps, PapyrusFormLookupPort formLookup) =>
        new PapyrusChargenHost(deps, formLookup);
}
