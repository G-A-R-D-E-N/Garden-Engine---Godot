using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface ITopicInfoQuestSource
{
    string? OwningQuestOfInfo(string info);
}

public interface IDialogueNativeHost
{
    void ShowBarter(string actor);
    void OpenInventory(string actor, bool force);
    bool IsInDialogueWithPlayer(string actor);
    string? DialogueTargetOf(string actor);
    void StartDialogueCamera(string? target);
    void StopDialogueCamera();
}

public sealed class DialogueNativeAdapters(IScriptHost host, EvidenceGate gate, ITopicInfoQuestSource topics, IDialogueNativeHost? dialogue = null, SceneRuntime? scenes = null)
{
    public const string SystemKey = "system.dialogue";

    public AdapterReport Bind()
    {
        gate.Gate(SystemKey);
        var outcomes = new List<AdapterOutcome> { Register("TopicInfo", "GetOwningQuest", GetOwningQuest) };
        if (dialogue is not null)
        {
            outcomes.Add(Register("Actor", "ShowBarterMenu", ShowBarterMenu));
            outcomes.Add(Register("Actor", "OpenInventory", OpenInventory));
            outcomes.Add(Register("Actor", "GetDialogueTarget", GetDialogueTarget));
            outcomes.Add(Register("ObjectReference", "IsInDialogueWithPlayer", IsInDialogueWithPlayer));
            outcomes.Add(Register("Game", "StartDialogueCameraOrCenterOnTarget", StartDialogueCamera, NativeTargetKind.Static));
            outcomes.Add(Register("Game", "StopDialogueCamera", StopDialogueCamera, NativeTargetKind.Static));
        }
        if (scenes is not null)
        {
            outcomes.Add(Register("Actor", "IsInScene", IsInScene));
            outcomes.Add(Register("ObjectReference", "GetCurrentScene", GetCurrentScene));
            outcomes.Add(Register("Scene", "Pause", PauseScene));
        }
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private delegate PapyrusValue DialogueNative(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments);

    private AdapterOutcome Register(string script, string function, DialogueNative handler, NativeTargetKind kind = NativeTargetKind.EngineObject)
    {
        var native = new NativeId(script, function);
        var family = new GameplayNativeFamily("dialogue", "Garden.Dialogue", SystemKey, native);
        return host.TryRegisterNative(native, (receiver, arguments) => handler(receiver, arguments), kind)
            ? new AdapterOutcome(family, AdapterState.Bound, "bound to the dialogue and scene runtime")
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
    }

    private PapyrusValue GetOwningQuest(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "TopicInfo.GetOwningQuest");
        var info = EnableNativeAdapters.ObjectKey(receiver);
        return topics.OwningQuestOfInfo(info) is { Length: > 0 } quest
            ? PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(quest)))
            : throw new InvalidOperationException($"the owning quest of topic info {info} is not known: the dialogue layer has not run it in this session");
    }

    private PapyrusValue ShowBarterMenu(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Actor.ShowBarterMenu");
        dialogue!.ShowBarter(NativeReferenceKeys.RefKey(receiver));
        return PapyrusValue.None;
    }

    private PapyrusValue OpenInventory(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool)
            throw new InvalidOperationException("Actor.OpenInventory takes at most one bool argument");
        dialogue!.OpenInventory(NativeReferenceKeys.RefKey(receiver), arguments.Count == 1 && arguments[0].Flag);
        return PapyrusValue.None;
    }

    private PapyrusValue GetDialogueTarget(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Actor.GetDialogueTarget");
        return dialogue!.DialogueTargetOf(NativeReferenceKeys.RefKey(receiver)) is { } target
            ? PapyrusValue.FromObject(new EngineObjectReference(target) { ScriptType = "Actor" })
            : PapyrusValue.None;
    }

    private PapyrusValue IsInDialogueWithPlayer(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "ObjectReference.IsInDialogueWithPlayer");
        return PapyrusValue.FromBool(dialogue!.IsInDialogueWithPlayer(NativeReferenceKeys.RefKey(receiver)));
    }

    private PapyrusValue StartDialogueCamera(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Object && arguments[0].Kind != PapyrusValueKind.None)
            throw new InvalidOperationException("Game.StartDialogueCameraOrCenterOnTarget takes at most one reference");
        dialogue!.StartDialogueCamera(arguments.Count == 1 && arguments[0].Kind == PapyrusValueKind.Object ? NativeReferenceKeys.RefKey(arguments[0]) : null);
        return PapyrusValue.None;
    }

    private PapyrusValue StopDialogueCamera(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 2 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Game.StopDialogueCamera takes at most two bool arguments");
        dialogue!.StopDialogueCamera();
        return PapyrusValue.None;
    }

    private PapyrusValue IsInScene(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "Actor.IsInScene");
        return PapyrusValue.FromBool(scenes!.SceneOf(NativeReferenceKeys.RefKey(receiver)) is not null);
    }

    private PapyrusValue GetCurrentScene(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        NoArguments(arguments, "ObjectReference.GetCurrentScene");
        return scenes!.SceneOf(NativeReferenceKeys.RefKey(receiver)) is { } scene
            ? PapyrusValue.FromObject(new EngineObjectReference(scene) { ScriptType = "Scene" })
            : PapyrusValue.None;
    }

    private PapyrusValue PauseScene(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Bool)
            throw new InvalidOperationException("Scene.Pause takes one bool argument");
        scenes!.Pause(SceneNativeAdapters.FormKeyOf(receiver), arguments[0].Flag);
        return PapyrusValue.None;
    }

    private static void NoArguments(IReadOnlyList<PapyrusValue> arguments, string name)
    {
        if (arguments.Count != 0) throw new InvalidOperationException($"{name} takes no arguments");
    }
}
