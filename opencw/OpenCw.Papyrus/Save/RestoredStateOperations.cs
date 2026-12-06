using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class RestoredStateOperations
{
    public static RestoredStateSnapshot CaptureScriptEvents(ScriptTimers timers, ScriptTimers gameTimers, EventRegistrations registrations, CustomEventRegistry customEvents) =>
        new(timers.Scheduled, gameTimers.Scheduled, registrations.All, customEvents.Receivers, SceneStateSnapshot.Empty);

    public static void RestoreScriptEvents(RestoredStateSnapshot snapshot, IReadOnlyList<ScriptInstance> live, ScriptTimers timers, ScriptTimers gameTimers, EventRegistrations registrations, CustomEventRegistry customEvents)
    {
        timers.Clear();
        gameTimers.Clear();
        registrations.Clear();
        customEvents.ForgetAll();
        foreach (var timer in snapshot.Timers)
            if (live.Contains(timer.Instance) && !timer.Instance.Detached) timers.Start(timer.Instance, timer.Remaining, timer.Id);
        foreach (var timer in snapshot.GameTimers)
            if (live.Contains(timer.Instance) && !timer.Instance.Detached) gameTimers.Start(timer.Instance, timer.Remaining, timer.Id);
        foreach (var registration in snapshot.Registrations)
            if (live.Contains(registration.Receiver) && !registration.Receiver.Detached) registrations.Add(registration.Receiver, registration.Kind, registration.Filter);
        foreach (var receiver in snapshot.Receivers)
            if (live.Contains(receiver.Receiver) && !receiver.Receiver.Detached) customEvents.Register(receiver.Receiver, receiver.Sender, receiver.Event);
    }

    public static void UndoActorsStageClear(RestoredStateSnapshot snapshot, IReadOnlyList<ScriptInstance> live, ScriptTimers timers, ScriptTimers gameTimers, EventRegistrations registrations, CustomEventRegistry customEvents, ReferenceAnimations animations, AttackTiming attackTiming)
    {
        ScriptEventTables.Clear(timers, gameTimers, animations, attackTiming, registrations, customEvents);
        RestoreScriptEvents(snapshot, live, timers, gameTimers, registrations, customEvents);
    }
}
