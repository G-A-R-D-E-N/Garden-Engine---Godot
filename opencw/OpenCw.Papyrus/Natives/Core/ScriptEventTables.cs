using OpenCommonwealth.Services.Papyrus.Events;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ScriptEventTables
{
    public static void Clear(ScriptTimers timers, ScriptTimers gameTimers, ReferenceAnimations animations, AttackTiming attackTiming, EventRegistrations registrations, CustomEventRegistry customEvents)
    {
        timers.Clear();
        gameTimers.Clear();
        animations.Clear();
        attackTiming.Clear();
        registrations.Clear();
        customEvents.Clear();
    }
}
