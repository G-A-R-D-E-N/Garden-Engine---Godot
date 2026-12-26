using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ScriptObjectServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ScriptObject", "StartTimer"),
        new("ScriptObject", "CancelTimer"),
        new("ScriptObject", "StartTimerGameTime"),
        new("ScriptObject", "CancelTimerGameTime"),
        new("ScriptObject", "RegisterForSingleUpdate"),
        new("ScriptObject", "UnregisterForSingleUpdate"),
        new("ScriptObject", "RegisterForSingleUpdateGameTime"),
        new("ScriptObject", "UnregisterForSingleUpdateGameTime"),
        new("ScriptObject", "RegisterForPlayerSleep"),
        new("ScriptObject", "UnregisterForPlayerSleep"),
        new("ScriptObject", "RegisterForPlayerWait"),
        new("ScriptObject", "UnregisterForPlayerWait"),
        new("ScriptObject", "RegisterForPlayerTeleport"),
        new("ScriptObject", "UnregisterForPlayerTeleport"),
        new("ScriptObject", "RegisterForTrackedStatsEvent"),
        new("ScriptObject", "UnregisterForTrackedStatsEvent"),
        new("ScriptObject", "RegisterForTutorialEvent"),
        new("ScriptObject", "UnregisterForTutorialEvent"),
        new("ScriptObject", "RemoveAllInventoryEventFilters"),
        new("ScriptObject", "RegisterForMenuOpenCloseEvent"),
        new("ScriptObject", "UnregisterForMenuOpenCloseEvent"),
        new("ScriptObject", "RegisterForLooksMenuEvent"),
        new("ScriptObject", "UnregisterForLooksMenuEvent"),
        new("ScriptObject", "CallFunctionNoWait"),
        new("ScriptObject", "IsBoundGameObjectAvailable"),
        new("ActiveMagicEffect", "GetTargetActor"),
        new("ActiveMagicEffect", "GetCasterActor"),
    };

    [PapyrusNative("ScriptObject", "CallFunctionNoWait")]
    public static void CallFunctionNoWait(PapyrusNativeContext context, IScriptHostStateService state, string asFuncName, EngineValue aParams)
    {
        if (!state.QueueScriptCall(Script(context), asFuncName, aParams))
            throw new InvalidOperationException($"CallFunctionNoWait {asFuncName} was refused: {CustomEventRegistry.Capacity} calls are already queued");
    }

    [PapyrusNative("ScriptObject", "IsBoundGameObjectAvailable")]
    public static bool IsBoundGameObjectAvailable(PapyrusNativeContext context, IScriptHostStateService state) =>
        Script(context) is ScriptInstance { Detached: false };

    [PapyrusNative("ActiveMagicEffect", "GetTargetActor")]
    public static EngineRefHandle GetTargetActor(PapyrusNativeContext context, IScriptHostStateService state) =>
        Actor(state.ActiveEffectTarget(Script(context)));

    [PapyrusNative("ActiveMagicEffect", "GetCasterActor")]
    public static EngineRefHandle GetCasterActor(PapyrusNativeContext context, IScriptHostStateService state) =>
        Actor(state.ActiveEffectCaster(Script(context)));

    private static EngineRefHandle Actor(string? key) =>
        key is null ? EngineRefHandle.Empty : NativeReferenceKeys.Handle(new EngineObjectReference(key) { ScriptType = "Actor" });

    [PapyrusNative("ScriptObject", "StartTimer")]
    public static void StartTimer(PapyrusNativeContext context, IScriptHostStateService state, double afInterval, int aiTimerID = 0) =>
        Start(context, state, afInterval, aiTimerID, false);

    [PapyrusNative("ScriptObject", "StartTimerGameTime")]
    public static void StartTimerGameTime(PapyrusNativeContext context, IScriptHostStateService state, double afInterval, int aiTimerID = 0) =>
        Start(context, state, double.IsFinite(afInterval) ? Math.Max(Events.ScriptTimers.MinGameTimeHours, afInterval) : afInterval, aiTimerID, true);

    [PapyrusNative("ScriptObject", "CancelTimer")]
    public static void CancelTimer(PapyrusNativeContext context, IScriptHostStateService state, int aiTimerID = 0) =>
        state.CancelTimer(Script(context), aiTimerID, false);

    [PapyrusNative("ScriptObject", "CancelTimerGameTime")]
    public static void CancelTimerGameTime(PapyrusNativeContext context, IScriptHostStateService state, int aiTimerID = 0) =>
        state.CancelTimer(Script(context), aiTimerID, true);

    [PapyrusNative("ScriptObject", "RegisterForSingleUpdate")]
    public static void RegisterForSingleUpdate(PapyrusNativeContext context, IScriptHostStateService state, double afInterval) =>
        RegisterUpdate(context, state, afInterval, false);

    [PapyrusNative("ScriptObject", "UnregisterForSingleUpdate")]
    public static void UnregisterForSingleUpdate(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.UnregisterSingleUpdate(Script(context), false);

    [PapyrusNative("ScriptObject", "RegisterForSingleUpdateGameTime")]
    public static void RegisterForSingleUpdateGameTime(PapyrusNativeContext context, IScriptHostStateService state, double afInterval) =>
        RegisterUpdate(context, state, afInterval, true);

    [PapyrusNative("ScriptObject", "UnregisterForSingleUpdateGameTime")]
    public static void UnregisterForSingleUpdateGameTime(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.UnregisterSingleUpdate(Script(context), true);

    [PapyrusNative("ScriptObject", "RegisterForPlayerSleep")]
    public static void RegisterForPlayerSleep(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.AddEventRegistration(Script(context), "PlayerSleep", "");

    [PapyrusNative("ScriptObject", "UnregisterForPlayerSleep")]
    public static void UnregisterForPlayerSleep(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.RemoveEventRegistration(Script(context), "PlayerSleep", "");

    [PapyrusNative("ScriptObject", "RegisterForPlayerWait")]
    public static void RegisterForPlayerWait(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.AddEventRegistration(Script(context), "PlayerWait", "");

    [PapyrusNative("ScriptObject", "UnregisterForPlayerWait")]
    public static void UnregisterForPlayerWait(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.RemoveEventRegistration(Script(context), "PlayerWait", "");

    [PapyrusNative("ScriptObject", "RegisterForPlayerTeleport")]
    public static void RegisterForPlayerTeleport(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.AddEventRegistration(Script(context), "PlayerTeleport", "");

    [PapyrusNative("ScriptObject", "UnregisterForPlayerTeleport")]
    public static void UnregisterForPlayerTeleport(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.RemoveEventRegistration(Script(context), "PlayerTeleport", "");

    [PapyrusNative("ScriptObject", "RegisterForTrackedStatsEvent")]
    public static void RegisterForTrackedStatsEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue asStat, EngineValue aiThreshold) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.TrackedStatsKind, Describe(asStat) + "|" + Describe(aiThreshold));

    [PapyrusNative("ScriptObject", "UnregisterForTrackedStatsEvent")]
    public static void UnregisterForTrackedStatsEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue asStat) =>
        RemoveNamed(context, state, ScriptEventNativeAdapters.TrackedStatsKind, asStat);

    [PapyrusNative("ScriptObject", "RegisterForTutorialEvent")]
    public static void RegisterForTutorialEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue asEventName) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.TutorialKind, Describe(asEventName));

    [PapyrusNative("ScriptObject", "UnregisterForTutorialEvent")]
    public static void UnregisterForTutorialEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue asEventName) =>
        RemoveNamed(context, state, ScriptEventNativeAdapters.TutorialKind, asEventName);

    [PapyrusNative("ScriptObject", "RemoveAllInventoryEventFilters")]
    public static void RemoveAllInventoryEventFilters(PapyrusNativeContext context, IScriptHostStateService state)
    {
        var script = Script(context);
        foreach (var filter in state.EventRegistrationFilters(script, ScriptEventNativeAdapters.InventoryFilterKind))
            state.RemoveEventRegistration(script, ScriptEventNativeAdapters.InventoryFilterKind, filter);
    }

    [PapyrusNative("ScriptObject", "RegisterForMenuOpenCloseEvent")]
    public static void RegisterForMenuOpenCloseEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue asMenuName) =>
        state.AddEventRegistration(Script(context), LooksMenuConstants.EventKind, MenuName(asMenuName));

    [PapyrusNative("ScriptObject", "UnregisterForMenuOpenCloseEvent")]
    public static void UnregisterForMenuOpenCloseEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue asMenuName) =>
        state.RemoveEventRegistration(Script(context), LooksMenuConstants.EventKind, MenuName(asMenuName));

    [PapyrusNative("ScriptObject", "RegisterForLooksMenuEvent")]
    public static void RegisterForLooksMenuEvent(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.AddEventRegistration(Script(context), LooksMenuConstants.LooksMenuEventKind, LooksMenuConstants.MenuName);

    [PapyrusNative("ScriptObject", "UnregisterForLooksMenuEvent")]
    public static void UnregisterForLooksMenuEvent(PapyrusNativeContext context, IScriptHostStateService state) =>
        state.RemoveEventRegistration(Script(context), LooksMenuConstants.LooksMenuEventKind, LooksMenuConstants.MenuName);

    private static object Script(PapyrusNativeContext context) =>
        context.ScriptInstanceContext ?? throw new InvalidOperationException("the receiver is not an attached script");

    private static void RegisterUpdate(PapyrusNativeContext context, IScriptHostStateService state, double interval, bool gameTime)
    {
        if (!double.IsFinite(interval))
            throw new InvalidOperationException("the single-update interval is not finite");
        if (!state.RegisterSingleUpdate(Script(context), interval, gameTime))
            throw new InvalidOperationException("the single-update registration was refused");
    }

    private static void Start(PapyrusNativeContext context, IScriptHostStateService state, double interval, int timerId, bool gameTime)
    {
        if (!state.StartTimer(Script(context), interval, timerId, gameTime))
            throw new InvalidOperationException("the timer interval is not finite or the timer table is full");
    }

    private static void RemoveNamed(PapyrusNativeContext context, IScriptHostStateService state, string kind, EngineValue value)
    {
        var script = Script(context);
        var name = Describe(value);
        foreach (var filter in state.EventRegistrationFilters(script, kind))
        {
            var split = filter.LastIndexOf('|');
            if (filter.Equals(name, StringComparison.OrdinalIgnoreCase) || (split >= 0 && filter.AsSpan(0, split).Equals(name, StringComparison.OrdinalIgnoreCase)))
                state.RemoveEventRegistration(script, kind, filter);
        }
    }

    private static string MenuName(EngineValue value)
    {
        if (value.Kind is not (EngineValueKind.String or EngineValueKind.None))
            throw new InvalidOperationException("RegisterForMenuOpenCloseEvent takes one menu name");
        var menu = value.Text ?? string.Empty;
        if (string.Equals(menu, LooksMenuConstants.MenuName, StringComparison.OrdinalIgnoreCase)) return LooksMenuConstants.MenuName;
        if (string.Equals(menu, LooksMenuConstants.SpecialMenuName, StringComparison.OrdinalIgnoreCase)) return LooksMenuConstants.SpecialMenuName;
        return menu;
    }

    private static string Describe(EngineValue value) => value.Kind switch
    {
        EngineValueKind.None => "none",
        EngineValueKind.Int => value.Integer.ToString(CultureInfo.InvariantCulture),
        EngineValueKind.Float => value.Real.ToString("R", CultureInfo.InvariantCulture),
        EngineValueKind.Bool => value.Flag ? "true" : "false",
        EngineValueKind.String => value.Text ?? "",
        _ => "?",
    };
}
