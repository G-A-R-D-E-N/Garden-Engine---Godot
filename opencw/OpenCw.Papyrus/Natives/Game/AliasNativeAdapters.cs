namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;


public sealed class AliasNativeAdapters(IScriptHost host, EvidenceGate gate, QuestAliasResolver aliases, IAliasReferenceHost referenceHost)
{
    public AliasNativeAdapters(IScriptHost host, EvidenceGate gate, QuestAliasResolver aliases, Func<string, EngineObjectReference?> reference)
        : this(host, gate, aliases, new AliasReferenceCallbacks(reference)) { }

    public const string SystemKey = "system.quest_alias";

    public IAliasLocationSource? Locations { get; init; }

    public AdapterReport Bind()
    {
        gate.Gate(SystemKey);
        var outcomes = new List<AdapterOutcome>
        {
            Register("ReferenceAlias", "GetReference", Get),
            Register("ReferenceAlias", "ForceRefTo", ForceRefTo),
            Register("ReferenceAlias", "Clear", Clear),
            Register("Alias", "GetOwningQuest", GetOwningQuest),
        };
        if (Locations is not null)
        {
            outcomes.Add(Register("LocationAlias", "GetLocation", GetLocation));
            outcomes.Add(Register("LocationAlias", "ForceLocationTo", ForceLocationTo));
        }
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private AdapterOutcome Register(string script, string function, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> handler)
    {
        var native = new NativeId(script, function);
        var family = new GameplayNativeFamily("quest-alias", "Garden.Quest", SystemKey, native);
        return host.TryRegisterNative(native, handler, NativeTargetKind.EngineObject)
            ? new AdapterOutcome(family, AdapterState.Bound, "bound to the quest alias resolver")
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
    }

    private static (string Quest, int Alias) AliasOf(PapyrusValue receiver)
    {
        if (receiver.Reference is EngineObjectReference { Owner: { Kind: PapyrusOwnerKind.QuestAlias } owner} && int.TryParse(owner.Discriminator, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            return (owner.BaseFormKey, id);
        throw new InvalidOperationException("the receiver is not a quest alias");
    }

    private PapyrusValue Get(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        return aliases.Resolve(quest, alias) is { } refKey && referenceHost.ResolveReference(refKey) is { } value ? PapyrusValue.FromObject(value) : PapyrusValue.None;
    }

    private PapyrusValue ForceRefTo(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        if (arguments.Count != 1) throw new InvalidOperationException("ForceRefTo takes one reference");
        if (arguments[0].Kind == PapyrusValueKind.Object) aliases.ForceRefTo(quest, alias, EnableNativeAdapters.RefKey(arguments[0]));
        else aliases.Clear(quest, alias);
        return PapyrusValue.None;
    }

    private PapyrusValue ForceLocationTo(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Reference is not EngineObjectReference { Owner: { Kind: PapyrusOwnerKind.Form } form })
            return ForceRefTo(receiver, arguments);
        var (quest, alias) = AliasOf(receiver);
        aliases.ForceRefTo(quest, alias, form.BaseFormKey);
        return PapyrusValue.None;
    }

    private PapyrusValue Clear(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        aliases.Clear(quest, alias);
        return PapyrusValue.None;
    }

    private PapyrusValue GetOwningQuest(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("Alias.GetOwningQuest takes no arguments");
        var (quest, _) = AliasOf(receiver);
        return PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForForm(quest)));
    }

