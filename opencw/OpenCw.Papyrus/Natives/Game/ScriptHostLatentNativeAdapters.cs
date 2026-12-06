using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ScriptHostLatentNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "SetInCharGen"),
        new("Game", "SetCharGenHUDMode"),
        new("Game", "ShowSPECIALMenu"),
        new("ObjectReference", "Is3DLoaded"),
        new("Game", "ShowRaceMenu"),
        new("Debug", "Trace"),
        new("ObjectReference", "Say"),
        new("ObjectReference", "SayCustom"),
        new("Utility", "Wait"),
        new("Game", "PlayBink"),
        new("ObjectReference", "WaitFor3DLoad"),
        new("ObjectReference", "PlayAnimationAndWait"),
        new("Message", "Show"),
    };

    public static readonly IReadOnlySet<NativeId> UnresolvedAdopted = new HashSet<NativeId>
    {
        new("Actor", "SetHasCharGenSkeleton"),
        new("Actor", "ChangeAnimArchetype"),
        new("Actor", "ChangeAnimFaceArchetype"),
        new("Actor", "ChangeAnimFlavor"),
        new("Actor", "SnapIntoInteraction"),
        new("Actor", "SetOutfit"),
        new("Keyword", "SendStoryEventAndWait"),
    };

    [PapyrusNative("Game", "SetInCharGen", IsGlobal = true)]
    public static void SetInCharGen(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 3 || arguments.Any(argument => argument.Kind != EngineValueKind.Bool))
            throw new InvalidOperationException("Game.SetInCharGen takes three bools");
        state.SetInCharGen(arguments[0].Flag || arguments[1].Flag || arguments[2].Flag);
    }

    [PapyrusNative("Game", "SetCharGenHUDMode", IsGlobal = true)]
    public static void SetCharGenHudMode(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != EngineValueKind.Int)
            throw new InvalidOperationException("Game.SetCharGenHUDMode takes one int");
        state.SetCharGenHudMode((int)arguments[0].Integer);
    }

    [PapyrusNative("Game", "ShowSPECIALMenu", IsGlobal = true)]
    public static void ShowSpecialMenu(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count > 2) throw new InvalidOperationException("Game.ShowSPECIALMenu takes at most two arguments");
        state.ShowSpecialMenu();
    }

    [PapyrusNative("ObjectReference", "Is3DLoaded")]
    public static bool Is3DLoaded(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.Is3DLoaded takes no arguments");
        return state.IsReference3DLoaded(RefKey(receiver));
    }

    [PapyrusNative("Game", "ShowRaceMenu", IsGlobal = true)]
    public static void ShowRaceMenu(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count > 5) throw new InvalidOperationException("ShowRaceMenu takes at most five arguments");
        var mode = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Int ? (int)arguments[1].Integer : 0;
        state.ShowRaceMenu(mode);
    }

    [PapyrusNative("Debug", "Trace", IsGlobal = true)]
    public static void Trace(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.RecordDebugTrace(arguments.Count > 0 ? RadicleNativeRegistry.FromEngineValue(arguments[0]).ToString() : string.Empty);

    [PapyrusNative("ObjectReference", "Say")]
    public static void Say(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count is < 1 or > 4) throw new InvalidOperationException("ObjectReference.Say takes a topic and up to three more arguments");
        var topic = FormKeyOf(arguments[0]);
        var speaker = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Reference
            ? RefKey(arguments[1])
            : RefKey(receiver);
        var inPlayersHead = arguments.Count > 2 && arguments[2].Kind == EngineValueKind.Bool && arguments[2].Flag;
        quests.SpeakTopic(speaker, topic, inPlayersHead);
    }

    [PapyrusNative("ObjectReference", "SayCustom")]
    public static void SayCustom(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count is < 1 or > 4) throw new InvalidOperationException("ObjectReference.SayCustom takes a keyword and up to three more arguments");
        var keyword = arguments[0].Kind == EngineValueKind.Reference ? FormKeyOf(arguments[0]) : string.Empty;
        var speaker = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Reference
            ? RefKey(arguments[1])
            : RefKey(receiver);
        var inPlayersHead = arguments.Count > 2 && arguments[2].Kind == EngineValueKind.Bool && arguments[2].Flag;
        quests.SpeakCustom(speaker, keyword, inPlayersHead);
    }

    [PapyrusNative("Actor", "SetHasCharGenSkeleton")]
    public static void SetHasCharGenSkeleton(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        state.ChargenRecordCosmeticNoop("Actor.SetHasCharGenSkeleton");
        state.ChargenLog("Actor.SetHasCharGenSkeleton: presentation only, nothing is drawn");
    }

    [PapyrusNative("Actor", "ChangeAnimArchetype")]
    public static bool ChangeAnimArchetype(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        UnsupportedActor(state, "Actor.ChangeAnimArchetype");
        return false;
    }

    [PapyrusNative("Actor", "ChangeAnimFaceArchetype")]
    public static void ChangeAnimFaceArchetype(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        UnsupportedActor(state, "Actor.ChangeAnimFaceArchetype");

    [PapyrusNative("Actor", "ChangeAnimFlavor")]
    public static bool ChangeAnimFlavor(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        UnsupportedActor(state, "Actor.ChangeAnimFlavor");
        return false;
    }

    [PapyrusNative("Actor", "SnapIntoInteraction")]
    public static void SnapIntoInteraction(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        UnsupportedActor(state, "Actor.SnapIntoInteraction");

    [PapyrusNative("Actor", "SetOutfit")]
    public static void SetOutfit(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments) =>
        UnsupportedActor(state, "Actor.SetOutfit");

    [PapyrusNative("Utility", "Wait", IsGlobal = true)]
    public static void Wait(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind is not (EngineValueKind.Float or EngineValueKind.Int))
            throw new InvalidOperationException("Utility.Wait takes one number of seconds");
        var seconds = arguments[0].Kind == EngineValueKind.Float ? arguments[0].Real : arguments[0].Integer;
        throw new NativeWait(state.BeginUtilityWait(seconds));
    }

    [PapyrusNative("Game", "PlayBink", IsGlobal = true)]
    public static void PlayBink(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 6 || arguments[0].Kind != EngineValueKind.String || arguments.Skip(1).Any(value => value.Kind != EngineValueKind.Bool))
            throw new InvalidOperationException("Game.PlayBink takes a filename and five bools");
        if (state.TryBeginPlayBink(arguments[0].Text ?? string.Empty, arguments[1].Flag, arguments[2].Flag, arguments[3].Flag, arguments[4].Flag, arguments[5].Flag) is { } token)
            throw new NativeWait(token);
    }

    [PapyrusNative("ObjectReference", "WaitFor3DLoad")]
    public static bool WaitFor3DLoad(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("ObjectReference.WaitFor3DLoad takes no arguments");
        if (state.TryBeginWaitFor3DLoad(RefKey(receiver), out var token)) return true;
        if (token is { } waitToken) throw new NativeWait(waitToken);
        return false;
    }

    [PapyrusNative("ObjectReference", "PlayAnimationAndWait")]
    public static bool PlayAnimationAndWait(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver);
        if (arguments.Count != 2 || arguments[0].Kind != EngineValueKind.String || arguments[1].Kind != EngineValueKind.String)
            throw new InvalidOperationException("the animation natives take the animation name and, for the waiting form, the event name");
        var started = state.TryPlayAnimationAndWait(refKey, arguments[0].Text ?? string.Empty, arguments[1].Text, out var token);
        if (token is { } waitToken) throw new NativeWait(waitToken);
        return started;
    }

    [PapyrusNative("Keyword", "SendStoryEventAndWait")]
    public static bool SendStoryEventAndWait(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 5
            || arguments.Take(3).Any(value => value.Kind != EngineValueKind.None
                && (value.Kind != EngineValueKind.Reference || (!value.Reference.IsValid && value.Reference.OwnerKind is null)))
            || arguments[3].Kind != EngineValueKind.Int
            || arguments[4].Kind != EngineValueKind.Int)
            throw new InvalidOperationException("Keyword.SendStoryEventAndWait takes a location, two references, and two integers");
        throw new NativeWait(state.BeginStoryEventWait(ObjectKey(receiver), arguments));
    }

    [PapyrusNative("Message", "Show")]
    public static int Show(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var explicitText = arguments.Count > 0 && arguments[0].Kind == EngineValueKind.String ? arguments[0].Text ?? string.Empty : null;
        var receiverIdentity = receiver.Kind == EngineValueKind.Reference ? (receiver.Reference.Identity ?? receiver.Reference.RefKey) : null;
        throw new NativeWait(state.BeginMessageShow(receiverIdentity, explicitText));
    }

    private static void UnsupportedActor(IScriptHostStateService state, string name)
    {
        state.ChargenRecordCosmeticNoop(name);
        state.ChargenLog($"{name} is not supported: Garden has no actor presentation host connected");
    }

    private static string RefKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference) throw new InvalidOperationException("the receiver is not an object reference");
        var handle = value.Reference;
        if (handle.FormOwner == true) throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        if (handle.FormOwner is null && (!handle.RefKey.Contains(':') || handle.RefKey.Contains('#')))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return handle.RefKey;
    }

    private static string ObjectKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference) throw new InvalidOperationException("the receiver is not an object reference");
        var handle = value.Reference;
        if (handle.OwnerKind is { } kind && kind is not (nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference) or nameof(PapyrusOwnerKind.Form)))
            throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key");
        return handle.RefKey;
    }

    private static string FormKeyOf(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference) throw new InvalidOperationException("the value is not a form");
        var handle = value.Reference;
        if (handle.OwnerKind is { } kind)
            return kind == nameof(PapyrusOwnerKind.Form)
                ? handle.RefKey
                : throw new InvalidOperationException($"the value owner kind {kind} is not a form");
        if (!handle.IsValid || !handle.RefKey.Contains(':') || handle.RefKey.Contains('#'))
            throw new InvalidOperationException("the value identity is not a form key");
        return handle.RefKey;
    }
}
