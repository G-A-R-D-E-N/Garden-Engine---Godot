namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IReferenceInventoryAccess
{
    bool TryAddItem(string refKey, string itemKey, int count);

    bool TryAddItem(string refKey, string itemKey, int count, object? state) => TryAddItem(refKey, itemKey, count);

    int Count(string refKey, string? itemKey);

    int MoveItems(string refKey, string? toRefKey, string? itemKey, int count);

    IReadOnlyList<(string Item, int Count)> Held(string refKey);

    (string Holder, string Item, int Count)? ReferenceHolding(string itemRefKey) => null;

    IReadOnlyList<(string Item, object? State, int Count)>? EntriesOf(string refKey) => null;

    bool ReplaceEntryState(string refKey, string itemKey, object? fromState, object? toState) => false;

    IReadOnlyList<string> ReferencesIn(string refKey) => Array.Empty<string>();

    void HoldReference(string itemRefKey, (string Holder, string Item, int Count)? held)
    {
    }
}

public sealed class InventoryNativeAdapters(IScriptHost host, EvidenceGate gate, IReferenceInventoryAccess access,
    ReferenceItemEvents? events = null, ActorEquipment? equipment = null, ObjectModStack? mods = null)
{
    public const string SystemKey = "system.refinventory";
    public static readonly GameplayNativeFamily AddFamily = Family("AddItem");
    public static readonly GameplayNativeFamily RemoveFamily = Family("RemoveItem");
    public static readonly GameplayNativeFamily RemoveAllFamily = Family("RemoveAllItems");
    public static readonly GameplayNativeFamily CountFamily = Family("GetItemCount");

    public int Unapplied { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the reference's Garden inventory",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(AddFamily, Add), new NativeBinding.Native(RemoveFamily, Remove),
        new NativeBinding.Native(RemoveAllFamily, RemoveAll), new NativeBinding.Native(CountFamily, Count));

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("refinventory", SystemKey, "ObjectReference", name);

    internal static string? FormKey(PapyrusValue value)
    {
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference reference) return null;
        var key = reference.Identity;
        if (reference.Owner is { } owner)
        {
            if (owner.Kind != PapyrusOwnerKind.Form) return null;
            key = owner.BaseFormKey;
        }
        return string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#') ? null : key;
    }

    internal static string? RefKey(PapyrusValue value)
    {
        try { return EnableNativeAdapters.RefKey(value); }
        catch (InvalidOperationException) { return null; }
    }

    internal static PapyrusValue? Argument(IReadOnlyList<PapyrusValue> arguments, int at, int most, PapyrusValueKind kind)
    {
        if (arguments.Count > most) throw new InvalidOperationException("the native has an extra argument");
        if (at >= arguments.Count) return null;
        var value = arguments[at];
        if (kind == PapyrusValueKind.Object && (value.Kind == PapyrusValueKind.None || value is { Kind: PapyrusValueKind.Object, Reference: null })) return null;
        if (value.Kind != kind) throw new InvalidOperationException("the native has an argument of the wrong type");
        return value;
    }

    private static int CountArgument(IReadOnlyList<PapyrusValue> arguments, int most) =>
        Argument(arguments, 1, most, PapyrusValueKind.Int) is { } count ? (int)Math.Clamp(count.Integer, int.MinValue, int.MaxValue) : 1;

    private PapyrusValue Add(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var item = Argument(arguments, 0, 3, PapyrusValueKind.Object) is { } form ? FormKey(form) : null;
        var count = CountArgument(arguments, 3);
        Argument(arguments, 2, 3, PapyrusValueKind.Bool);
        if (item is null || count <= 0 || RefKey(receiver) is not { } refKey || !access.TryAddItem(refKey, item, count)) Unapplied++;
        else events?.ItemAdded(refKey, item, count, null);
        return PapyrusValue.None;
    }

    private PapyrusValue Remove(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var item = Argument(arguments, 0, 4, PapyrusValueKind.Object) is { } form ? FormKey(form) : null;
        var count = CountArgument(arguments, 4);
        Argument(arguments, 2, 4, PapyrusValueKind.Bool);
        var other = Argument(arguments, 3, 4, PapyrusValueKind.Object);
        if (item is null || count <= 0 || RefKey(receiver) is not { } refKey || !Moved(refKey, other, item, count)) Unapplied++;
        return PapyrusValue.None;
    }

    private PapyrusValue RemoveAll(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var other = Argument(arguments, 0, 2, PapyrusValueKind.Object);
        Argument(arguments, 1, 2, PapyrusValueKind.Bool);
        if (RefKey(receiver) is not { } refKey || !Moved(refKey, other, null, int.MaxValue)) Unapplied++;
        return PapyrusValue.None;
    }

    private bool Moved(string refKey, PapyrusValue? other, string? item, int count)
    {
        string? to = null;
        if (other is { } target && (to = RefKey(target)) is null) return false;
        var before = item is null ? access.Held(refKey) : new[] { (item, access.Count(refKey, item)) };
        var moved = access.MoveItems(refKey, to, item, count);
        if (moved <= 0) return false;
        Transferred(refKey, to, item is null ? before : new[] { (item, moved) });
        return true;
    }

    private void Transferred(string refKey, string? to, IEnumerable<(string Item, int Count)> moved)
    {
        foreach (var (item, count) in moved)
        {
            if (count <= 0) continue;
            events?.ItemRemoved(refKey, item, count, to);
            if (to is not null) events?.ItemAdded(to, item, count, refKey);
            if (access.Count(refKey, item) == 0) mods?.MoveItem(refKey, to, item);
        }
        if (equipment is null) return;
        foreach (var gone in equipment.Reconcile(refKey, item => access.Count(refKey, item)))
            events?.ItemUnequipped(refKey, gone);
    }

    private PapyrusValue Count(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var form = Argument(arguments, 0, 1, PapyrusValueKind.Object);
        var item = form is { } value ? FormKey(value) : null;
        if ((form is not null && item is null) || RefKey(receiver) is not { } refKey) return PapyrusValue.FromInt(0);
        return PapyrusValue.FromInt(access.Count(refKey, item));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed record KeywordChange(string Reference, string Keyword, bool Present);

public sealed class KeywordOverlay
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentDictionary<string, bool>> _changes = new(StringComparer.OrdinalIgnoreCase);

    /* Invariant: a granted keyword wins over a script change, and is never captured into the save. */
    public Func<string, string, bool>? Granted { get; set; }

    public void Set(string form, string keyword, bool present) =>
        _changes.GetOrAdd(form, _ => new(StringComparer.OrdinalIgnoreCase))[keyword] = present;

    public bool? Changed(string form, string keyword) =>
        Granted?.Invoke(form, keyword) == true ? true :
        _changes.TryGetValue(form, out var forForm) && forForm.TryGetValue(keyword, out var present) ? present : null;

    public void Reset(string form, string keyword)
    {
        if (_changes.TryGetValue(form, out var forForm)) forForm.TryRemove(keyword, out _);
    }

    public IReadOnlyList<KeywordChange> Capture() => _changes
        .SelectMany(form => form.Value.Select(change => new KeywordChange(form.Key, change.Key, change.Value)))
        .OrderBy(change => change.Reference, StringComparer.Ordinal).ThenBy(change => change.Keyword, StringComparer.Ordinal)
        .ToArray();

    public void Restore(IEnumerable<KeywordChange> changes)
    {
        Clear();
        foreach (var change in changes) Set(change.Reference, change.Keyword, change.Present);
    }

    public void Clear() => _changes.Clear();
}