    private PapyrusValue GetLocation(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("LocationAlias.GetLocation takes no arguments");
        var (quest, alias) = AliasOf(receiver);
        if (!aliases.TryForced(quest, alias, out var location) && !Locations!.TryLocationOfAlias(quest, alias, out location))
            throw new InvalidOperationException($"the location of alias {alias} of quest {quest} cannot be resolved by the engine");
        return location is { Length: > 0 }
            ? PapyrusValue.FromObject(new EngineObjectReference(location) { ScriptType = "Location" })
            : PapyrusValue.None;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;


public sealed class CollectionAliasNativeAdapters(IScriptHost host, EvidenceGate gate, QuestAliasResolver aliases, IAliasReferenceHost referenceHost)
{
    public CollectionAliasNativeAdapters(IScriptHost host, EvidenceGate gate, QuestAliasResolver aliases, Func<string, EngineObjectReference?> reference)
        : this(host, gate, aliases, new AliasReferenceCallbacks(reference)) { }

    private const string Script = "RefCollectionAlias";

    public AdapterReport Bind()
    {
        gate.Gate(AliasNativeAdapters.SystemKey);
        var outcomes = new List<AdapterOutcome>
        {
            Register("Find", Find),
            Register("GetCount", GetCount),
            Register("GetAt", GetAt),
            Register("AddRef", AddRef),
            Register("RemoveRef", RemoveRef),
            Register("RemoveAll", RemoveAll),
        };
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private AdapterOutcome Register(string function, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> handler)
    {
        var native = new NativeId(Script, function);
        var family = new GameplayNativeFamily("quest-alias", "Garden.Quest", AliasNativeAdapters.SystemKey, native);
        return host.TryRegisterNative(native, handler, NativeTargetKind.EngineObject)
            ? new AdapterOutcome(family, AdapterState.Bound, "bound to the references added to the collection; a collection filled by conditions starts empty")
            : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved");
    }

    private static (string Quest, int Alias) AliasOf(PapyrusValue receiver)
    {
        if (receiver.Reference is EngineObjectReference { Owner: { Kind: PapyrusOwnerKind.QuestAlias } owner } && int.TryParse(owner.Discriminator, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            return (owner.BaseFormKey, id);
        throw new InvalidOperationException("the receiver is not a quest alias");
    }

    private static void Arity(IReadOnlyList<PapyrusValue> arguments, int count)
    {
        if (arguments.Count != count) throw new InvalidOperationException("the native has the wrong arguments");
    }

    private static string? RefOf(PapyrusValue value)
    {
        if (value.Kind == PapyrusValueKind.None || value.Kind == PapyrusValueKind.Object && value.Reference is null) return null;
        if (value.Kind != PapyrusValueKind.Object) throw new InvalidOperationException("the argument is not a reference");
        return EnableNativeAdapters.RefKey(value);
    }

    private PapyrusValue Find(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        Arity(arguments, 1);
        if (RefOf(arguments[0]) is not { } key) return PapyrusValue.FromInt(-1);
        var members = aliases.Members(quest, alias);
        for (var index = 0; index < members.Count; index++)
            if (FormKeyComparer.Instance.Equals(members[index], key)) return PapyrusValue.FromInt(index);
        return PapyrusValue.FromInt(-1);
    }

    private PapyrusValue GetCount(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        Arity(arguments, 0);
        return PapyrusValue.FromInt(aliases.Members(quest, alias).Count);
    }

    private PapyrusValue GetAt(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        Arity(arguments, 1);
        if (arguments[0].Kind != PapyrusValueKind.Int) throw new InvalidOperationException("the index is not an integer");
        var members = aliases.Members(quest, alias);
        var index = arguments[0].Integer;
        return index >= 0 && index < members.Count && referenceHost.ResolveReference(members[(int)index]) is { } value ? PapyrusValue.FromObject(value) : PapyrusValue.None;
    }

    private PapyrusValue AddRef(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        Arity(arguments, 1);
        if (RefOf(arguments[0]) is { } key) aliases.AddMember(quest, alias, key);
        return PapyrusValue.None;
    }

    private PapyrusValue RemoveRef(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        Arity(arguments, 1);
        if (RefOf(arguments[0]) is { } key) aliases.RemoveMember(quest, alias, key);
        return PapyrusValue.None;
    }

    private PapyrusValue RemoveAll(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (quest, alias) = AliasOf(receiver);
        Arity(arguments, 0);
        aliases.ClearMembers(quest, alias);
        return PapyrusValue.None;
    }
}
}
