using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Lists;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IObjectStateNativeHost
{
    bool CanSetLocked { get; }
    bool CanReadLocked { get; }
    bool CanSetLockLevel { get; }
    bool CanReadLockLevel { get; }
    bool CanSetActivateTextOverride { get; }
    bool CanPlayGamebryoAnimation { get; }
    bool CanSetFactionRelation { get; }
    void SetLocked(string key, bool locked, bool asOwner);
    bool IsLocked(string key);
    void SetLockLevel(string key, int level);
    int GetLockLevel(string key);
    void SetActivateTextOverride(string key, string? message);
    bool PlayGamebryoAnimation(string key, string animation, bool startOver, double ease);
    void SetFactionRelation(string left, string right, string relation, bool selfFlag, bool otherFlag);
}

public sealed class ObjectStateHostCallbacks : IObjectStateNativeHost
{
    public Action<string, bool, bool>? SetLocked { get; init; }
    public Func<string, bool>? IsLocked { get; init; }
    public Action<string, int>? SetLockLevel { get; init; }
    public Func<string, int>? GetLockLevel { get; init; }
    public Action<string, string?>? SetActivateTextOverride { get; init; }
    public Func<string, string, bool, double, bool>? PlayGamebryoAnimation { get; init; }
    public Action<string, string, string, bool, bool>? SetFactionRelation { get; init; }

    bool IObjectStateNativeHost.CanSetLocked => SetLocked is not null;
    bool IObjectStateNativeHost.CanReadLocked => IsLocked is not null;
    bool IObjectStateNativeHost.CanSetLockLevel => SetLockLevel is not null;
    bool IObjectStateNativeHost.CanReadLockLevel => GetLockLevel is not null;
    bool IObjectStateNativeHost.CanSetActivateTextOverride => SetActivateTextOverride is not null;
    bool IObjectStateNativeHost.CanPlayGamebryoAnimation => PlayGamebryoAnimation is not null;
    bool IObjectStateNativeHost.CanSetFactionRelation => SetFactionRelation is not null;
    void IObjectStateNativeHost.SetLocked(string key, bool locked, bool asOwner) => SetLocked!(key, locked, asOwner);
    bool IObjectStateNativeHost.IsLocked(string key) => IsLocked!(key);
    void IObjectStateNativeHost.SetLockLevel(string key, int level) => SetLockLevel!(key, level);
    int IObjectStateNativeHost.GetLockLevel(string key) => GetLockLevel!(key);
    void IObjectStateNativeHost.SetActivateTextOverride(string key, string? message) => SetActivateTextOverride!(key, message);
    bool IObjectStateNativeHost.PlayGamebryoAnimation(string key, string animation, bool startOver, double ease) => PlayGamebryoAnimation!(key, animation, startOver, ease);
    void IObjectStateNativeHost.SetFactionRelation(string left, string right, string relation, bool selfFlag, bool otherFlag) => SetFactionRelation!(left, right, relation, selfFlag, otherFlag);
}

public sealed class ObjectStateNativeAdapters(IScriptHost host, EvidenceGate gate, IObjectStateNativeHost callbacks, Action<string> log)
{
    public const string SystemKey = ActivationNativeAdapters.SystemKey;

    private static GameplayNativeFamily Family(string script, string name) =>
        new("activation", "Garden.Interaction", SystemKey, new NativeId(script, name));

