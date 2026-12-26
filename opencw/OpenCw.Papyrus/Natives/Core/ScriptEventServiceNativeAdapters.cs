using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ScriptEventServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ScriptObject", "RegisterForRemoteEvent"),
        new("ScriptObject", "UnregisterForRemoteEvent"),
        new("ScriptObject", "RegisterForHitEvent"),
        new("ScriptObject", "UnregisterForHitEvent"),
        new("ScriptObject", "UnregisterForAllHitEvents"),
        new("ScriptObject", "RegisterForMagicEffectApplyEvent"),
        new("ScriptObject", "UnregisterForMagicEffectApplyEvent"),
        new("ScriptObject", "RegisterForRadiationDamageEvent"),
        new("ScriptObject", "UnregisterForRadiationDamageEvent"),
        new("ScriptObject", "RegisterForDistanceLessThanEvent"),
        new("ScriptObject", "RegisterForDistanceGreaterThanEvent"),
        new("ScriptObject", "UnregisterForDistanceEvents"),
        new("ScriptObject", "RegisterForDetectionLOSGain"),
        new("ScriptObject", "RegisterForDetectionLOSLost"),
        new("ScriptObject", "RegisterForDirectLOSGain"),
        new("ScriptObject", "RegisterForDirectLOSLost"),
        new("ScriptObject", "UnregisterForLOS"),
        new("ScriptObject", "AddInventoryEventFilter"),
        new("ScriptObject", "RemoveInventoryEventFilter"),
        new("ScriptObject", "UnregisterForAllEvents"),
        new("ScriptObject", "UnregisterForAllRemoteEvents"),
        new("ScriptObject", "UnregisterForAllCustomEvents"),
        new("ScriptObject", "UnregisterForAllMagicEffectApplyEvents"),
        new("ScriptObject", "UnregisterForAllRadiationDamageEvents"),
        new("ScriptObject", "UnregisterForAllMenuOpenCloseEvents"),
        new("ScriptObject", "UnregisterForAllTrackedStatsEvents"),
    };

    private const string RemoteKind = "RemoteEvent";
    private const string HitKind = "HitEvent";
    private const string MagicEffectApplyKind = PlayerSessionEvents.MagicEffectApplyKind;
    private const string RadiationDamageKind = PlayerSessionEvents.RadiationDamageKind;

    private static readonly string[] RegistrationKinds =
    [
        RemoteKind, HitKind, MagicEffectApplyKind, RadiationDamageKind, ScriptEventNativeAdapters.DistanceLessKind,
        ScriptEventNativeAdapters.DistanceGreaterKind, ScriptEventNativeAdapters.SightGainKind, ScriptEventNativeAdapters.SightLostKind,
        ScriptEventNativeAdapters.TrackedStatsKind, ScriptEventNativeAdapters.TutorialKind, "PlayerSleep", "PlayerWait", "PlayerTeleport",
        LooksMenuConstants.EventKind, LooksMenuConstants.LooksMenuEventKind,
    ];

    [PapyrusNative("ScriptObject", "RegisterForRemoteEvent")]
    public static bool RegisterForRemoteEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (context.ScriptInstanceContext is not { } receiver) return false;
        if (receiver is ScriptInstance instance && instance.Detached) return false;
        if (arguments.Count < 2 || !IsValidRemoteSender(arguments[0])) return false;
        if (arguments[1].Kind != EngineValueKind.String || string.IsNullOrWhiteSpace(arguments[1].Text)) return false;
        state.AddEventRegistration(receiver, RemoteKind, Filter(arguments, null));
        return true;
    }

    private static bool IsValidRemoteSender(EngineValue sender) =>
        sender.Kind == EngineValueKind.Reference
        && !string.IsNullOrWhiteSpace(sender.Reference.Identity ?? sender.Reference.RefKey);

    [PapyrusNative("ScriptObject", "UnregisterForRemoteEvent")]
    public static void UnregisterForRemoteEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (context.ScriptInstanceContext is not { } receiver || arguments.Count < 2 || !IsValidRemoteSender(arguments[0])) return;
        state.RemoveEventRegistration(receiver, RemoteKind, Filter(arguments, null));
    }

    [PapyrusNative("ScriptObject", "RegisterForHitEvent")]
    public static void RegisterForHitEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), HitKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForHitEvent")]
    public static void UnregisterForHitEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.RemoveEventRegistration(Script(context), HitKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForAllHitEvents")]
    public static void UnregisterForAllHitEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        RemoveAll(state, Script(context), HitKind, Target(arguments));

    [PapyrusNative("ScriptObject", "UnregisterForAllMagicEffectApplyEvents")]
    public static void UnregisterForAllMagicEffectApplyEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        RemoveAll(state, Script(context), MagicEffectApplyKind, Target(arguments));

    [PapyrusNative("ScriptObject", "UnregisterForAllRadiationDamageEvents")]
    public static void UnregisterForAllRadiationDamageEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        RemoveAll(state, Script(context), RadiationDamageKind, null);

    [PapyrusNative("ScriptObject", "UnregisterForAllRemoteEvents")]
    public static void UnregisterForAllRemoteEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        RemoveAll(state, Script(context), RemoteKind, null);

    [PapyrusNative("ScriptObject", "UnregisterForAllMenuOpenCloseEvents")]
    public static void UnregisterForAllMenuOpenCloseEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        RemoveAll(state, Script(context), LooksMenuConstants.EventKind, null);

    [PapyrusNative("ScriptObject", "UnregisterForAllTrackedStatsEvents")]
    public static void UnregisterForAllTrackedStatsEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        RemoveAll(state, Script(context), ScriptEventNativeAdapters.TrackedStatsKind, null);

    [PapyrusNative("ScriptObject", "UnregisterForAllCustomEvents")]
    public static void UnregisterForAllCustomEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.UnregisterCustomEvent(Script(context), CustomEventRegistry.Every, CustomEventRegistry.Every);

    [PapyrusNative("ScriptObject", "UnregisterForAllEvents")]
    public static void UnregisterForAllEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        foreach (var kind in RegistrationKinds)
            RemoveAll(state, script, kind, null);
        UnregisterForAllCustomEvents(context, state, arguments);
        state.UnregisterAllAnimationEvents(script);
    }

    private static string? Target(IReadOnlyList<EngineValue> arguments) =>
        arguments.Count > 0 && arguments[0].Kind != EngineValueKind.None ? Describe(arguments[0], null) : null;

    private static void RemoveAll(IScriptHostStateService state, object script, string kind, string? target)
    {
        foreach (var filter in state.EventRegistrationFilters(script, kind).Where(filter => target is null || filter.Split('|')[0] == target).ToArray())
            state.RemoveEventRegistration(script, kind, filter);
    }

    [PapyrusNative("ScriptObject", "RegisterForMagicEffectApplyEvent")]
    public static void RegisterForMagicEffectApplyEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), MagicEffectApplyKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForMagicEffectApplyEvent")]
    public static void UnregisterForMagicEffectApplyEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.RemoveEventRegistration(Script(context), MagicEffectApplyKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "RegisterForRadiationDamageEvent")]
    public static void RegisterForRadiationDamageEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), RadiationDamageKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForRadiationDamageEvent")]
    public static void UnregisterForRadiationDamageEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.RemoveEventRegistration(Script(context), RadiationDamageKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "RegisterForDistanceLessThanEvent")]
    public static void RegisterForDistanceLessThanEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.DistanceLessKind, Filter(arguments, CultureInfo.InvariantCulture));

    [PapyrusNative("ScriptObject", "RegisterForDistanceGreaterThanEvent")]
    public static void RegisterForDistanceGreaterThanEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.DistanceGreaterKind, Filter(arguments, CultureInfo.InvariantCulture));

    [PapyrusNative("ScriptObject", "UnregisterForDistanceEvents")]
    public static void UnregisterForDistanceEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        if (arguments.Count != 2) throw new InvalidOperationException("UnregisterForDistanceEvents takes two object arguments");
        var prefix = Filter(arguments, CultureInfo.InvariantCulture) + "|";
        foreach (var kind in new[] { ScriptEventNativeAdapters.DistanceLessKind, ScriptEventNativeAdapters.DistanceGreaterKind })
            foreach (var filter in state.EventRegistrationFilters(script, kind).Where(filter => filter.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
                state.RemoveEventRegistration(script, kind, filter);
    }

    [PapyrusNative("ScriptObject", "RegisterForDetectionLOSGain")]
    public static void RegisterForDetectionLOSGain(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.SightGainKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "RegisterForDetectionLOSLost")]
    public static void RegisterForDetectionLOSLost(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.SightLostKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "RegisterForDirectLOSGain")]
    public static void RegisterForDirectLOSGain(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.SightGainKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "RegisterForDirectLOSLost")]
    public static void RegisterForDirectLOSLost(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), ScriptEventNativeAdapters.SightLostKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForLOS")]
    public static void UnregisterForLOS(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        if (arguments.Count != 2) throw new InvalidOperationException("UnregisterForLOS takes a viewer and a target");
        var pair = Filter(arguments, null);
        foreach (var kind in new[] { ScriptEventNativeAdapters.SightGainKind, ScriptEventNativeAdapters.SightLostKind })
            foreach (var filter in state.EventRegistrationFilters(script, kind).Where(filter => $"{filter}|".StartsWith($"{pair}|", StringComparison.OrdinalIgnoreCase)).ToArray())
                state.RemoveEventRegistration(script, kind, filter);
    }

    [PapyrusNative("ScriptObject", "AddInventoryEventFilter")]
    public static void AddInventoryEventFilter(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        if (arguments.Count != 1) throw new InvalidOperationException("AddInventoryEventFilter takes one form argument");
        var filter = InventoryFilter(arguments[0]);
        if (!state.EventRegistrationFilters(script, ScriptEventNativeAdapters.InventoryFilterKind).Any(kept => SameInventoryFilter(kept, filter)))
            state.AddEventRegistration(script, ScriptEventNativeAdapters.InventoryFilterKind, filter);
    }

    [PapyrusNative("ScriptObject", "RemoveInventoryEventFilter")]
    public static void RemoveInventoryEventFilter(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        if (arguments.Count != 1) throw new InvalidOperationException("RemoveInventoryEventFilter takes one form argument");
        var filter = InventoryFilter(arguments[0]);
        foreach (var kept in state.EventRegistrationFilters(script, ScriptEventNativeAdapters.InventoryFilterKind).Where(kept => SameInventoryFilter(kept, filter)).ToArray())
            state.RemoveEventRegistration(script, ScriptEventNativeAdapters.InventoryFilterKind, kept);
    }

    private static object Script(PapyrusNativeContext context) =>
        context.ScriptInstanceContext ?? throw new InvalidOperationException("an event registration needs an attached script as receiver");

    private static bool SameInventoryFilter(string kept, string filter) =>
        string.Equals(ScriptEventNativeAdapters.InventoryFilterKey(kept), filter, StringComparison.OrdinalIgnoreCase);

    private static string InventoryFilter(EngineValue value) =>
        value.Kind == EngineValueKind.Reference && value.Reference.FormOwner is not null
            ? value.Reference.RefKey
            : ScriptEventNativeAdapters.InventoryFilterKey(Describe(value, CultureInfo.InvariantCulture));

    private static string Filter(IReadOnlyList<EngineValue> arguments, IFormatProvider? integers) =>
        string.Join("|", arguments.Select(argument => Describe(argument, integers)));

    private static string Describe(EngineValue value, IFormatProvider? integers) => value.Kind switch
    {
        EngineValueKind.Reference => value.Reference.Identity ?? value.Reference.RefKey,
        EngineValueKind.None => "none",
        EngineValueKind.Int => value.Integer.ToString(integers),
        EngineValueKind.Float => value.Real.ToString("R", CultureInfo.InvariantCulture),
        EngineValueKind.Bool => value.Flag ? "true" : "false",
        EngineValueKind.String => value.Text ?? "",
        _ => "?",
    };
}
