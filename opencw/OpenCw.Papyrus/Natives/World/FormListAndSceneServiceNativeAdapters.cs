using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class FormListAndSceneServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("FormList", "AddForm"),
        new("FormList", "Find"),
        new("FormList", "HasForm"),
        new("FormList", "RemoveAddedForm"),
        new("Scene", "Start"),
        new("Scene", "ForceStart"),
    };

    [PapyrusNative("FormList", "AddForm")]
    public static void AddForm(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue form)
    {
        var list = Key(receiver, "FormList.AddForm");
        if (FormArgument(form, "FormList.AddForm") is { } formKey)
            state.FormListAdd(list, formKey);
    }

    [PapyrusNative("FormList", "Find")]
    public static int Find(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue form)
    {
        var list = Key(receiver, "FormList.Find");
        return FormArgument(form, "FormList.Find") is { } formKey ? state.FormListFind(list, formKey) : -1;
    }

    [PapyrusNative("FormList", "HasForm")]
    public static bool HasForm(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue form)
    {
        var list = Key(receiver, "FormList.HasForm");
        return FormArgument(form, "FormList.HasForm") is { } formKey && state.FormListHas(list, formKey);
    }

    [PapyrusNative("FormList", "RemoveAddedForm")]
    public static void RemoveAddedForm(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue form)
    {
        var list = Key(receiver, "FormList.RemoveAddedForm");
        if (FormArgument(form, "FormList.RemoveAddedForm") is { } formKey)
            state.FormListRemoveAdded(list, formKey);
    }

    [PapyrusNative("Scene", "Start")]
    public static void StartScene(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.StartScene(SceneKey(receiver, "Scene.Start"));

    [PapyrusNative("Scene", "ForceStart")]
    public static void ForceStartScene(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver) =>
        quests.StartScene(SceneKey(receiver, "Scene.ForceStart"));

    private static string SceneKey(EngineValue receiver, string operation)
    {
        var key = Key(receiver, operation);
        return receiver.Reference.FormOwner switch
        {
            true => key,
            false => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the receiver owner is not a form", RefusalReason.InvalidArgument),
            null => key.Contains(':') && !key.Contains('#')
                ? key
                : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                    "the receiver identity is not a form key", RefusalReason.InvalidArgument),
        };
    }

    private static string Key(EngineValue receiver, string operation) =>
        receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsValid && !string.IsNullOrWhiteSpace(receiver.Reference.RefKey)
            ? receiver.Reference.RefKey
            : throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
                "the receiver is not a form", RefusalReason.InvalidArgument);

    private static string? FormArgument(EngineValue form, string operation) => form.Kind switch
    {
        EngineValueKind.None => null,
        EngineValueKind.Reference when form.Reference.IsValid && !string.IsNullOrWhiteSpace(form.Reference.RefKey) => form.Reference.RefKey,
        EngineValueKind.Reference when !form.Reference.IsValid => null,
        _ => throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation,
            "the argument is not a form", RefusalReason.InvalidArgument),
    };
}
