using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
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
        new("ObjectReference", "Say"),
        new("ObjectReference", "SayCustom"),
        new("Utility", "Wait"),
        new("Utility", "WaitMenuMode"),
        new("Utility", "WaitGameTime"),
        new("Utility", "RandomInt"),
        new("Utility", "RandomFloat"),
        new("Game", "PlayBink"),
        new("ObjectReference", "WaitFor3DLoad"),
        new("ObjectReference", "PlayAnimationAndWait"),
        new("ObjectReference", "WaitForAnimationEvent"),
        new("ObjectReference", "PlaySyncedAnimationAndWaitSS"),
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
        var hideName = arguments.Count > 0 && arguments[0].Kind == EngineValueKind.Bool && arguments[0].Flag;
        var bonusPoints = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Int ? (int)Math.Max(0, arguments[1].Integer) : 0;
        if (state.TryBeginSpecialMenuWait(hideName, bonusPoints) is { } token) throw new NativeWait(token);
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
        state.ShowRaceMenu(mode, RefArg(2), RefArg(3), RefArg(0), RefArg(4));

        string? RefArg(int index) => arguments.Count > index && arguments[index].Kind == EngineValueKind.Reference && arguments[index].Reference.IsValid ? arguments[index].Reference.RefKey : null;
    }

    [PapyrusNative("ObjectReference", "Say")]
    public static void Say(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count is < 1 or > 4) throw new InvalidOperationException("ObjectReference.Say takes a topic and up to three more arguments");
        var topic = FormKeyOf(arguments[0]);
        var speaker = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Reference
            ? RefKey(arguments[1])
            : RefKey(receiver);
        var inPlayersHead = arguments.Count > 2 && arguments[2].Kind == EngineValueKind.Bool && arguments[2].Flag;
        using var aimed = OpenCommonwealth.Services.Dialogue.DialogueAim.At(TargetKey(arguments));
        quests.SpeakTopic(speaker, topic, inPlayersHead);
    }

    private static string? TargetKey(IReadOnlyList<EngineValue> arguments) =>
        arguments.Count > 3 && arguments[3].Kind == EngineValueKind.Reference && arguments[3].Reference.IsValid ? RefKey(arguments[3]) : null;

    [PapyrusNative("ObjectReference", "SayCustom")]
    public static void SayCustom(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count is < 1 or > 4) throw new InvalidOperationException("ObjectReference.SayCustom takes a keyword and up to three more arguments");
        var keyword = arguments[0].Kind == EngineValueKind.Reference ? FormKeyOf(arguments[0]) : string.Empty;
        var speaker = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Reference
            ? RefKey(arguments[1])
            : RefKey(receiver);
        var inPlayersHead = arguments.Count > 2 && arguments[2].Kind == EngineValueKind.Bool && arguments[2].Flag;
        using var aimed = OpenCommonwealth.Services.Dialogue.DialogueAim.At(TargetKey(arguments));
        quests.SpeakCustom(speaker, keyword, inPlayersHead);
    }

    [PapyrusNative("Actor", "SetHasCharGenSkeleton")]
    public static void SetHasCharGenSkeleton(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        state.ChargenRecordCosmeticNoop("Actor.SetHasCharGenSkeleton");
        state.ChargenLog("Actor.SetHasCharGenSkeleton: presentation only, nothing is drawn");
        var actor = receiver.Kind == EngineValueKind.Reference && receiver.Reference.FormOwner is null && receiver.Reference.RefKey == "player"
            ? OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey
            : TryResolveActorKey(state, receiver);
        if (actor is not null)
            state.SetCharGenSkeleton(actor, arguments.Count == 0 || arguments[0].Kind != EngineValueKind.Bool || arguments[0].Flag);
    }

    [PapyrusNative("Actor", "ChangeAnimArchetype")]
    public static bool ChangeAnimArchetype(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (!state.ChargenHasPresentationHost())
        {
            UnsupportedActor(state, "Actor.ChangeAnimArchetype");
            return false;
        }
        return PresentationActor(state, "Actor.ChangeAnimArchetype", receiver) is { } actor
            && PresentationApplied(state, "Actor.ChangeAnimArchetype", actor, state.ChargenChangeAnimArchetype(actor, OptionalForm(arguments, 0)));
    }

    [PapyrusNative("Actor", "ChangeAnimFaceArchetype")]
    public static void ChangeAnimFaceArchetype(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (!state.ChargenHasPresentationHost()) UnsupportedActor(state, "Actor.ChangeAnimFaceArchetype");
        else if (PresentationActor(state, "Actor.ChangeAnimFaceArchetype", receiver) is { } actor)
            PresentationApplied(state, "Actor.ChangeAnimFaceArchetype", actor, state.ChargenChangeAnimFaceArchetype(actor, OptionalForm(arguments, 0)));
    }

    [PapyrusNative("Actor", "ChangeAnimFlavor")]
    public static bool ChangeAnimFlavor(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (!state.ChargenHasPresentationHost())
        {
            UnsupportedActor(state, "Actor.ChangeAnimFlavor");
            return false;
        }
        return PresentationActor(state, "Actor.ChangeAnimFlavor", receiver) is { } actor
            && PresentationApplied(state, "Actor.ChangeAnimFlavor", actor, state.ChargenChangeAnimFlavor(actor, OptionalForm(arguments, 0)));
    }

    [PapyrusNative("Actor", "SnapIntoInteraction")]
    public static void SnapIntoInteraction(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (!state.ChargenHasPresentationHost())
        {
            UnsupportedActor(state, "Actor.SnapIntoInteraction");
            return;
        }
        if (OptionalReference(state, arguments, 0) is not { } target)
        {
            state.ChargenLog("Actor.SnapIntoInteraction: no target was given; nothing applied");
            return;
        }
        if (PresentationActor(state, "Actor.SnapIntoInteraction", receiver) is { } actor)
            PresentationApplied(state, "Actor.SnapIntoInteraction", actor, state.ChargenSnapIntoInteraction(actor, target));
    }

    [PapyrusNative("Actor", "SetOutfit")]
    public static void SetOutfit(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (!state.ChargenHasPresentationHost())
        {
            UnsupportedActor(state, "Actor.SetOutfit");
            return;
        }
        var sleep = arguments.Count > 1 && arguments[1].Kind == EngineValueKind.Bool && arguments[1].Flag;
        if (PresentationActor(state, "Actor.SetOutfit", receiver) is { } actor)
            PresentationApplied(state, "Actor.SetOutfit", actor, state.ChargenSetOutfit(actor, OptionalForm(arguments, 0), sleep));
    }

    [PapyrusNative("Utility", "RandomInt", IsGlobal = true)]
    public static int RandomInt(int aiMin = 0, int aiMax = 100) => aiMax <= aiMin ? aiMin : (int)Random.Shared.NextInt64(aiMin, (long)aiMax + 1);

    [PapyrusNative("Utility", "RandomFloat", IsGlobal = true)]
    public static double RandomFloat(double afMin = 0.0, double afMax = 1.0) => double.IsFinite(afMax - afMin)
        ? afMin + Random.Shared.NextDouble() * (afMax - afMin)
        : double.IsFinite(afMin) ? afMin : 0.0;

    [PapyrusNative("Utility", "WaitMenuMode", IsGlobal = true)]
    public static void WaitMenuMode(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind is not (EngineValueKind.Float or EngineValueKind.Int))
            throw new InvalidOperationException("Utility.WaitMenuMode takes one number of seconds");
        var seconds = arguments[0].Kind == EngineValueKind.Float ? arguments[0].Real : arguments[0].Integer;
        if (!double.IsFinite(seconds) || seconds <= 0.0) return;
        throw new NativeWait(state.BeginUtilityWaitMenuMode(Events.ScriptTimers.ClampWaitSeconds(seconds)));
    }

    [PapyrusNative("Utility", "Wait", IsGlobal = true)]
    public static void Wait(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind is not (EngineValueKind.Float or EngineValueKind.Int))
            throw new InvalidOperationException("Utility.Wait takes one number of seconds");
        var seconds = arguments[0].Kind == EngineValueKind.Float ? arguments[0].Real : arguments[0].Integer;
        if (!double.IsFinite(seconds) || seconds <= 0.0) return;
        throw new NativeWait(state.BeginUtilityWait(Events.ScriptTimers.ClampWaitSeconds(seconds)));
    }

    [PapyrusNative("Utility", "WaitGameTime", IsGlobal = true)]
    public static void WaitGameTime(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind is not (EngineValueKind.Float or EngineValueKind.Int))
            throw new InvalidOperationException("Utility.WaitGameTime takes one number of game hours");
        throw new NativeWait(state.BeginGameTimeWait(arguments[0].Kind == EngineValueKind.Float ? arguments[0].Real : arguments[0].Integer));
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
    public static bool PlayAnimationAndWait(IScriptHostStateService state, PapyrusNativeContext context, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver);
        if (arguments.Count != 2 || arguments[0].Kind != EngineValueKind.String || arguments[1].Kind != EngineValueKind.String)
            throw new InvalidOperationException("the animation natives take the animation name and, for the waiting form, the event name");
        var callerIsInitializing = context.CallerScriptInstanceContext is ScriptInstance { Lifecycle: ScriptLifecycle.Initializing };
        var started = state.TryPlayAnimationAndWait(refKey, arguments[0].Text ?? string.Empty, arguments[1].Text, callerIsInitializing, out var token);
        if (token is { } waitToken) throw new NativeWait(waitToken) { Parked = caller => state.BindAnimationWait(waitToken, caller) };
        return started;
    }

    [PapyrusNative("ObjectReference", "WaitForAnimationEvent")]
    public static bool WaitForAnimationEvent(IScriptHostStateService state, PapyrusNativeContext context, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != EngineValueKind.String)
            throw new InvalidOperationException("ObjectReference.WaitForAnimationEvent takes the event name");
        var callerIsInitializing = context.CallerScriptInstanceContext is ScriptInstance { Lifecycle: ScriptLifecycle.Initializing };
        var waiting = state.TryWaitForAnimationEvent(RefKey(receiver), arguments[0].Text ?? string.Empty, callerIsInitializing, out var token);
        if (token is { } waitToken)
            throw new NativeWait(waitToken)
            {
                Refused = () => state.CancelAnimationWait(waitToken),
                Parked = caller => state.BindAnimationWait(waitToken, caller),
            };
        return waiting;
    }

    [PapyrusNative("ObjectReference", "PlaySyncedAnimationAndWaitSS")]
    public static bool PlaySyncedAnimationAndWaitSS(IScriptHostStateService state, PapyrusNativeContext context, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 5 || arguments.Where((argument, index) => index != 2).Any(argument => argument.Kind != EngineValueKind.String))
            throw new InvalidOperationException("ObjectReference.PlaySyncedAnimationAndWaitSS takes an animation, an event, a reference, an animation and an event");
        var callerIsInitializing = context.CallerScriptInstanceContext is ScriptInstance { Lifecycle: ScriptLifecycle.Initializing };
        var started = state.TryPlaySyncedAnimationAndWait(RefKey(receiver), arguments[0].Text ?? string.Empty, arguments[1].Text ?? string.Empty,
            TryResolveActorKey(state, arguments[2]), arguments[3].Text ?? string.Empty, arguments[4].Text ?? string.Empty, callerIsInitializing, out var token);
        if (token is { } waitToken) throw new NativeWait(waitToken) { Parked = caller => state.BindAnimationWait(waitToken, caller) };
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
        var numbers = arguments.Where(a => a.Kind is EngineValueKind.Int or EngineValueKind.Float).Select(a => (double)a.Real).ToArray();
        return state.BeginMessageShow(receiverIdentity, explicitText, numbers) is { } token ? throw new NativeWait(token) : -1;
    }

    private static string? PresentationActor(IScriptHostStateService state, string name, EngineValue receiver)
    {
        if (TryResolveActorKey(state, receiver) is { } actor) return actor;
        state.ChargenLog($"{name}: there is no actor to apply it to (unfilled alias or none); nothing applied");
        return null;
    }

    private static bool PresentationApplied(IScriptHostStateService state, string name, string actor, bool applied)
    {
        if (!applied) state.ChargenLog($"{name} on {actor}: the actor is not loaded; nothing applied");
        return applied;
    }

    private static string? TryResolveActorKey(IScriptHostStateService state, EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference) return null;
        var handle = value.Reference;
        if (handle.OwnerKind == nameof(PapyrusOwnerKind.QuestAlias) && string.IsNullOrEmpty(handle.RefKey))
        {
            if (!state.ChargenHasAliasResolver() || handle.Identity is not { } identity) return null;
            var colon = identity.IndexOf(':');
            var hash = identity.LastIndexOf('#');
            if (colon <= 0 || hash <= colon + 1) return null;
            if (!int.TryParse(identity.AsSpan(hash + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var aliasId))
                return null;
            return state.ChargenResolveAlias(identity.Substring(colon + 1, hash - colon - 1), aliasId);
        }
        try { return RefKey(value); }
        catch (InvalidOperationException) { return null; }
    }

    private static string? OptionalReference(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments, int index) =>
        index < arguments.Count ? TryResolveActorKey(state, arguments[index]) : null;

    private static string? OptionalForm(IReadOnlyList<EngineValue> arguments, int index)
    {
        if (index >= arguments.Count || arguments[index].Kind != EngineValueKind.Reference) return null;
        try { return FormKeyOf(arguments[index]); }
        catch (InvalidOperationException) { return null; }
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
