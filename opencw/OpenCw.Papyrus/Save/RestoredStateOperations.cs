using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Save;

public sealed record RestoredStateTables
{
    public RestoredStateTables(
        ScriptTimers timers,
        ScriptTimers gameTimers,
        EventRegistrations registrations,
        CustomEventRegistry customEvents,
        ReferenceAnimations animations,
        AttackTiming attackTiming)
    {
        Timers = timers;
        GameTimers = gameTimers;
        Registrations = registrations;
        CustomEvents = customEvents;
        Animations = animations;
        AttackTiming = attackTiming;
    }

    public ScriptTimers Timers { get; }
    public ScriptTimers GameTimers { get; }
    public EventRegistrations Registrations { get; }
    public CustomEventRegistry CustomEvents { get; }
    public ReferenceAnimations Animations { get; }
    public AttackTiming AttackTiming { get; }
    public ScriptUpdateQueue? Updates { get; init; }
}

public sealed record UndoActorsStageClearContext(
    RestoredStateSnapshot Snapshot,
    IReadOnlyList<ScriptInstance> Live,
    RestoredStateTables Tables);

public static class RestoredStateOperations
{
    public static RestoredStateSnapshot CaptureScriptEvents(RestoredStateTables tables) =>
        new(tables.Timers.Scheduled, tables.GameTimers.Scheduled, tables.Registrations.All, tables.CustomEvents.Receivers, SceneStateSnapshot.Empty);

    public static RestoredStateSnapshot CaptureScriptEvents(RestoredStateTables tables, ReferenceAnimations animations, ScriptUpdateQueue updates) =>
        CaptureScriptEvents(tables) with
        {
            Animations = animations.AnimationRegistrations.ToArray(),
            Updates = updates.Scheduled.Select(entry => (entry.Instance, entry.Remaining)).ToArray(),
            GameTimeUpdates = updates.ScheduledGameTime.Select(entry => (entry.Instance, entry.Remaining)).ToArray(),
        };

    public static RestoredStateSnapshot CaptureScriptEvents(ScriptTimers timers, ScriptTimers gameTimers, EventRegistrations registrations, CustomEventRegistry customEvents) =>
        CaptureScriptEvents(new RestoredStateTables(timers, gameTimers, registrations, customEvents, null!, null!));

    public static RestoredStateSnapshot CaptureScriptEvents(ScriptTimers timers, ScriptTimers gameTimers, EventRegistrations registrations, CustomEventRegistry customEvents, ReferenceAnimations animations, ScriptUpdateQueue updates) =>
        CaptureScriptEvents(new RestoredStateTables(timers, gameTimers, registrations, customEvents, animations, null!) { Updates = updates }, animations, updates);

    public static int RestoreVmEvents(RestoredStateSnapshot snapshot, IReadOnlyList<ScriptInstance> live, ReferenceAnimations animations, ScriptUpdateQueue updates) =>
        PapyrusVmSave.Restore(snapshot.ToVmSnapshot(), live, animations, updates);

    public static void RestoreScriptEvents(RestoredStateSnapshot snapshot, IReadOnlyList<ScriptInstance> live, ScriptTimers timers, ScriptTimers gameTimers, EventRegistrations registrations, CustomEventRegistry customEvents)
    {
        timers.Clear();
        gameTimers.Clear();
        registrations.Clear();
        customEvents.ForgetAll();
        foreach (var timer in snapshot.Timers)
            if (live.Contains(timer.Instance) && !timer.Instance.Detached) timers.Restore(timer.Instance, timer.Remaining, timer.Id);
        foreach (var timer in snapshot.GameTimers)
            if (live.Contains(timer.Instance) && !timer.Instance.Detached) gameTimers.Restore(timer.Instance, timer.Remaining, timer.Id);
        foreach (var registration in snapshot.Registrations)
            if (live.Contains(registration.Receiver) && !registration.Receiver.Detached) registrations.Add(registration.Receiver, registration.Kind, registration.Filter);
        foreach (var receiver in snapshot.Receivers)
            if (live.Contains(receiver.Receiver) && !receiver.Receiver.Detached) customEvents.Register(receiver.Receiver, receiver.Sender, receiver.Event);
    }

    public static void UndoActorsStageClear(UndoActorsStageClearContext context)
    {
        ScriptEventTables.Clear(context.Tables.Timers, context.Tables.GameTimers, context.Tables.Animations, context.Tables.AttackTiming, context.Tables.Registrations, context.Tables.CustomEvents);
        context.Tables.Updates?.Clear();
        RestoreScriptEvents(context.Snapshot, context.Live, context.Tables.Timers, context.Tables.GameTimers, context.Tables.Registrations, context.Tables.CustomEvents);
        if (context.Snapshot.Animations is not null || context.Snapshot.Updates is not null || context.Snapshot.GameTimeUpdates is not null)
            RestoreVmEvents(context.Snapshot, context.Live, context.Tables.Animations, context.Tables.Updates ?? new ScriptUpdateQueue());
    }
}
