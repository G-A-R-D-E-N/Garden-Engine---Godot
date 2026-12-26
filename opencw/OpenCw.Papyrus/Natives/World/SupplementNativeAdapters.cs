using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public delegate void SupplementLog(string message);

public delegate LeveledListRuntime? LeveledListSource();

public delegate bool GamePadProbe();

public delegate string? SupplementAliasResolver(string quest, int aliasId);

public delegate bool WeatherReleaseSink();

public delegate bool WeatherOverrideSink(string weatherKey, bool locked, bool instant);

public delegate int WeatherClassifier(string weatherKey);

public delegate void FatigueWarningSink();

public sealed class SupplementNativeAdapters(
    IScriptHost host,
    SupplementLog log,
    LeveledListSource? leveledLists = null,
    GamePadProbe? isUsingGamePad = null,
    SupplementAliasResolver? resolveAlias = null,
    WeatherReleaseSink? releaseWeather = null,
    WeatherOverrideSink? overrideWeather = null,
    WeatherClassifier? classifyWeather = null,
    FatigueWarningSink? warnFatigue = null)
{
    public const string SystemKey = "system.supplements";

    public AdapterReport Bind()
    {
        var outcomes = new List<AdapterOutcome>();
        void Register(NativeBinding.Native native, NativeTargetKind kind)
        {
            var ok = host.TryRegisterNative(native.Family.Native, native.Handler, kind);
            outcomes.Add(ok
                ? new AdapterOutcome(native.Family, AdapterState.Bound, "bound to the supplement runtime host")
                : new AdapterOutcome(native.Family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }

        Register(new NativeBinding.Native(Family("Game", "UsingGamePad"), (_, _) => PapyrusValue.FromBool(isUsingGamePad?.Invoke() == true)), NativeTargetKind.Static);
        Register(new NativeBinding.Native(Family("Weather", "ReleaseOverride"), ReleaseWeatherOverride), NativeTargetKind.Static);
        Register(new NativeBinding.Native(Family("Game", "ShowFatigueWarningOnHUD"), ShowFatigueWarning), NativeTargetKind.Static);

        var engineObjectNatives = new List<NativeBinding.Native>
        {
            new NativeBinding.Native(Family("ObjectReference", "SetDestroyed"), SetDestroyed),
            new NativeBinding.Native(Family("ObjectReference", "IsDestroyed"), GetDestroyed),
            new NativeBinding.Native(Family("Weather", "SetActive"), SetActiveWeather),
            new NativeBinding.Native(Family("Weather", "ForceActive"), ForceActiveWeather),
            new NativeBinding.Native(Family("Weather", "GetClassification"), GetWeatherClassification),
            new NativeBinding.Native(Family("EncounterZone", "Reset"), ResetEncounterZone),
        };
        engineObjectNatives.AddRange(LeveledNatives("LeveledItem", LeveledListKind.Item, takesCount: true));
        engineObjectNatives.AddRange(LeveledNatives("LeveledActor", LeveledListKind.Actor, takesCount: false));
        foreach (var native in engineObjectNatives)
            Register(native, NativeTargetKind.EngineObject);

        var bound = outcomes.Count(outcome => outcome.State == AdapterState.Bound);
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private static GameplayNativeFamily Family(string script, string function) =>
        NativeBinding.Family("supplement", SystemKey, script, function);

    private NativeBinding.Native[] LeveledNatives(string script, LeveledListKind kind, bool takesCount)
    {
        var addForm = new NativeBinding.Native(Family(script, "AddForm"), (receiver, arguments) =>
        {
            if (leveledLists?.Invoke() is not { } runtime)
            {
                log($"{script}.AddForm: no leveled list runtime is connected");
                return PapyrusValue.None;
            }
            var listKey = FormListNativeAdapters.FormKey(receiver, $"the {script}.AddForm receiver");
            if (arguments.Count < 2)
                throw new InvalidOperationException($"{script}.AddForm takes a form and a level");
            if (arguments[0].Kind == PapyrusValueKind.None || (arguments[0].Kind == PapyrusValueKind.Object && arguments[0].Reference is null))
            {
                log($"{script}.AddForm on {listKey}: None is not added");
                return PapyrusValue.None;
            }
            var formKey = FormListNativeAdapters.FormKey(arguments[0], $"the {script}.AddForm argument");
            var level = arguments[1].Kind == PapyrusValueKind.Int ? (int)Math.Clamp(arguments[1].Integer, 1, ushort.MaxValue) : 1;
            var count = takesCount && arguments.Count > 2 && arguments[2].Kind == PapyrusValueKind.Int
                ? (int)Math.Clamp(arguments[2].Integer, 1, short.MaxValue)
                : 1;
            if (!runtime.AddForm(listKey, kind, formKey, level, count))
                log($"{script}.AddForm on {listKey}: {formKey} was not added (unknown leveled list or the ledger is full)");
            return PapyrusValue.None;
        });

        var revert = new NativeBinding.Native(Family(script, "Revert"), (receiver, arguments) =>
        {
            if (arguments.Count != 0) throw new InvalidOperationException($"{script}.Revert takes no arguments");
            if (leveledLists?.Invoke() is { } runtime)
                runtime.Revert(FormListNativeAdapters.FormKey(receiver, $"the {script}.Revert receiver"));
            return PapyrusValue.None;
        });
        return [addForm, revert];
    }

    private PapyrusValue ResetEncounterZone(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("EncounterZone.Reset takes no arguments");
        var zoneKey = FormListNativeAdapters.FormKey(receiver, "the EncounterZone.Reset receiver");
        if (leveledLists?.Invoke() is not { } runtime) log("EncounterZone.Reset: no leveled list runtime is connected");
        else if (!runtime.Zones.Reset(zoneKey)) log($"EncounterZone.Reset on {zoneKey}: not a known encounter zone, or the reset table is full");
        return PapyrusValue.None;
    }

    private PapyrusValue ReleaseWeatherOverride(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (releaseWeather?.Invoke() != true) log("Weather.ReleaseOverride: no live weather to release");
        return PapyrusValue.None;
    }

    private PapyrusValue ShowFatigueWarning(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (warnFatigue is null) log("Game.ShowFatigueWarningOnHUD: no HUD is connected");
        else warnFatigue();
        return PapyrusValue.None;
    }

    private PapyrusValue GetWeatherClassification(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("Weather.GetClassification takes no arguments");
        var weatherKey = FormListNativeAdapters.FormKey(receiver, "the Weather.GetClassification receiver");
        return PapyrusValue.FromInt(classifyWeather?.Invoke(weatherKey) ?? -1);
    }

    private PapyrusValue SetActiveWeather(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 2 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Weather.SetActive takes two optional bools");
        return ChangeWeather(receiver, "Weather.SetActive", arguments.Count > 0 && arguments[0].Flag, arguments.Count > 1 && arguments[1].Flag);
    }

    private PapyrusValue ForceActiveWeather(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Weather.ForceActive takes an optional bool");
        return ChangeWeather(receiver, "Weather.ForceActive", arguments.Count > 0 && arguments[0].Flag, instant: true);
    }

    private PapyrusValue ChangeWeather(PapyrusValue receiver, string operation, bool locked, bool instant)
    {
        var key = FormListNativeAdapters.FormKey(receiver, $"the {operation} receiver");
        if (overrideWeather?.Invoke(RuntimeFormKey.Normalize(key) ?? key, locked, instant) != true)
            log($"{operation}: {key} is not in the live climate, the weather did not change");
        return PapyrusValue.None;
    }

    private string RefKeyOf(PapyrusValue receiver) =>
        resolveAlias is null ? EnableNativeAdapters.RefKey(receiver) : EnableNativeAdapters.RefKey(receiver, resolveAlias.Invoke);

    private PapyrusValue SetDestroyed(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("ObjectReference.SetDestroyed takes an optional bool");
        var refKey = RefKeyOf(receiver);
        var destroyed = arguments.Count == 0 || arguments[0].Flag;
        DestroyedReferences.Current.Set(refKey, destroyed);
        return PapyrusValue.None;
    }

    private PapyrusValue GetDestroyed(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.IsDestroyed takes no arguments");
        var refKey = RefKeyOf(receiver);
        return PapyrusValue.FromBool(DestroyedReferences.Current.Contains(refKey));
    }
}
