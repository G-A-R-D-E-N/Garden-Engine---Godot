using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class HostEventServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> UnresolvedAdopted = new HashSet<NativeId>
    {
        new("ScriptObject", "RegisterForCustomEvent"),
        new("ScriptObject", "UnregisterForCustomEvent"),
        new("ScriptObject", "SendCustomEvent"),
        new("Keyword", "SendStoryEvent"),
    };

    public static readonly IReadOnlySet<NativeId> ResolvedAdopted = new HashSet<NativeId>
    {
        new("ScriptObject", "RegisterForAnimationEvent"),
        new("Debug", "SendAnimationEvent"),
    };

    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>(UnresolvedAdopted)
    {
        new("ScriptObject", "RegisterForAnimationEvent"),
        new("Debug", "SendAnimationEvent"),
    };

    [PapyrusNative("ScriptObject", "RegisterForCustomEvent")]
    public static void RegisterForCustomEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue akSender, EngineValue asEventName)
    {
        var (script, eventName) = CustomEventRegistrationArgs(context, asEventName);
        if (akSender.Kind == EngineValueKind.None) return;
        state.RegisterCustomEvent(script, CustomEventSenderKey(akSender), eventName);
    }

    [PapyrusNative("ScriptObject", "UnregisterForCustomEvent")]
    public static void UnregisterForCustomEvent(PapyrusNativeContext context, IScriptHostStateService state, EngineValue akSender, EngineValue asEventName)
    {
        var (script, eventName) = CustomEventRegistrationArgs(context, asEventName);
        if (akSender.Kind == EngineValueKind.None) return;
        state.UnregisterCustomEvent(script, CustomEventSenderKey(akSender), eventName);
    }

    [PapyrusNative("ScriptObject", "SendCustomEvent")]
    public static void SendCustomEvent(PapyrusNativeContext context, IScriptHostStateService state, IReadOnlyList<EngineValue> arguments)
    {
        var script = Script(context);
        if (arguments.Count is < 1 or > 2 || arguments[0].Kind != EngineValueKind.String || arguments[0].Text is not { Length: > 0 } eventName)
            throw new InvalidOperationException("SendCustomEvent takes an event name and an optional argument array");
        var args = arguments.Count == 2 ? arguments[1] : EngineValue.None;
        if (!state.SendCustomEvent(script, eventName, args))
            throw new InvalidOperationException($"SendCustomEvent {eventName} was refused: {CustomEventRegistry.Capacity} custom events are already queued");
    }

    [PapyrusNative("ScriptObject", "RegisterForAnimationEvent")]
    public static bool RegisterForAnimationEvent(IScriptHostStateService state, PapyrusNativeContext context, EngineValue sender, EngineValue eventName)
    {
        if (sender.Kind != EngineValueKind.Reference || eventName.Kind != EngineValueKind.String)
            throw new InvalidOperationException("the animation event natives take a sender reference and an event name");
        var script = Script(context);
        var sourceKey = AnimationSourceKey(sender.Reference);
        return state.RegisterAnimationEvent(script, sender.Reference, sourceKey, eventName.Text ?? "");
    }

    [PapyrusNative("Debug", "SendAnimationEvent", IsGlobal = true)]
    public static void SendAnimationEvent(IScriptHostStateService state, EngineValue sender, EngineValue eventName)
    {
        if (sender.Kind != EngineValueKind.Reference || eventName.Kind != EngineValueKind.String)
            return;
        var sourceKey = AnimationSourceKey(sender.Reference);
        if (!string.IsNullOrWhiteSpace(eventName.Text))
            state.SendAnimationEvent(sourceKey, eventName.Text);
    }

    [PapyrusNative("Keyword", "SendStoryEvent")]
    public static void SendStoryEvent(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 5
            || !IsStoryEventObject(arguments[0])
            || !IsStoryEventObject(arguments[1])
            || !IsStoryEventObject(arguments[2])
            || arguments[3].Kind != EngineValueKind.Int
            || arguments[4].Kind != EngineValueKind.Int)
            throw new InvalidOperationException("Keyword.SendStoryEvent takes a location, two references, and two integers");
        state.SendStoryEvent(KeywordKey(receiver), arguments);
    }

    private static object Script(PapyrusNativeContext context) =>
        context.ScriptInstanceContext ?? throw new InvalidOperationException("the receiver is not an attached script");

    private static (object Script, string EventName) CustomEventRegistrationArgs(PapyrusNativeContext context, EngineValue asEventName)
    {
        if (context.ScriptInstanceContext is not { } script
            || asEventName.Kind != EngineValueKind.String
            || asEventName.Text is not { Length: > 0 } eventName)
            throw new InvalidOperationException("a custom event registration takes a sender and an event name");
        return (script, eventName);
    }

    private static string CustomEventSenderKey(EngineValue sender)
    {
        if (sender.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the custom event sender must be an object with an identity");
        var handle = sender.Reference;
        if (handle.OwnerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.Form))
            return handle.RefKey;
        if (handle.OwnerKind is not null)
            return handle.Identity ?? throw new InvalidOperationException("the custom event sender must be an object with an identity");
        if (handle.IsValid)
            return handle.RefKey;
        throw new InvalidOperationException("the custom event sender must be an object with an identity");
    }

    private static string AnimationSourceKey(EngineRefHandle sender)
    {
        var key = sender.RefKey;
        if (sender.FormOwner == true) throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        if (sender.FormOwner == false) return key;
        if (key == "player") return SceneRuntime.PlayerRefKey;
        if (!key.Contains(':') || key.Contains('#')) throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    private static bool IsStoryEventObject(EngineValue value) =>
        value.Kind == EngineValueKind.None
        || (value.Kind == EngineValueKind.Reference && (value.Reference.IsValid || value.Reference.OwnerKind is not null));

    private static string KeywordKey(EngineValue receiver)
    {
        if (receiver.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        var handle = receiver.Reference;
        if (handle.IsValid) return handle.RefKey;
        if (handle.OwnerKind is { } kind)
            throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key");
        throw new InvalidOperationException("the receiver is not an object reference");
    }
}