public sealed class KeywordNativeAdapters(IScriptHost host, EvidenceGate gate, KeywordOverlay overlay, Func<string, IReadOnlyCollection<string>?> recordKeywords, Func<string, IReadOnlyList<string>>? listMembers = null, Action<string, IReadOnlyList<PapyrusValue>>? dispatchStoryEvent = null)
{
    public const string SystemKey = "system.keywords";
    public static readonly GameplayNativeFamily AddFamily = NativeBinding.Family("keyword", SystemKey, "ObjectReference", "AddKeyword");
    public static readonly GameplayNativeFamily RemoveFamily = NativeBinding.Family("keyword", SystemKey, "ObjectReference", "RemoveKeyword");
    public static readonly GameplayNativeFamily HasFamily = NativeBinding.Family("keyword", SystemKey, "ObjectReference", "HasKeyword");
    public static readonly GameplayNativeFamily SendStoryEventFamily = NativeBinding.Family("keyword", SystemKey, "Keyword", "SendStoryEvent");

    public static readonly GameplayNativeFamily FormHasListFamily = NativeBinding.Family("keyword", SystemKey, "Form", "HasKeywordInFormList");

    public AdapterReport Bind()
    {
        var natives = new List<NativeBinding.Native>
        {
            new(AddFamily, (receiver, arguments) => Change(receiver, arguments, true)),
            new(RemoveFamily, (receiver, arguments) => Change(receiver, arguments, false)),
            new(HasFamily, Has), new(FormHasListFamily, HasList)
        };
        if (dispatchStoryEvent is not null)
        {
            natives.Add(new(SendStoryEventFamily, SendStoryEvent));
        }
        return NativeBinding.Bind(host, gate, SystemKey, "record keywords with the runtime changes laid over them",
            NativeTargetKind.EngineObject, null, natives.ToArray());
    }

