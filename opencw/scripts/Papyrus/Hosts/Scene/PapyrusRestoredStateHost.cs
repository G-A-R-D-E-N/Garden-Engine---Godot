using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusRestoredStateHost
{
    internal static void RestoreGameTimers(IReadOnlyList<SavedTimer> saved, GameSession session, ScriptTimers gameTimers)
    {
        var dropped = GameTimersSave.Restore(saved, session.Host.Instances, gameTimers);
        GD.Print($"[Save] game timers: {saved.Count} saved, {dropped} dropped (script not live)");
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

    internal static RestoredStateSnapshot CaptureRestoredState(
        SceneStateSnapshot scenes,
        ScriptTimers timers,
        ScriptTimers gameTimers,
        EventRegistrations registrations,
        CustomEventRegistry customEvents) =>
        RestoredStateOperations.CaptureScriptEvents(timers, gameTimers, registrations, customEvents) with { Scenes = scenes };

    internal static void RestoreRestoredState(
        RestoredStateSnapshot snapshot,
        GameSession? session,
        ScriptTimers timers,
        ScriptTimers gameTimers,
        EventRegistrations registrations,
        CustomEventRegistry customEvents,
        ReferenceAnimations animationPlayback,
        AttackTiming attackTiming,
        Action clearBeforeRestore,
        Action<SceneStateSnapshot> restoreScenes)
    {
        clearBeforeRestore();
        if (session is not null)
            RestoredStateOperations.UndoActorsStageClear(snapshot, session.Host.Instances, timers, gameTimers, registrations, customEvents, animationPlayback, attackTiming);
        restoreScenes(snapshot.Scenes);
    }
}