    public AdapterReport Bind()
    {
        gate.Gate(SystemKey);
        var natives = new (GameplayNativeFamily Family, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Handler, string? Missing)[]
        {
            (Family("ObjectReference", "Lock"), Lock, !callbacks.CanSetLocked ? "lock state writer" : null),
            (Family("ObjectReference", "IsLocked"), IsLocked, !callbacks.CanReadLocked ? "lock state reader" : null),
            (Family("ObjectReference", "SetLockLevel"), SetLockLevel, !callbacks.CanSetLockLevel ? "lock level writer" : null),
            (Family("ObjectReference", "GetLockLevel"), GetLockLevel, !callbacks.CanReadLockLevel ? "lock level reader" : null),
            (Family("ObjectReference", "SetActivateTextOverride"), SetActivateTextOverride, !callbacks.CanSetActivateTextOverride ? "activation prompt override" : null),
            (Family("ObjectReference", "PlayGamebryoAnimation"), PlayGamebryoAnimation, !callbacks.CanPlayGamebryoAnimation ? "legacy animation player" : null),
            (Family("Faction", "SetEnemy"), (receiver, arguments) => SetRelation(receiver, arguments, "enemy"), !callbacks.CanSetFactionRelation ? "faction relation store" : null),
            (Family("Faction", "SetAlly"), (receiver, arguments) => SetRelation(receiver, arguments, "ally"), !callbacks.CanSetFactionRelation ? "faction relation store" : null),
        };
        var outcomes = new List<AdapterOutcome>();
        foreach (var (family, handler, missing) in natives)
        {
            var message = $"{family.Native} is not supported: Garden has no {missing} connected";
            var effective = missing is null ? handler : Refuse(message);
            var registered = host.TryRegisterNative(family.Native, effective, NativeTargetKind.EngineObject);
            outcomes.Add(!registered
                ? new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved")
                : missing is null
                    ? new AdapterOutcome(family, AdapterState.Bound, "bound to the receiver's Garden reference")
                    : new AdapterOutcome(family, AdapterState.Unsupported, message));
        }
        var bound = outcomes.Count(outcome => outcome.State == AdapterState.Bound);
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Refuse(string message) => (receiver, arguments) =>
    {
        log(message);
        throw new InvalidOperationException(message);
    };

    private static bool IsNone(PapyrusValue value) =>
        value.Kind == PapyrusValueKind.None || (value.Kind == PapyrusValueKind.Object && value.Reference is null);

    private PapyrusValue Lock(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count > 2 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Lock takes up to two bool arguments");
        callbacks.SetLocked(refKey, arguments.Count < 1 || arguments[0].Flag, arguments.Count > 1 && arguments[1].Flag);
        return PapyrusValue.None;
    }

    private PapyrusValue IsLocked(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count != 0) throw new InvalidOperationException("IsLocked takes no arguments");
        return PapyrusValue.FromBool(callbacks.IsLocked(refKey));
    }

