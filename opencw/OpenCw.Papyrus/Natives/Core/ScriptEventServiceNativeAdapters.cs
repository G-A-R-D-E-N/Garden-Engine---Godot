using System.Globalization;
using OpenCommonwealth.Core;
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
    };

    private const string RemoteKind = "RemoteEvent";
    private const string HitKind = "HitEvent";
    private const string MagicEffectApplyKind = "MagicEffectApplyEvent";
    private const string RadiationDamageKind = "RadiationDamageEvent";

    [PapyrusNative("ScriptObject", "RegisterForRemoteEvent")]
    public static bool RegisterForRemoteEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        state.AddEventRegistration(Script(context), RemoteKind, Filter(arguments, null));
        return true;
    }

    [PapyrusNative("ScriptObject", "UnregisterForRemoteEvent")]
    public static void UnregisterForRemoteEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.RemoveEventRegistration(Script(context), RemoteKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "RegisterForHitEvent")]
    public static void RegisterForHitEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.AddEventRegistration(Script(context), HitKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForHitEvent")]
    public static void UnregisterForHitEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.RemoveEventRegistration(Script(context), HitKind, Filter(arguments, null));

    [PapyrusNative("ScriptObject", "UnregisterForAllHitEvents")]
    public static void UnregisterForAllHitEvents(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        var target = arguments.Count > 0 && arguments[0].Kind != EngineValueKind.None ? Describe(arguments[0], null) : null;
        foreach (var filter in state.EventRegistrationFilters(script, HitKind).Where(filter => target is null || filter.Split('|')[0] == target).ToArray())
            state.RemoveEventRegistration(script, HitKind, filter);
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
