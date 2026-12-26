using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class AliasDataNativeAdapters
{
    /* Invariant: the live scene host registers itself per quest scene service. */
    public static readonly ConditionalWeakTable<IQuestSceneService, IQuestAliasDataOwner> Owners = new();

    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ReferenceAlias", "ApplyToRef"),
        new("ReferenceAlias", "RemoveFromRef"),
        new("ObjectReference", "AddTextReplacementData"),
    };

    [PapyrusNative("ReferenceAlias", "ApplyToRef")]
    public static void ApplyToRef(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue target) =>
        Change(quests, receiver, target, true);

    [PapyrusNative("ReferenceAlias", "RemoveFromRef")]
    public static void RemoveFromRef(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue target) =>
        Change(quests, receiver, target, false);

    [PapyrusNative("ObjectReference", "AddTextReplacementData")]
    public static void AddTextReplacementData(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, string asTokenLabel,
        EngineValue akForm)
    {
        if (akForm.Kind == EngineValueKind.None || string.IsNullOrWhiteSpace(asTokenLabel)) return;
        if (akForm.Kind == EngineValueKind.Reference && string.IsNullOrEmpty(akForm.Reference.RefKey)) return;
        var form = akForm.Kind == EngineValueKind.Reference ? akForm.Reference.RefKey : null;
        if (string.IsNullOrWhiteSpace(form) || !form.Contains(':') || form.Contains('#'))
            throw new InvalidOperationException("the text replacement value is not a form");
        Owner(quests).SetTextData(ActorServiceNativeKeys.RefKey(receiver), asTokenLabel, form);
    }

    private static IQuestAliasDataOwner Owner(IQuestSceneService quests) =>
        Owners.TryGetValue(quests, out var owner) ? owner : throw new InvalidOperationException("no scene host owns the quest alias data");

    private static void Change(IQuestSceneService quests, EngineValue receiver, EngineValue target, bool apply)
    {
        if (target.Kind == EngineValueKind.None) return;
        var alias = receiver.Kind == EngineValueKind.Reference && receiver.Reference.IsQuestAlias ? receiver.Reference.Identity! : string.Empty;
        var hash = alias.LastIndexOf('#');
        if (hash <= 6 || !int.TryParse(alias.AsSpan(hash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            throw new InvalidOperationException("the receiver is not a quest alias");
        Owner(quests).ChangeAliasData(alias.Substring(6, hash - 6), id, ActorServiceNativeKeys.RefKey(target), apply);
    }
}
