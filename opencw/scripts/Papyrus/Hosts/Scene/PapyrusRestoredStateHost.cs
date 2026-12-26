using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed record PapyrusRestoredStateArgs(
    GameSession? Session,
    RestoredStateTables Tables,
    Action ClearBeforeRestore,
    Action<SceneStateSnapshot> RestoreScenes);

internal static class PapyrusRestoredStateHost
{
    internal static IReadOnlyDictionary<string, byte[]> SceneStateSections(
        SceneRuntime? scenes,
        SceneResumeQueue sceneResumes,
        IEnumerable<SceneRunState> parkedScenes,
        SceneWorld? sceneHost) =>
        SceneStateSave.Sections((scenes?.Capture() ?? []).Concat(sceneResumes.States).Concat(parkedScenes), sceneHost?.Aliases);

    internal static SceneStateSnapshot CaptureSceneSnapshot(
        SceneRuntime? scenes,
        SceneResumeQueue sceneResumes,
        IEnumerable<SceneRunState> parkedScenes,
        SceneWorld? sceneHost)
    {
        var runs = (scenes?.Capture() ?? []).Concat(sceneResumes.States).Concat(parkedScenes).DistinctBy(run => run.Scene).ToArray();
        return new SceneStateSnapshot(runs, sceneHost?.Aliases.Capture() ?? Array.Empty<ForcedAlias>(), sceneHost?.Aliases.CaptureCollections(), sceneHost?.Aliases.Grants.Capture(),
            sceneHost?.Aliases.Grants.TextData.Capture());
    }

    internal static void RestoreSceneState(
        SceneStateSnapshot snapshot,
        SceneRuntime? scenes,
        SceneWorld? sceneHost,
        SceneResumeQueue sceneResumes)
    {
        SceneStateSave.Restore(snapshot, scenes, sceneHost?.Aliases, sceneResumes);
        sceneHost?.ReplayAliasCreates();
    }

    internal static void RestoreGameTimers(IReadOnlyList<SavedTimer> saved, GameSession session, ScriptTimers gameTimers)
    {
        var dropped = GameTimersSave.Restore(saved, session.Host.Instances, gameTimers);
        GD.Print($"[Save] game timers: {saved.Count} saved, {dropped} dropped (script not live)");
    }

    internal static void RestoreVmEvents(PapyrusVmSnapshot snapshot, GameSession session, ReferenceAnimations animations, ScriptUpdateQueue updates)
    {
        var dropped = PapyrusVmSave.Restore(snapshot, session.Host.Instances, animations, updates);
        GD.Print($"[Save] papyrus vm: {snapshot.Animations.Count} animation registration(s), {snapshot.Updates.Count} single update(s) saved, {dropped} dropped (script not live)");
    }

    internal static void RestoreScriptEvents(
        ScriptEventsSnapshot snapshot,
        GameSession session,
        ScriptTimers timers,
        EventRegistrations registrations,
        CustomEventRegistry customEvents)
    {
        var dropped = ScriptEventsSave.Restore(snapshot, session.Host.Instances, timers, registrations, customEvents);
        GD.Print($"[Save] script events: {snapshot.Timers.Count} timer(s), {snapshot.Registrations.Count} registration(s), {snapshot.Receivers.Count} custom-event receiver(s) saved, {dropped} dropped (script not live)");
    }

    internal static RestoredStateSnapshot CaptureRestoredState(SceneStateSnapshot scenes, RestoredStateTables tables) =>
        RestoredStateOperations.CaptureScriptEvents(tables, tables.Animations, tables.Updates!) with { Scenes = scenes };

    internal static RestoredStateSnapshot CaptureRestoredState(SceneStateSnapshot scenes, RestoredStateTables tables, ReferenceAnimations animations, ScriptUpdateQueue updates) =>
        RestoredStateOperations.CaptureScriptEvents(tables, animations, updates) with { Scenes = scenes };

    internal static void RestoreRestoredState(RestoredStateSnapshot snapshot, PapyrusRestoredStateArgs args)
    {
        args.ClearBeforeRestore();
        if (args.Session is not null)
            RestoredStateOperations.UndoActorsStageClear(new UndoActorsStageClearContext(snapshot, args.Session.Host.Instances, args.Tables));
        args.RestoreScenes(snapshot.Scenes);
    }
}
