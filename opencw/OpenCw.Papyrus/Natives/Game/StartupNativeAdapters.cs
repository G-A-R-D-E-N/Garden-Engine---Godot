using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IStartupNativeHost
{
    void Log(string message);
    bool HasDifficulty { get; }
    int Difficulty();
    bool HasIsPluginInstalled { get; }
    bool IsPluginInstalled(string name);
    bool HasSetPlayerAiDriven { get; }
    void SetPlayerAiDriven(bool driven);
    bool HasRequestAutoSave { get; }
    void RequestAutoSave();
    bool HasRequestSave { get; }
    void RequestSave();
    bool HasIsInMenuMode { get; }
    bool IsInMenuMode();
    bool HasRealHoursPlayed => false;
    double? RealHoursPlayed() => null;
    bool HasStopSoundInstance { get; }
    void StopSoundInstance(int instance);
    bool HasSetCamSwitch { get; }
    void SetCamSwitch(string layer, bool enabled);
    bool HasSetMusicType { get; }
    void SetMusicType(string music, bool active);
    bool HasChangeImageSpace { get; }
    void ChangeImageSpace(string? modifier, bool active, double seconds);
    bool HasPopImageSpace { get; }
    void PopImageSpace(string modifier, string? target, double strength);
    bool HasPreloadTargetArea { get; }
    void PreloadTargetArea(string reference);
    bool HasSetRadioOn { get; }
    void SetRadioOn(string reference, bool on);
    bool HasIsRadioOn { get; }
    bool IsRadioOn(string reference);
    bool HasHasDirectLos { get; }
    bool HasDirectLos(string viewer, string target, string sourceNode, string targetNode);
    bool HasIsTalking { get; }
    bool IsTalking(string reference);
    bool HasMergeNamingRules { get; }
    void MergeNamingRules(string target, string source);
}

public sealed class StartupNativeAdapters(IScriptHost host, EvidenceGate gate, IStartupNativeHost callbacks)
{
    public const string SystemKey = CoreNativeAdapters.SystemKey;

    private static GameplayNativeFamily Family(string script, string name) => NativeBinding.Family("startup", SystemKey, script, name);

    public AdapterReport Bind(bool presentationOwnsImageSpace = false)
    {
        var statics = new List<(NativeBinding.Native Native, string? Missing)>
        {
            (new(Family("Game", "GetDifficulty"), GetDifficulty), !callbacks.HasDifficulty ? "difficulty reader" : null),
            (new(Family("Game", "IsPluginInstalled"), IsPluginInstalled), !callbacks.HasIsPluginInstalled ? "load order reader" : null),
            (new(Family("Game", "SetPlayerAIDriven"), SetPlayerAiDriven), !callbacks.HasSetPlayerAiDriven ? "player AI control" : null),
            (new(Family("Game", "RequestAutoSave"), RequestAutoSave), !callbacks.HasRequestAutoSave ? "autosave service" : null),
            (new(Family("Game", "RequestSave"), RequestSave), !callbacks.HasRequestSave ? "save service" : null),
            (new(Family("Game", "IsInMenuMode"), IsInMenuMode), !callbacks.HasIsInMenuMode ? "menu state" : null),
            (new(Family("Sound", "StopInstance"), StopSoundInstance), !callbacks.HasStopSoundInstance ? "sound instance control" : null),
        };
        var engine = new List<(NativeBinding.Native Native, string? Missing)>
        {
            (new(Family("InputEnableLayer", "EnableCamSwitch"), EnableCamSwitch), !callbacks.HasSetCamSwitch ? "camera switch control" : null),
            (new(Family("MusicType", "Add"), (receiver, arguments) => ChangeMusic(receiver, arguments, true)), !callbacks.HasSetMusicType ? "music control" : null),
            (new(Family("MusicType", "Remove"), (receiver, arguments) => ChangeMusic(receiver, arguments, false)), !callbacks.HasSetMusicType ? "music control" : null),
            (new(Family("ObjectReference", "PreloadTargetArea"), PreloadTargetArea), !callbacks.HasPreloadTargetArea ? "cell preloader" : null),
            (new(Family("ObjectReference", "SetRadioOn"), SetRadioOnNative), !callbacks.HasSetRadioOn ? "radio receiver state writer" : null),
            (new(Family("ObjectReference", "IsRadioOn"), IsRadioOnNative), !callbacks.HasIsRadioOn ? "radio receiver state reader" : null),
            (new(Family("ObjectReference", "HasDirectLOS"), HasDirectLos), !callbacks.HasHasDirectLos ? "line of sight query" : null),
            (new(Family("Actor", "IsTalking"), IsTalking), !callbacks.HasIsTalking ? "dialogue state reader" : null),
            (new(Family("InstanceNamingRules", "MergeWith"), MergeNamingRules), !callbacks.HasMergeNamingRules ? "naming rule store" : null),
        };
        var first = Register(statics, NativeTargetKind.Static);
        var second = Register(engine, NativeTargetKind.EngineObject);
        return new AdapterReport(first.Natives.Concat(second.Natives).ToArray(), first.Bound + second.Bound, first.Unbound + second.Unbound);
    }