    private PapyrusValue GetLockLevel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count != 0) throw new InvalidOperationException("GetLockLevel takes no arguments");
        return PapyrusValue.FromInt(callbacks.GetLockLevel(refKey));
    }

    private PapyrusValue SetLockLevel(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("SetLockLevel takes one int argument");
        var level = (int)Math.Clamp(arguments[0].Integer, int.MinValue, int.MaxValue);
        callbacks.SetLockLevel(refKey, level);
        return PapyrusValue.None;
    }

    private PapyrusValue SetActivateTextOverride(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count != 1) throw new InvalidOperationException("SetActivateTextOverride takes one message argument");
        if (IsNone(arguments[0])) callbacks.SetActivateTextOverride(refKey, null);
        else if (arguments[0].Kind == PapyrusValueKind.Object && arguments[0].Reference is EngineObjectReference)
            callbacks.SetActivateTextOverride(refKey, EnableNativeAdapters.ObjectKey(arguments[0]));
        else throw new InvalidOperationException("SetActivateTextOverride takes a Message form or None");
        return PapyrusValue.None;
    }

    private PapyrusValue PlayGamebryoAnimation(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count is < 1 or > 3 || arguments[0].Kind != PapyrusValueKind.String
            || (arguments.Count > 1 && arguments[1].Kind != PapyrusValueKind.Bool)
            || (arguments.Count > 2 && arguments[2].Kind is not (PapyrusValueKind.Float or PapyrusValueKind.Int)))
            throw new InvalidOperationException("PlayGamebryoAnimation takes an animation name, an optional bool, and an optional ease-in time");
        var startOver = arguments.Count > 1 && arguments[1].Flag;
        var ease = arguments.Count > 2 ? (arguments[2].Kind == PapyrusValueKind.Float ? arguments[2].Real : arguments[2].Integer) : 0.0;
        return PapyrusValue.FromBool(callbacks.PlayGamebryoAnimation(refKey, arguments[0].Text ?? "", startOver, ease));
    }

    private PapyrusValue SetRelation(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, string relation)
    {
        if (arguments.Count is < 1 or > 3
            || (arguments.Count > 1 && arguments[1].Kind != PapyrusValueKind.Bool)
            || (arguments.Count > 2 && arguments[2].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException($"Faction.{relation} takes a target faction and up to two bools");
        var left = FactionNativeAdapters.FactionKey(receiver);
        var selfFlag = arguments.Count > 1 && arguments[1].Flag;
        var otherFlag = arguments.Count > 2 && arguments[2].Flag;
        callbacks.SetFactionRelation(left, FactionNativeAdapters.FactionKey(arguments[0]), relation, selfFlag, otherFlag);
        return PapyrusValue.None;
    }
}

public sealed class FormListNativeAdapters(IScriptHost host, EvidenceGate gate, FormListRuntime lists, LeveledListRuntime leveled,
    Action<string> log, Func<string, string?>? scriptTypeOf = null)
{
    public const string SystemKey = "system.formlists";

    private readonly Dictionary<string, PapyrusValue> _seen = new(StringComparer.OrdinalIgnoreCase);

    private static GameplayNativeFamily Family(string script, string name) =>
        NativeBinding.Family("formlist", SystemKey, script, name);

    public AdapterReport Bind(bool includeLeveled = false)
    {
        _ = leveled;
        _ = includeLeveled;
        return NativeBinding.Bind(host, gate, SystemKey, "bound to the script-added form ledger over the Radicle base list",
            NativeTargetKind.EngineObject, null,
            new NativeBinding.Native(Family("FormList", "AddForm"), AddForm),
            new NativeBinding.Native(Family("FormList", "Find"), Find),
            new NativeBinding.Native(Family("FormList", "GetAt"), GetAt),
            new NativeBinding.Native(Family("FormList", "GetSize"), GetSize),
            new NativeBinding.Native(Family("FormList", "HasForm"), HasForm),
            new NativeBinding.Native(Family("FormList", "RemoveAddedForm"), RemoveAddedForm),
            new NativeBinding.Native(Family("FormList", "Revert"), RevertFormList));
    }

    internal static string FormKey(PapyrusValue value, string what)
    {
        if (value.Kind == PapyrusValueKind.Object && value.Reference is ScriptInstance { Owner: { } owner })
            return owner.Kind == PapyrusOwnerKind.Form ? owner.BaseFormKey : owner.Discriminator;
        return value.Kind == PapyrusValueKind.Object && value.Reference is EngineObjectReference
            ? EnableNativeAdapters.ObjectKey(value)
            : throw new InvalidOperationException($"{what} is not a form");
    }

    private string? Argument(IReadOnlyList<PapyrusValue> arguments, int index, string native)
    {
        if (arguments.Count <= index) throw new InvalidOperationException($"{native} is missing its form argument");
        var value = arguments[index];
        if (value.Kind == PapyrusValueKind.None || (value.Kind == PapyrusValueKind.Object && value.Reference is null)) return null;
        var key = FormKey(value, $"the {native} argument");
        if (RuntimeFormKey.Normalize(key) is { } normalized && value.Reference is EngineObjectReference && _seen.Count < FormListRuntime.MaxLists * 4)
            _seen.TryAdd(normalized, value);
        return key;
    }

    private PapyrusValue AsForm(string? key)
    {
        if (key is null) return PapyrusValue.None;
        if (_seen.TryGetValue(key, out var seen)) return seen;
        return PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = scriptTypeOf?.Invoke(key) });
    }

    private string ListOf(PapyrusValue receiver, string native)
    {
        var key = FormKey(receiver, $"the {native} receiver");
        if (!lists.IsFormList(key)) log($"FormList.{native} on {key}: Radicle has no FormList with that key");
        return key;
    }

    private PapyrusValue AddForm(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var list = ListOf(receiver, "AddForm");
        if (Argument(arguments, 0, "FormList.AddForm") is not { } form)
        {
            log($"FormList.AddForm on {list}: None is not added");
            return PapyrusValue.None;
        }
        if (!lists.AddForm(list, form)) log($"FormList.AddForm on {list}: {form} was not added (already present, not a form list, or the ledger is full)");
        return PapyrusValue.None;
    }

    private PapyrusValue Find(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var list = ListOf(receiver, "Find");
        return PapyrusValue.FromInt(Argument(arguments, 0, "FormList.Find") is { } form ? lists.Find(list, form) : -1);
    }

    private PapyrusValue GetAt(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var list = ListOf(receiver, "GetAt");
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Int) throw new InvalidOperationException("FormList.GetAt takes one int index");
        var index = arguments[0].Integer;
        return index is < int.MinValue or > int.MaxValue ? PapyrusValue.None : AsForm(lists.At(list, (int)index));
    }

    private PapyrusValue GetSize(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("FormList.GetSize takes no arguments");
        return PapyrusValue.FromInt(lists.Size(ListOf(receiver, "GetSize")));
    }

    private PapyrusValue HasForm(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var list = ListOf(receiver, "HasForm");
        return PapyrusValue.FromBool(Argument(arguments, 0, "FormList.HasForm") is { } form && lists.HasForm(list, form));
    }

    private PapyrusValue RemoveAddedForm(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var list = ListOf(receiver, "RemoveAddedForm");
        if (Argument(arguments, 0, "FormList.RemoveAddedForm") is { } form && !lists.RemoveAddedForm(list, form))
            log($"FormList.RemoveAddedForm on {list}: {form} was not script-added, so nothing was removed");
        return PapyrusValue.None;
    }

    private PapyrusValue RevertFormList(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("FormList.Revert takes no arguments");
        lists.Revert(ListOf(receiver, "Revert"));
        return PapyrusValue.None;
    }
}
