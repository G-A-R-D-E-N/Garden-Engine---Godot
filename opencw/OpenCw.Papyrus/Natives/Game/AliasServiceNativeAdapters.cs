using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class AliasServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ReferenceAlias", "GetReference"),
        new("ReferenceAlias", "ForceRefTo"),
        new("ReferenceAlias", "Clear"),
        new("Alias", "GetOwningQuest"),
        new("LocationAlias", "GetLocation"),
        new("LocationAlias", "ForceLocationTo"),
        new("LocationAlias", "Clear"),
        new("RefCollectionAlias", "Find"),
        new("RefCollectionAlias", "GetCount"),
        new("RefCollectionAlias", "GetAt"),
        new("RefCollectionAlias", "AddRef"),
        new("RefCollectionAlias", "RemoveRef"),
        new("RefCollectionAlias", "RemoveAll"),
    };

    [PapyrusNative("ReferenceAlias", "GetReference")]
    public static EngineRefHandle GetReference(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, alias) = AliasOf(receiver);
        return quests.ResolveAlias(quest, alias.ToString(CultureInfo.InvariantCulture)) is { } refKey
            ? quests.ResolveAliasReference(refKey)
            : EngineRefHandle.Empty;
    }

    [PapyrusNative("ReferenceAlias", "ForceRefTo")]
    public static void ForceRefTo(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue target)
    {
        var (quest, alias) = AliasOf(receiver);
        var aliasText = alias.ToString(CultureInfo.InvariantCulture);
        if (target.Kind == EngineValueKind.Reference) quests.ForceAliasToReference(quest, aliasText, RefKeyOf(target));
        else quests.ClearAlias(quest, aliasText);
    }

    [PapyrusNative("ReferenceAlias", "Clear")]
    public static void Clear(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, alias) = AliasOf(receiver);
        quests.ClearAlias(quest, alias.ToString(CultureInfo.InvariantCulture));
    }

    [PapyrusNative("Alias", "GetOwningQuest")]
    public static EngineRefHandle GetOwningQuest(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, _) = AliasOf(receiver);
        return NativeReferenceKeys.Handle(new EngineObjectReference(PapyrusOwnerId.ForForm(quest)));
    }

    [PapyrusNative("LocationAlias", "GetLocation")]
    public static EngineRefHandle GetLocation(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, alias) = AliasOf(receiver);
        if (!quests.TryGetAliasLocation(quest, alias, out var location))
            throw new InvalidOperationException($"the location of alias {alias} of quest {quest} cannot be resolved by the engine");
        return location is { Length: > 0 }
            ? NativeReferenceKeys.Handle(new EngineObjectReference(location) { ScriptType = "Location" })
            : EngineRefHandle.Empty;
    }

    [PapyrusNative("LocationAlias", "Clear")]
    public static void ClearLocation(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, alias) = AliasOf(receiver);
        quests.ClearAlias(quest, alias.ToString(CultureInfo.InvariantCulture));
    }

    [PapyrusNative("LocationAlias", "ForceLocationTo")]
    public static void ForceLocationTo(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue location)
    {
        // OnLocationChange passes its locations Form-owned; property and GetLocation values carry no owner.
        if (location.Kind == EngineValueKind.Reference
            && location.Reference is { OwnerKind: nameof(PapyrusOwnerKind.Form), IsValid: true } form)
        {
            var (quest, alias) = AliasOf(receiver);
            quests.ForceAliasToReference(quest, alias.ToString(CultureInfo.InvariantCulture), form.RefKey);
        }
        else ForceRefTo(quests, receiver, location);
    }

    [PapyrusNative("RefCollectionAlias", "Find")]
    public static int Find(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue target)
    {
        var (quest, alias) = AliasOf(receiver);
        if (OptionalRefOf(target) is not { } key) return -1;
        var members = quests.GetAliasCollectionMembers(quest, alias);
        for (var index = 0; index < members.Count; index++)
            if (FormKeyComparer.Instance.Equals(members[index], key)) return index;
        return -1;
    }

    [PapyrusNative("RefCollectionAlias", "GetCount")]
    public static int GetCount(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, alias) = AliasOf(receiver);
        return quests.GetAliasCollectionMembers(quest, alias).Count;
    }

    [PapyrusNative("RefCollectionAlias", "GetAt")]
    public static EngineRefHandle GetAt(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, int index)
    {
        var (quest, alias) = AliasOf(receiver);
        var members = quests.GetAliasCollectionMembers(quest, alias);
        return index >= 0 && index < members.Count
            ? quests.ResolveAliasReference(members[index])
            : EngineRefHandle.Empty;
    }

    [PapyrusNative("RefCollectionAlias", "AddRef")]
    public static void AddRef(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue target)
    {
        var (quest, alias) = AliasOf(receiver);
        if (OptionalRefOf(target) is { } key) quests.AddAliasCollectionMember(quest, alias, key);
    }

    [PapyrusNative("RefCollectionAlias", "RemoveRef")]
    public static void RemoveRef(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver, EngineValue target)
    {
        var (quest, alias) = AliasOf(receiver);
        if (OptionalRefOf(target) is { } key) quests.RemoveAliasCollectionMember(quest, alias, key);
    }

    [PapyrusNative("RefCollectionAlias", "RemoveAll")]
    public static void RemoveAll(IQuestSceneService quests, [PapyrusReceiver] EngineValue receiver)
    {
        var (quest, alias) = AliasOf(receiver);
        quests.ClearAliasCollection(quest, alias);
    }

    private static (string Quest, int Alias) AliasOf(EngineValue receiver)
    {
        if (receiver.Kind == EngineValueKind.Reference
            && receiver.Reference is { OwnerKind: nameof(PapyrusOwnerKind.QuestAlias), Identity: { } identity }
            && identity.StartsWith("alias:", StringComparison.Ordinal))
        {
            var hash = identity.LastIndexOf('#');
            if (hash > 6 && int.TryParse(identity.AsSpan(hash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                return (identity.Substring(6, hash - 6), id);
        }
        throw new InvalidOperationException("the receiver is not a quest alias");
    }

    private static string? OptionalRefOf(EngineValue value)
    {
        if (value.Kind == EngineValueKind.None) return null;
        if (value.Kind != EngineValueKind.Reference) throw new InvalidOperationException("the argument is not a reference");
        return RefKeyOf(value);
    }

    private static string RefKeyOf(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        var handle = value.Reference;
        if (handle.OwnerKind is { } kind)
        {
            if (kind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference) && handle.IsValid)
                return handle.RefKey;
            throw new InvalidOperationException($"the receiver owner kind {kind} is unsupported");
        }
        if (!handle.IsValid)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!handle.RefKey.Contains(':') || handle.RefKey.Contains('#'))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return handle.RefKey;
    }
}