    private AdapterReport Register(List<(NativeBinding.Native Native, string? Missing)> natives, NativeTargetKind kind)
    {
        gate.Gate(SystemKey);
        var outcomes = new List<AdapterOutcome>();
        foreach (var (native, missing) in natives)
        {
            if (missing is null)
            {
                outcomes.Add(host.TryRegisterNative(native.Family.Native, native.Handler, kind)
                    ? new AdapterOutcome(native.Family, AdapterState.Bound, "bound to the host callback")
                    : new AdapterOutcome(native.Family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
                continue;
            }
            var message = $"{native.Family.Native} is not supported: Garden has no {missing} connected";
            PapyrusValue Refuse(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
            {
                callbacks.Log(message);
                throw new InvalidOperationException(message);
            }
            outcomes.Add(host.TryRegisterNative(native.Family.Native, Refuse, kind)
                ? new AdapterOutcome(native.Family, AdapterState.Unsupported, message)
                : new AdapterOutcome(native.Family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }
        var bound = outcomes.Count(outcome => outcome.State == AdapterState.Bound);
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private static bool IsNone(PapyrusValue value) =>
        value.Kind == PapyrusValueKind.None || (value.Kind == PapyrusValueKind.Object && value.Reference is null);

    private static bool Flag(IReadOnlyList<PapyrusValue> arguments, string name)
    {
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException($"{name} takes at most one bool argument");
        return arguments.Count == 0 || arguments[0].Flag;
    }

    private static void NoArguments(IReadOnlyList<PapyrusValue> arguments, string name)
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"{name} takes no arguments");
    }

    private PapyrusValue GetDifficulty(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Game.GetDifficulty");
        return PapyrusValue.FromInt(callbacks.Difficulty());
    }

    private PapyrusValue IsPluginInstalled(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.String)
            throw new InvalidOperationException("Game.IsPluginInstalled takes a plugin name");
        var name = arguments[0].Text ?? "";
        if (string.IsNullOrWhiteSpace(name)) return PapyrusValue.FromBool(false);
        return PapyrusValue.FromBool(callbacks.IsPluginInstalled(name));
    }

    private PapyrusValue SetPlayerAiDriven(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var driven = Flag(arguments, "Game.SetPlayerAIDriven");
        callbacks.SetPlayerAiDriven(driven);
        callbacks.Log($"Game.SetPlayerAIDriven: {driven}");
        return PapyrusValue.None;
    }

    private PapyrusValue RequestAutoSave(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Game.RequestAutoSave");
        callbacks.RequestAutoSave();
        callbacks.Log("Game.RequestAutoSave: queued");
        return PapyrusValue.None;
    }

    private PapyrusValue RequestSave(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Game.RequestSave");
        callbacks.RequestSave();
        return PapyrusValue.None;
    }

    private PapyrusValue IsInMenuMode(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Game.IsInMenuMode");
        return PapyrusValue.FromBool(callbacks.IsInMenuMode());
    }

    private PapyrusValue StopSoundInstance(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("Sound.StopInstance takes one int argument");
        callbacks.StopSoundInstance((int)Math.Clamp(arguments[0].Integer, int.MinValue, int.MaxValue));
        return PapyrusValue.None;
    }

    private PapyrusValue EnableCamSwitch(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var enabled = Flag(arguments, "InputEnableLayer.EnableCamSwitch");
        callbacks.SetCamSwitch(EnableNativeAdapters.ObjectKey(receiver), enabled);
        return PapyrusValue.None;
    }

    private PapyrusValue ChangeMusic(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool active)
    {
        NoArguments(arguments, active ? "MusicType.Add" : "MusicType.Remove");
        callbacks.SetMusicType(EnableNativeAdapters.ObjectKey(receiver), active);
        return PapyrusValue.None;
    }

    private PapyrusValue PreloadTargetArea(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "ObjectReference.PreloadTargetArea");
        var key = EnableNativeAdapters.RefKey(receiver);
        callbacks.PreloadTargetArea(key);
        callbacks.Log($"ObjectReference.PreloadTargetArea: {key}");
        return PapyrusValue.None;
    }

    private PapyrusValue SetRadioOnNative(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var key = EnableNativeAdapters.RefKey(receiver);
        var on = Flag(arguments, "ObjectReference.SetRadioOn");
        callbacks.SetRadioOn(key, on);
        callbacks.Log($"ObjectReference.SetRadioOn: {key} {(on ? "on" : "off")}");
        return PapyrusValue.None;
    }

    private PapyrusValue IsRadioOnNative(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "ObjectReference.IsRadioOn");
        return PapyrusValue.FromBool(callbacks.IsRadioOn(EnableNativeAdapters.RefKey(receiver)));
    }

    private PapyrusValue HasDirectLos(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 3 || arguments.Skip(1).Any(argument => argument.Kind != PapyrusValueKind.String))
            throw new InvalidOperationException("ObjectReference.HasDirectLOS takes a target reference and up to two node names");
        var viewer = EnableNativeAdapters.RefKey(receiver);
        if (IsNone(arguments[0])) throw new InvalidOperationException("ObjectReference.HasDirectLOS needs a target reference, not None");
        var sourceNode = arguments.Count > 1 ? arguments[1].Text ?? "" : "";
        var targetNode = arguments.Count > 2 ? arguments[2].Text ?? "" : "";
        return PapyrusValue.FromBool(callbacks.HasDirectLos(viewer, EnableNativeAdapters.RefKey(arguments[0]), sourceNode, targetNode));
    }

    private PapyrusValue IsTalking(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Actor.IsTalking");
        return PapyrusValue.FromBool(callbacks.IsTalking(EnableNativeAdapters.RefKey(receiver)));
    }

    private PapyrusValue MergeNamingRules(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Reference is not EngineObjectReference)
            throw new InvalidOperationException("InstanceNamingRules.MergeWith needs an InstanceNamingRules form");
        if (arguments.Count != 1)
            throw new InvalidOperationException("InstanceNamingRules.MergeWith takes one InstanceNamingRules argument");
        if (IsNone(arguments[0])) throw new InvalidOperationException("InstanceNamingRules.MergeWith needs a source form, not None");
        if (arguments[0].Kind != PapyrusValueKind.Object || arguments[0].Reference is not EngineObjectReference)
            throw new InvalidOperationException("InstanceNamingRules.MergeWith takes an InstanceNamingRules form");
        var target = EnableNativeAdapters.ObjectKey(receiver);
        var source = EnableNativeAdapters.ObjectKey(arguments[0]);
        callbacks.MergeNamingRules(target, source);
        return PapyrusValue.None;
    }
}