    private PapyrusValue SendStoryEvent(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 5 || arguments.Take(3).Any(value => value.Kind != PapyrusValueKind.None && value.Reference is not EngineObjectReference)
            || arguments[3].Kind != PapyrusValueKind.Int || arguments[4].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("Keyword.SendStoryEvent takes a location, two references, and two integers");
        dispatchStoryEvent!(EnableNativeAdapters.ObjectKey(receiver), arguments);
        return PapyrusValue.None;
    }

    private static (string Form, string Keyword) Names(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Reference is not EngineObjectReference keyword)
            throw new InvalidOperationException("a keyword native takes a form and one keyword");
        return (EnableNativeAdapters.ObjectKey(receiver), keyword.Identity);
    }

    private PapyrusValue HasList(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("HasKeywordInFormList takes one form list");
        if (arguments[0].Kind == PapyrusValueKind.None || arguments[0].Reference is null) return PapyrusValue.FromBool(false);
        if (arguments[0].Reference is not EngineObjectReference list) throw new InvalidOperationException("HasKeywordInFormList needs a form list");
        var form = EnableNativeAdapters.ObjectKey(receiver);
        var members = listMembers?.Invoke(list.Identity) ?? Array.Empty<string>();
        return PapyrusValue.FromBool(members.Any(keyword => overlay.Changed(form, keyword) ?? recordKeywords(form)?.Contains(keyword, StringComparer.OrdinalIgnoreCase) ?? false));
    }

    private PapyrusValue Change(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool present)
    {
        var (form, keyword) = Names(receiver, arguments);
        overlay.Set(form, keyword, present);
        return PapyrusValue.None;
    }

    private PapyrusValue Has(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (form, keyword) = Names(receiver, arguments);
        return PapyrusValue.FromBool(overlay.Changed(form, keyword) ?? recordKeywords(form)?.Contains(keyword, StringComparer.OrdinalIgnoreCase) ?? false);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class FormLookupNativeAdapters(IScriptHost host, EvidenceGate gate, Func<string, (string Key, string? Signature)?> resolveForm, Func<string, double?> globalValue, Action<string, double>? setGlobal = null)
{
    public static readonly GameplayNativeFamily FromFileFamily = NativeBinding.Family("form", CoreNativeAdapters.SystemKey, "Game", "GetFormFromFile");
    public static readonly GameplayNativeFamily GlobalValueFamily = NativeBinding.Family("form", CoreNativeAdapters.SystemKey, "GlobalVariable", "GetValue");
    public static readonly GameplayNativeFamily GlobalSetFamily = NativeBinding.Family("form", CoreNativeAdapters.SystemKey, "GlobalVariable", "SetValue");
    public static readonly GameplayNativeFamily GlobalModFamily = NativeBinding.Family("form", CoreNativeAdapters.SystemKey, "GlobalVariable", "Mod");

    public AdapterReport Bind()
    {
        var statics = NativeBinding.Bind(host, gate, CoreNativeAdapters.SystemKey, "answered from the loaded records",
            NativeTargetKind.Static, null, new NativeBinding.Native(FromFileFamily, FormFromFile));
        var engine = NativeBinding.Bind(host, gate, CoreNativeAdapters.SystemKey, "answered from the loaded records",
            NativeTargetKind.EngineObject, null, setGlobal is null
                ? [new NativeBinding.Native(GlobalValueFamily, GlobalValue)]
                : [new NativeBinding.Native(GlobalValueFamily, GlobalValue), new NativeBinding.Native(GlobalSetFamily, SetGlobalValue), new NativeBinding.Native(GlobalModFamily, ModGlobalValue)]);
        return new AdapterReport([.. statics.Natives, .. engine.Natives], statics.Bound + engine.Bound, statics.Unbound + engine.Unbound);
    }

    private PapyrusValue FormFromFile(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2 || arguments[0].Kind != PapyrusValueKind.Int || arguments[1].Kind != PapyrusValueKind.String)
            throw new InvalidOperationException("Game.GetFormFromFile takes a form id and a plugin name");
        var id = (uint)arguments[0].Integer & OpenCommonwealth.Core.EngineFormKey.LocalIdMask;
        var key = $"{id.ToString("X6", CultureInfo.InvariantCulture)}:{arguments[1].Text}";
        return resolveForm(key) is { } found
            ? PapyrusValue.FromObject(new EngineObjectReference(found.Key) { ScriptType = found.Signature is { } signature ? FormScriptTypes.For(signature) : null })
            : PapyrusValue.None;
    }

    private PapyrusValue SetGlobalValue(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Reference is not EngineObjectReference form) throw new InvalidOperationException("GlobalVariable.SetValue needs a global variable form");
        if (arguments.Count != 1 || arguments[0].Kind is not (PapyrusValueKind.Float or PapyrusValueKind.Int)) throw new InvalidOperationException("GlobalVariable.SetValue takes one number");
        setGlobal!(form.Identity, arguments[0].Kind == PapyrusValueKind.Int ? arguments[0].Integer : arguments[0].Real);
        return PapyrusValue.None;
    }

    private PapyrusValue ModGlobalValue(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Reference is not EngineObjectReference form) throw new InvalidOperationException("GlobalVariable.Mod needs a global variable form");
        if (arguments.Count != 1 || arguments[0].Kind is not (PapyrusValueKind.Float or PapyrusValueKind.Int)) throw new InvalidOperationException("GlobalVariable.Mod takes one number");
        if (globalValue(form.Identity) is not { } current)
            throw new InvalidOperationException($"{form.Identity} is not a global variable in the load order");
        var delta = arguments[0].Kind == PapyrusValueKind.Int ? arguments[0].Integer : arguments[0].Real;
        var updated = current + delta;
        setGlobal!(form.Identity, updated);
        return PapyrusValue.FromFloat(updated);
    }

    private PapyrusValue GlobalValue(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (receiver.Reference is not EngineObjectReference form) throw new InvalidOperationException("GlobalVariable.GetValue needs a global variable form");
        return globalValue(form.Identity) is { } value
            ? PapyrusValue.FromFloat(value)
            : throw new InvalidOperationException($"{form.Identity} is not a global variable in the load order");
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;

public static class FormScriptTypes
{
    private static readonly Dictionary<string, string> BySignature = new(StringComparer.Ordinal)
    {
        ["GLOB"] = "GlobalVariable", ["KYWD"] = "Keyword", ["ACTV"] = "ActorValue", ["FLST"] = "FormList", ["QUST"] = "Quest",
        ["FACT"] = "Faction", ["SPEL"] = "Spell", ["MESG"] = "Message", ["PERK"] = "Perk", ["MISC"] = "MiscObject",
        ["WEAP"] = "Weapon", ["ARMO"] = "Armor", ["AMMO"] = "Ammo", ["ALCH"] = "Potion", ["BOOK"] = "Book", ["KEYM"] = "Key",
        ["COBJ"] = "ConstructibleObject", ["LCTN"] = "Location", ["LCRT"] = "LocationRefType", ["CELL"] = "Cell",
        ["WRLD"] = "WorldSpace", ["NPC_"] = "ActorBase", ["ACHR"] = "Actor", ["REFR"] = "ObjectReference", ["STAT"] = "Static",
        ["ACTI"] = "Activator", ["DOOR"] = "Door", ["CONT"] = "Container", ["FURN"] = "Furniture", ["IDLE"] = "Idle",
        ["PACK"] = "Package", ["RACE"] = "Race", ["SNDR"] = "SoundDescriptor",
    };

    public static string? For(string signature) => BySignature.TryGetValue(signature, out var type) ? type : null;
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus.Vm;

public delegate bool KeywordFormPredicate(string key);

public delegate IReadOnlyList<OmodPropertyEntry>? OmodPropertiesReader(string modKey);

public delegate bool OmodKeywordPropertyPredicate(string itemKey, OmodPropertyEntry row);

public delegate object? ModStateTransform(object? state, string modKey);

public delegate string[]? ModStateReader(object? state, string[] mods);

public static class OmodFold
{
    public static double Number(double current, OmodPropertyEntry row) =>
        Number(current, current, row, 1);

    public static double Number(double current, double baseValue, OmodPropertyEntry row, int rank = 1)
    {
        if (row.FunctionType == 1)
        {
            float mult;
            if (row.Kind is OmodValueType.Int or OmodValueType.Float) mult = BitConverter.UInt32BitsToSingle(row.Value1);
            else if (row.Kind is OmodValueType.FormInt or OmodValueType.FormFloat) mult = BitConverter.UInt32BitsToSingle(row.Value2);
            else return current;
            if (!float.IsFinite(mult)) return current;
            var scaled = rank > 1 && float.IsFinite(row.Step) ? mult + row.Step * 0.01 * (rank - 1) : mult;
            return Clean(current + scaled * baseValue);
        }
        double value;
        if (row.Kind is OmodValueType.Int or OmodValueType.FormInt && row.IntValue is { } intValue)
            value = rank > 1 && float.IsFinite(row.Step) ? intValue + row.Step * 0.01 * (rank - 1) : intValue;
        else if (row.Kind is OmodValueType.Float or OmodValueType.FormFloat && row.FloatValue is { } floatValue && float.IsFinite(floatValue))
            value = rank > 1 && float.IsFinite(row.Step) ? floatValue + row.Step * 0.01 * (rank - 1) : floatValue;
        else
            return current;
        if (row.FunctionType == 0) return Clean(value);
        if (row.FunctionType == 2) return Clean(current + value);
        return current;
    }

    public static bool Flag(bool current, OmodPropertyEntry row)
    {
        if (row.Kind != OmodValueType.Bool) return current;
        var on = row.BoolValue == true;
        if (row.FunctionType == 0) return on;
        if (row.FunctionType == 1) return current && on;
        if (row.FunctionType == 2) return current || on;
        return current;
    }

    public static void Keyword(ISet<string> keywords, OmodPropertyEntry row, KeywordFormPredicate isKeyword)
    {
        if (row.Form is not { } form || form.ToString() is not { Length: > 0 } key || !isKeyword(key)) return;
        if (row.FunctionType == 0)
        {
            keywords.Clear();
            keywords.Add(key);
        }
        else if (row.FunctionType == 1)
        {
            keywords.Remove(key);
        }
        else if (row.FunctionType == 2)
        {
            keywords.Add(key);
        }
    }

    private static double Clean(double v) => double.IsFinite(v) ? Math.Max(0, v) : 0;
}

public sealed class ObjectModStack
{
    public const string Self = "";

    private readonly OmodPropertiesReader _properties;

    private readonly KeywordFormPredicate _isKeyword;

    private readonly OmodKeywordPropertyPredicate _isKeywordProperty;

    private readonly Dictionary<(string Holder, string Item), List<string>> _mods = new();
    private readonly Dictionary<(string Holder, string Item), string[]> _mirrored = new();

    public ObjectModStack(OmodPropertiesReader properties, KeywordFormPredicate isKeyword, OmodKeywordPropertyPredicate isKeywordProperty)
    {
        _properties = properties;
        _isKeyword = isKeyword;
        _isKeywordProperty = isKeywordProperty;
    }

    public IReadOnlyList<string> ModsOf(string holder, string item) =>
        _mods.TryGetValue(Key(holder, item), out var list) ? list.ToArray() : Array.Empty<string>();

    public IReferenceInventoryAccess? MirrorAccess { get; set; }

    public ModStateTransform? WithModState { get; set; }

    public ModStateTransform? WithoutModState { get; set; }

    public ModStateReader? ModsReader { get; set; }

    public Func<string, byte>? PriorityOf { get; set; }

    public bool Attach(string holder, string item, string mod)
    {
        if (_properties(mod) is null) return false;
        var key = Key(holder, item);
        if (!_mods.TryGetValue(key, out var list)) _mods[key] = list = new List<string>();
        if (list.Contains(mod, StringComparer.OrdinalIgnoreCase)) return false;
        var before = list.ToArray();
        list.Add(mod);
        if (Mirror(holder, item, before, list)) return true;
        list.Remove(mod);
        if (list.Count == 0) _mods.Remove(key);
        return false;
    }

    private bool Mirror(string holder, string item, string[] before, List<string> after)
    {
        if (MirrorAccess is null || WithModState is null || WithoutModState is null || item.Length == 0) return true;
        var removed = before.Where(m => !after.Contains(m, StringComparer.OrdinalIgnoreCase)).ToArray();
        var added = after.Where(m => !before.Contains(m, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (removed.Length + added.Length == 0) return true;
        // Constraint: fewest mods first, so a copy matching the stack exactly wins over one that also has its own mods.
        var candidates = MirrorAccess.EntriesOf(holder)?
            .Where(e => string.Equals(e.Item, item, StringComparison.OrdinalIgnoreCase))
            .Select(e => (e.State, Mods: ModsReader?.Invoke(e.State, before) ?? ItemStateMods(e.State)))
            .Where(e => e.Mods is { } held && before.All(mod => held.Contains(mod, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(e => e.Mods!.Length)
            .ToArray() ?? [];
        var key = Key(holder, item);
        var chosen = _mirrored.TryGetValue(key, out var last) ? candidates.FirstOrDefault(c => SameMods(c.Mods!, last)) : default;
        if (chosen.State is null) chosen = candidates.FirstOrDefault();
        if (chosen.State is not { } state) return true;
        // Constraint: a mod the copy already carries is not script-owned, so a later remove must not take it off.
        if (removed.Length == 0 && added.All(mod => chosen.Mods!.Contains(mod, StringComparer.OrdinalIgnoreCase))) return false;
        var next = state;
        foreach (var mod in removed) next = WithoutModState(next, mod);
        foreach (var mod in added) next = WithModState(next, mod);
        if (next is not null && !ReferenceEquals(next, state) && MirrorAccess.ReplaceEntryState(holder, item, state, next))
            _mirrored[key] = ModsReader?.Invoke(next, after.ToArray()) ?? ItemStateMods(next) ?? [];
        return true;
    }

    private static bool SameMods(string[] held, string[] remembered) =>
        held.Length == remembered.Length && remembered.All(mod => held.Contains(mod, StringComparer.OrdinalIgnoreCase));

    private static string[]? ItemStateMods(object? state)
    {
        if (state is not { } value) return null;
        var type = value.GetType();
        if (type.Name != "ItemState") return null;
        return type.GetProperty("Mods")?.GetValue(value) is IEnumerable<string> mods ? mods.ToArray() : null;
    }

    public bool Remove(string holder, string item, string mod)
    {
        if (!_mods.TryGetValue(Key(holder, item), out var list)) return false;
        var before = list.ToArray();
        if (list.RemoveAll(entry => string.Equals(entry, mod, StringComparison.OrdinalIgnoreCase)) == 0) return false;
        Mirror(holder, item, before, list);
        return true;
    }

    public int RemoveAll(string holder, string item)
    {
        if (!_mods.Remove(Key(holder, item), out var list)) return 0;
        Mirror(holder, item, list.ToArray(), []);
        _mirrored.Remove(Key(holder, item));
        return list.Count;
    }

    public void MoveItem(string holder, string? to, string item)
    {
        var copied = _mirrored.Remove(Key(holder, item), out var copy);
        if (!_mods.Remove(Key(holder, item), out var list) || to is null) return;
        var target = Key(to, item);
        if (copied) _mirrored[target] = copy!;
        if (!_mods.TryGetValue(target, out var existing)) _mods[target] = existing = new List<string>();
        foreach (var mod in list.Where(mod => !existing.Contains(mod, StringComparer.OrdinalIgnoreCase))) existing.Add(mod);
    }

    public IReadOnlyCollection<string> Keywords(string holder, string item, IEnumerable<string>? recordKeywords)
    {
        var keywords = new HashSet<string>(recordKeywords ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var row in Rows(holder, item).Where(row => _isKeywordProperty(item, row))) OmodFold.Keyword(keywords, row, _isKeyword);
        return keywords;
    }

    public double Stat(string holder, string item, ushort property, double baseValue)
    {
        var current = baseValue;
        foreach (var row in Rows(holder, item))
            if (row.Property == property) current = OmodFold.Number(current, baseValue, row);
        return current;
    }

    public bool Flag(string holder, string item, ushort property, bool initial) =>
        Rows(holder, item).Where(row => row.Property == property).Aggregate(initial, OmodFold.Flag);

    public bool HasMods => _mods.Values.Any(list => list.Count > 0);

    public const string SectionName = "papyrus.object-mods.json";
    public sealed record SavedStack(string Holder, string Item, string[] Mods, string[]? Copy = null);
    private sealed record Payload(int Version, SavedStack[] Stacks);

    public IReadOnlyDictionary<string, byte[]> Sections() => !HasMods
        ? new Dictionary<string, byte[]>()
        : new Dictionary<string, byte[]> { [SectionName] = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new Payload(1, _mods.Where(pair => pair.Value.Count > 0).OrderBy(pair => pair.Key.Holder, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Item, StringComparer.Ordinal)
                .Select(pair => new SavedStack(pair.Key.Holder, pair.Key.Item, pair.Value.ToArray(), _mirrored.GetValueOrDefault(pair.Key))).ToArray())) };

    public static SavedStack[] Parse(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(SectionName, out var bytes)) return Array.Empty<SavedStack>();
        Payload payload;
        try { payload = System.Text.Json.JsonSerializer.Deserialize<Payload>(bytes) ?? throw new FormatException("empty object mod state"); }
        catch (System.Text.Json.JsonException ex) { throw new FormatException("invalid object mod state", ex); }
        if (payload.Version != 1 || payload.Stacks is null) throw new FormatException("unsupported object mod state");
        var seen = new HashSet<(string, string)>();
        foreach (var entry in payload.Stacks)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Holder) || entry.Item is null || entry.Mods is null || entry.Mods.Length == 0
                || entry.Mods.Any(string.IsNullOrWhiteSpace) || entry.Mods.Distinct(StringComparer.OrdinalIgnoreCase).Count() != entry.Mods.Length
                || entry.Copy?.Any(string.IsNullOrWhiteSpace) == true
                || !seen.Add(Key(entry.Holder, entry.Item))) throw new FormatException("invalid object mod stack");
        }
        return payload.Stacks;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var entries = Parse(sections);
        Clear();
        foreach (var entry in entries)
        {
            _mods.Add(Key(entry.Holder, entry.Item), new List<string>(entry.Mods));
            if (entry.Copy is { } copy) _mirrored[Key(entry.Holder, entry.Item)] = copy;
        }
    }

    public void Clear()
    {
        _mods.Clear();
        _mirrored.Clear();
    }

    private IEnumerable<OmodPropertyEntry> Rows(string holder, string item)
    {
        var mods = ModsOf(holder, item);
        if (PriorityOf is { } priorityOf && mods.Count > 1)
        {
            mods = mods
                .Select((mod, index) => (mod, index, priority: priorityOf(mod)))
                .OrderBy(entry => entry.priority)
                .ThenBy(entry => entry.index)
                .Select(entry => entry.mod)
                .ToArray();
        }
        return mods.SelectMany(mod => _properties(mod) ?? Array.Empty<OmodPropertyEntry>());
    }

    private static (string, string) Key(string holder, string item) => (holder.ToLowerInvariant(), item.ToLowerInvariant());
}

public sealed class ObjectModNativeAdapters
{
    private readonly IScriptHost _host;

    private readonly EvidenceGate _gate;

    private readonly ObjectModStack _stack;

    private readonly IReferenceInventoryAccess _access;

    public ObjectModNativeAdapters(IScriptHost host, EvidenceGate gate, ObjectModStack stack, IReferenceInventoryAccess access)
    {
        _host = host;
        _gate = gate;
        _stack = stack;
        _access = access;
    }

    public const string SystemKey = "system.object_mods";
    public static readonly GameplayNativeFamily AttachFamily = Family("AttachMod");
    public static readonly GameplayNativeFamily AttachToItemFamily = Family("AttachModToInventoryItem");
    public static readonly GameplayNativeFamily RemoveFamily = Family("RemoveMod");
    public static readonly GameplayNativeFamily RemoveAllFamily = Family("RemoveAllMods");
    public static readonly GameplayNativeFamily GetAllFamily = Family("GetAllMods");

    public int Unapplied { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(_host, _gate, SystemKey, "bound to the Garden object mod stack read through Radicle OMOD properties",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(AttachFamily, Attach), new NativeBinding.Native(AttachToItemFamily, AttachToItem),
        new NativeBinding.Native(RemoveFamily, Remove), new NativeBinding.Native(RemoveAllFamily, RemoveAll),
        new NativeBinding.Native(GetAllFamily, GetAll));

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("object-mod", SystemKey, "ObjectReference", name);

    private static string? Form(IReadOnlyList<PapyrusValue> arguments, int at, int most) =>
        InventoryNativeAdapters.Argument(arguments, at, most, PapyrusValueKind.Object) is { } form ? InventoryNativeAdapters.FormKey(form) : null;

    private PapyrusValue Attach(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2) throw new InvalidOperationException("AttachMod takes a mod and an optional attach index");
        InventoryNativeAdapters.Argument(arguments, 1, 2, PapyrusValueKind.Int);
        return Answer(Form(arguments, 0, 2) is { } mod && InventoryNativeAdapters.RefKey(receiver) is { } holder && _stack.Attach(holder, ObjectModStack.Self, mod));
    }

    private PapyrusValue AttachToItem(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2) throw new InvalidOperationException("AttachModToInventoryItem takes an item and a mod");
        var item = Form(arguments, 0, 2);
        var mod = Form(arguments, 1, 2);
        return Answer(item is not null && mod is not null && InventoryNativeAdapters.RefKey(receiver) is { } holder
            && _access.Count(holder, item) > 0 && _stack.Attach(holder, item, mod));
    }

    private PapyrusValue Remove(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("RemoveMod takes one mod");
        if (Form(arguments, 0, 1) is not { } mod || InventoryNativeAdapters.RefKey(receiver) is not { } holder || !_stack.Remove(holder, ObjectModStack.Self, mod)) Unapplied++;
        return PapyrusValue.None;
    }

    private PapyrusValue RemoveAll(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("RemoveAllMods takes no arguments");
        if (InventoryNativeAdapters.RefKey(receiver) is not { } holder) Unapplied++;
        else _stack.RemoveAll(holder, ObjectModStack.Self);
        return PapyrusValue.None;
    }

    private PapyrusValue GetAll(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("GetAllMods takes no arguments");
        var holder = InventoryNativeAdapters.RefKey(receiver);
        return PapyrusValue.FromArray((holder is null ? Array.Empty<string>() : _stack.ModsOf(holder, ObjectModStack.Self))
            .Select(mod => PapyrusValue.FromObject(new EngineObjectReference(mod) { ScriptType = "ObjectMod" })).ToArray());
    }

    private PapyrusValue Answer(bool attached)
    {
        if (!attached) Unapplied++;
        return PapyrusValue.FromBool(attached);
    }
}
}
