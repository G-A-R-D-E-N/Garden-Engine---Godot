namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ActorPackageNativeAdapters(IScriptHost host, EvidenceGate gate, IActorStateHost actorHost)
{
    public ActorPackageNativeAdapters(IScriptHost host, EvidenceGate gate, Func<string, bool> reevaluate, Action<string> log)
        : this(host, gate, new ActorStateCallbackHost(reevaluate: reevaluate, log: log)) { }
    public const string SystemKey = "system.actor_package";
    public static readonly GameplayNativeFamily EvaluateFamily = NativeBinding.Family("package", SystemKey, "Actor", "EvaluatePackage");
    public static readonly GameplayNativeFamily MoveFamily = NativeBinding.Family("package", SystemKey, "Actor", "MoveToPackageLocation");

    public int Reevaluated { get; private set; }

    public int Unanswered { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "forwarded to the AI package runner of the actor",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(EvaluateFamily, Evaluate), new NativeBinding.Native(MoveFamily, MoveToPackageLocation));

    private PapyrusValue Evaluate(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1) throw new InvalidOperationException("Actor.EvaluatePackage takes at most one flag");
        var key = Key(receiver);
        if (actorHost.ReevaluatePackage(key)) Reevaluated++;
        else
        {
            Unanswered++;
            actorHost.Log($"Actor.EvaluatePackage on {key} reached no package runner");
        }
        return PapyrusValue.None;
    }

    private PapyrusValue MoveToPackageLocation(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        actorHost.Log($"Actor.MoveToPackageLocation on {Key(receiver)}: no teleport yet, the actor re-runs its package and walks there");
        return Evaluate(receiver, Array.Empty<PapyrusValue>());
    }

    private static string Key(PapyrusValue receiver) =>
        receiver.Reference is ScriptInstance { Owner: { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner }
            ? owner.Discriminator
            : EnableNativeAdapters.RefKey(receiver);
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum ActorStateFlag
{
    CanSpeakWhenDown,
    NoBleedoutRecovery,
    IgnoreFriendlyHits,
    NotShowOnStealthMeter,
    Essential,
    Protected,
}

public enum ActorStateQuery
{
    BleedingOut,
    BeingRidden,
    OnMount,
    NoBleedoutRecovery,
    Essential,
}

public interface IActorStateAccess
{
    bool TrySet(string refKey, ActorStateFlag flag, bool value);
    bool TryGet(string refKey, ActorStateQuery query, out bool value);
}

public sealed class ActorStateNativeAdapters(IScriptHost host, EvidenceGate gate, IActorStateAccess access)
{
    public const string SystemKey = "system.actorstate";

    private static GameplayNativeFamily Family(string name, string script = "Actor") =>
        new("actorstate", "Garden.Interaction", SystemKey, new NativeId(script, name));

    public AdapterReport Bind()
    {
        var outcomes = new List<AdapterOutcome>();
        gate.Gate(SystemKey);
        var natives = new (string Name, ActorStateFlag? Flag, ActorStateQuery? Query)[]
        {
            ("AllowBleedoutDialogue", ActorStateFlag.CanSpeakWhenDown, null),
            ("SetNoBleedoutRecovery", ActorStateFlag.NoBleedoutRecovery, null),
            ("GetNoBleedoutRecovery", null, ActorStateQuery.NoBleedoutRecovery),
            ("IsBleedingOut", null, ActorStateQuery.BleedingOut),
            ("IsBeingRidden", null, ActorStateQuery.BeingRidden),
            ("IsOnMount", null, ActorStateQuery.OnMount),
            ("IgnoreFriendlyHits", ActorStateFlag.IgnoreFriendlyHits, null),
            ("SetNotShowOnStealthMeter", ActorStateFlag.NotShowOnStealthMeter, null),
            ("SetEssential", ActorStateFlag.Essential, null),
            ("SetProtected", ActorStateFlag.Protected, null),
            ("IsEssential", null, ActorStateQuery.Essential),
        };
        foreach (var (name, flag, query) in natives)
        {
            var family = Family(name, name == "IgnoreFriendlyHits" ? "ObjectReference" : "Actor");
            outcomes.Add(host.TryRegisterNative(family.Native, (receiver, arguments) =>
                Dispatch(name, flag, query, receiver, arguments), NativeTargetKind.EngineObject)
                ? new AdapterOutcome(family, AdapterState.Bound, "bound to the receiver's Garden actor state")
                : new AdapterOutcome(family, AdapterState.Conflict, "registration conflict: the existing handler was preserved"));
        }
        var bound = outcomes.FindAll(outcome => outcome.State == AdapterState.Bound).Count;
        return new AdapterReport(outcomes, bound, outcomes.Count - bound);
    }

    private PapyrusValue Dispatch(string name, ActorStateFlag? flag, ActorStateQuery? query,
        PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (flag is { } stateFlag)
        {
            if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.Bool)
                throw new InvalidOperationException($"{name} takes one bool argument");
            var set = TryRefKey(receiver, out var refKey) && access.TrySet(refKey, stateFlag, arguments[0].Flag);
            if (!set && stateFlag is ActorStateFlag.Essential or ActorStateFlag.Protected)
                throw new InvalidOperationException($"Actor.{name} reached no live actor state");
            return PapyrusValue.None;
        }
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        var value = false;
        var found = TryRefKey(receiver, out var key) && access.TryGet(key, query!.Value, out value);
        if (!found && query == ActorStateQuery.Essential) throw new InvalidOperationException($"Actor.{name} reached no live actor state");
        return PapyrusValue.FromBool(found && value);
    }

    private static bool TryRefKey(PapyrusValue receiver, out string refKey)
    {
        try
        {
            refKey = EnableNativeAdapters.RefKey(receiver);
            return true;
        }
        catch (InvalidOperationException)
        {
            refKey = "";
            return false;
        }
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum ActorValueModifier
{
    Permanent,
    Temporary,
    Damage,
}

public readonly record struct ActorValueState(double Base, double Permanent, double Temporary, double Damage)
{
    public double Maximum => Base + Permanent + Temporary;

    public double Current => Maximum + Damage;
}

public sealed record SavedActorValue(string Reference, string Value, ActorValueState State);

public sealed class ActorValueOverlay
{
    private readonly Dictionary<(string Reference, string Value), ActorValueState> _values = new();

    private static (string, string) Key(string reference, string value) => (reference.ToLowerInvariant(), value.ToLowerInvariant());

    public event Action<string, string>? Changed;

    public bool Has(string reference, string value) => _values.ContainsKey(Key(reference, value));

    public ActorValueState? State(string reference, string value) => _values.TryGetValue(Key(reference, value), out var state) ? state : null;

    public double? Get(string reference, string value) => State(reference, value)?.Current;

    public double? BaseOf(string reference, string value) => State(reference, value)?.Base;

    public void Set(string reference, string value, double amount) =>
        Write(reference, value, new ActorValueState(amount, 0, 0, 0));

    public bool Seed(string reference, string value, double amount)
    {
        if (Has(reference, value)) return false;
        Write(reference, value, new ActorValueState(amount, 0, 0, 0));
        return true;
    }

    public void Modify(string reference, string value, ActorValueModifier modifier, double delta)
    {
        var state = State(reference, value) ?? throw new InvalidOperationException($"the actor value {value} on {reference} has no base");
        Write(reference, value, modifier switch
        {
            ActorValueModifier.Permanent => state with { Permanent = state.Permanent + delta },
            ActorValueModifier.Temporary => state with { Temporary = state.Temporary + delta },
            _ => state with { Damage = Math.Min(0, state.Damage + delta) },
        });
    }

    public void Damage(string reference, string value, double amount)
    {
        if (amount > 0) Modify(reference, value, ActorValueModifier.Damage, -amount);
    }

    public void Restore(string reference, string value, double amount)
    {
        if (amount > 0) Modify(reference, value, ActorValueModifier.Damage, amount);
    }

    public IReadOnlyList<SavedActorValue> Capture() => _values.Select(pair => new SavedActorValue(pair.Key.Reference, pair.Key.Value, pair.Value)).ToArray();

    public void RestoreSnapshot(IEnumerable<SavedActorValue> saved)
    {
        var entries = saved.ToArray();
        var keys = new HashSet<(string, string)>();
        foreach (var entry in entries)
        {
            var state = entry.State;
            if (string.IsNullOrWhiteSpace(entry.Reference) || string.IsNullOrWhiteSpace(entry.Value)
                || !double.IsFinite(state.Base) || !double.IsFinite(state.Permanent) || !double.IsFinite(state.Temporary)
                || !double.IsFinite(state.Damage) || state.Damage > 0 || !keys.Add(Key(entry.Reference, entry.Value)))
                throw new FormatException("invalid or duplicate actor value state");
        }
        Clear();
        foreach (var entry in entries) Write(entry.Reference, entry.Value, entry.State);
    }

    public void Clear() => _values.Clear();

    private void Write(string reference, string value, ActorValueState state)
    {
        _values[Key(reference, value)] = state;
        Changed?.Invoke(reference, value);
    }
}

public delegate double? ActorValueBaseReader(string reference, string value, out string source);

public sealed class ActorValueNativeAdapters(IScriptHost host, EvidenceGate gate, ActorValueOverlay overlay, IActorStateHost actorHost, ActiveMagicEffects? magic = null)
{
    public ActorValueNativeAdapters(IScriptHost host, EvidenceGate gate, ActorValueOverlay overlay, ActorValueBaseReader? baseOf = null, Action<string>? log = null, ActiveMagicEffects? magic = null)
        : this(host, gate, overlay, new ActorStateCallbackHost(baseOf: baseOf, log: log), magic) { }
    private readonly HashSet<(string, string)> _logged = new();

    public const string SystemKey = "system.actor_values";
    public static readonly GameplayNativeFamily SetFamily = Family("SetValue");
    public static readonly GameplayNativeFamily GetFamily = Family("GetValue");
    public static readonly GameplayNativeFamily ModFamily = Family("ModValue");
    public static readonly GameplayNativeFamily GetBaseFamily = Family("GetBaseValue");
    public static readonly GameplayNativeFamily DamageFamily = Family("DamageValue");
    public static readonly GameplayNativeFamily RestoreFamily = Family("RestoreValue");
    public static readonly GameplayNativeFamily PercentageFamily = Family("GetValuePercentage");

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("actor-value", SystemKey, "ObjectReference", name);

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "base, permanent, temporary and damage modifiers per reference and actor value form",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(SetFamily, Set), new NativeBinding.Native(GetFamily, Get), new NativeBinding.Native(ModFamily, Mod),
        new NativeBinding.Native(GetBaseFamily, GetBase), new NativeBinding.Native(DamageFamily, Damage),
        new NativeBinding.Native(RestoreFamily, Restore), new NativeBinding.Native(PercentageFamily, Percentage));

    private static (string Reference, string Value) Names(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, int count)
    {
        if (arguments.Count != count || arguments[0].Reference is not EngineObjectReference value)
            throw new InvalidOperationException("an actor value native takes an actor value form" + (count == 2 ? " and a number" : ""));
        if (count == 2 && arguments[1].Kind is not (PapyrusValueKind.Int or PapyrusValueKind.Float))
            throw new InvalidOperationException("an actor value native takes a number after the actor value form");
        return (CustomEventNativeAdapters.SenderKey(receiver), value.Identity);
    }

    private static double Amount(PapyrusValue value) => value.Kind == PapyrusValueKind.Int ? value.Integer : value.Real;

    private PapyrusValue Set(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 2);
        overlay.Set(reference, value, Amount(arguments[1]));
        return PapyrusValue.None;
    }

    private ActorValueState Existing(string reference, string value) => overlay.State(reference, value)
        ?? (FromBase(reference, value) is { } amount ? new ActorValueState(amount, 0, 0, 0) : (ActorValueState?)null)
        ?? throw new InvalidOperationException($"the actor value {value} was never set on {reference} and its record base is not read by this native");

    private void Ensure(string reference, string value)
    {
        if (!overlay.Has(reference, value)) overlay.Seed(reference, value, Existing(reference, value).Base);
    }

    private double? FromBase(string reference, string value)
    {
        if (actorHost.ReadActorValueBase(reference, value, out var source) is not { } amount) return null;
        if (_logged.Add((reference, value))) actorHost.Log($"GetValue {value} on {reference} was never set: answering {amount} from {source}");
        return amount;
    }

    private PapyrusValue Get(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 1);
        return PapyrusValue.FromFloat(Existing(reference, value).Current + (magic?.Bonus(reference, value) ?? 0));
    }

    private PapyrusValue GetBase(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 1);
        return PapyrusValue.FromFloat(Existing(reference, value).Base);
    }

    private PapyrusValue Percentage(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 1);
        var state = Existing(reference, value);
        var bonus = magic?.Bonus(reference, value) ?? 0;
        var maximum = state.Maximum + bonus;
        return PapyrusValue.FromFloat(maximum > 0 ? Math.Clamp((state.Current + bonus) / maximum, 0, 1) : 0);
    }

    private PapyrusValue Mod(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 2);
        Ensure(reference, value);
        overlay.Modify(reference, value, ActorValueModifier.Permanent, Amount(arguments[1]));
        return PapyrusValue.None;
    }

    private PapyrusValue Damage(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 2);
        Ensure(reference, value);
        overlay.Damage(reference, value, Amount(arguments[1]));
        return PapyrusValue.None;
    }

    private PapyrusValue Restore(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 2);
        Ensure(reference, value);
        overlay.Restore(reference, value, Amount(arguments[1]));
        return PapyrusValue.None;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Vm;

public readonly record struct ActorAnimStyle(string? Archetype, string? Flavor);

public sealed class ActorRuntimeOverlay
{
    private readonly Dictionary<string, HashSet<string>> _spells = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool DoingFavor, bool WorkshopMode)> _favors = new(StringComparer.OrdinalIgnoreCase);

    private static string NormalizeKey(string key) => RuntimeFormKey.Normalize(key) ?? key;

    public bool AddSpell(string actorKey, string spellKey)
    {
        var actor = NormalizeKey(actorKey);
        var spell = NormalizeKey(spellKey);
        if (!_spells.TryGetValue(actor, out var set))
            _spells[actor] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return set.Add(spell);
    }

    public bool HasSpell(string actorKey, string spellKey) =>
        _spells.TryGetValue(NormalizeKey(actorKey), out var set) && set.Contains(NormalizeKey(spellKey));

    public bool RemoveSpell(string actorKey, string spellKey) =>
        _spells.TryGetValue(NormalizeKey(actorKey), out var set) && set.Remove(NormalizeKey(spellKey));

    public void SetDoingFavor(string actorKey, bool doingFavor, bool workshopMode = false)
    {
        var actor = NormalizeKey(actorKey);
        if (!doingFavor)
        {
            _favors.Remove(actor);
            return;
        }
        _favors[actor] = (true, workshopMode);
    }

    public bool IsDoingFavor(string actorKey) =>
        _favors.TryGetValue(NormalizeKey(actorKey), out var state) && state.DoingFavor;

    private readonly Dictionary<string, bool> _dontMove = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _restrained = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _allowPcDialogue = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _ghost = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _aiDisabled = new(StringComparer.OrdinalIgnoreCase);

    public void SetAiEnabled(string actorKey, bool enabled)
    {
        var key = RuntimeFormKey.Normalize(actorKey) ?? actorKey;
        if (enabled) _aiDisabled.Remove(key);
        else _aiDisabled.Add(key);
    }

    public bool AnyAiDisabled => _aiDisabled.Count > 0;

    public IReadOnlyList<string> CaptureAiDisabled() => _aiDisabled.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToArray();

    public void RestoreAiDisabled(IEnumerable<string> actorKeys)
    {
        _aiDisabled.Clear();
        foreach (var key in actorKeys) SetAiEnabled(key, false);
    }

    public bool IsAiEnabled(string actorKey) => !_aiDisabled.Contains(RuntimeFormKey.Normalize(actorKey) ?? actorKey);

    private readonly Dictionary<string, string> _outfits = new(StringComparer.OrdinalIgnoreCase);

    public void SetOutfit(string actorKey, string? outfit)
    {
        var key = RuntimeFormKey.Normalize(actorKey) ?? actorKey;
        if (string.IsNullOrWhiteSpace(outfit)) _outfits.Remove(key);
        else _outfits[key] = outfit;
    }

    public string? OutfitOf(string actorKey) => _outfits.GetValueOrDefault(RuntimeFormKey.Normalize(actorKey) ?? actorKey);

    public IReadOnlyDictionary<string, string> CaptureOutfits() => new SortedDictionary<string, string>(_outfits, StringComparer.OrdinalIgnoreCase);

    public void RestoreOutfits(IReadOnlyDictionary<string, string> outfits)
    {
        _outfits.Clear();
        foreach (var (actor, outfit) in outfits) SetOutfit(actor, outfit);
    }

    private readonly Dictionary<string, ActorAnimStyle> _animStyles = new(StringComparer.OrdinalIgnoreCase);

    public void SetAnimStyle(string actorKey, ActorAnimStyle style)
    {
        var key = RuntimeFormKey.Normalize(actorKey) ?? actorKey;
        if (style == default) _animStyles.Remove(key);
        else _animStyles[key] = style;
    }

    public ActorAnimStyle AnimStyleOf(string actorKey) => _animStyles.GetValueOrDefault(RuntimeFormKey.Normalize(actorKey) ?? actorKey);

    public IReadOnlyDictionary<string, ActorAnimStyle> CaptureAnimStyles() => new SortedDictionary<string, ActorAnimStyle>(_animStyles, StringComparer.OrdinalIgnoreCase);

    public void RestoreAnimStyles(IReadOnlyDictionary<string, ActorAnimStyle> styles)
    {
        _animStyles.Clear();
        foreach (var (actor, style) in styles) SetAnimStyle(actor, style);
    }

    public void SetDontMove(string actorKey, bool value) => _dontMove[NormalizeKey(actorKey)] = value;

    public bool IsDontMove(string actorKey) => _dontMove.TryGetValue(NormalizeKey(actorKey), out var value) && value;

    public void SetRestrained(string actorKey, bool value) => _restrained[NormalizeKey(actorKey)] = value;

    public bool IsRestrained(string actorKey) => _restrained.TryGetValue(NormalizeKey(actorKey), out var value) && value;

    public void SetAllowPcDialogue(string actorKey, bool value) => _allowPcDialogue[NormalizeKey(actorKey)] = value;

    public bool AllowsPcDialogue(string actorKey) => !_allowPcDialogue.TryGetValue(NormalizeKey(actorKey), out var value) || value;

    public void SetGhost(string actorKey, bool value) => _ghost[NormalizeKey(actorKey)] = value;

    public bool IsGhost(string actorKey) => _ghost.TryGetValue(NormalizeKey(actorKey), out var value) && value;

    public IReadOnlyList<string> CaptureGhosts() => _ghost.Where(pair => pair.Value).Select(pair => pair.Key).OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToArray();

    public void RestoreGhosts(IEnumerable<string> actorKeys)
    {
        _ghost.Clear();
        foreach (var key in actorKeys) SetGhost(key, true);
    }

    private readonly HashSet<string> _packagePlacements = new(StringComparer.OrdinalIgnoreCase);

    public void RequestPackagePlacement(string actorKey) => _packagePlacements.Add(RuntimeFormKey.Normalize(actorKey) ?? actorKey);

    public bool TakePackagePlacement(string actorKey) =>
        _packagePlacements.Count > 0 && _packagePlacements.Remove(RuntimeFormKey.Normalize(actorKey) ?? actorKey);

    public void Clear()
    {
        _packagePlacements.Clear();
        _spells.Clear();
        _favors.Clear();
        _dontMove.Clear();
        _restrained.Clear();
        _aiDisabled.Clear();
        _outfits.Clear();
        _animStyles.Clear();
        _allowPcDialogue.Clear();
        _ghost.Clear();
    }
}

public sealed class ActorRuntimeNativeAdapters(
    IScriptHost host,
    EvidenceGate gate,
    ActorRuntimeOverlay overlay,
    IActorStateHost actorHost)
{
    public ActorRuntimeNativeAdapters(IScriptHost host, EvidenceGate gate, ActorRuntimeOverlay overlay,
        Func<string, IReadOnlyList<EngineObjectReference>>? combatTargets = null, Action<string>? log = null)
        : this(host, gate, overlay, new ActorStateCallbackHost(combatTargets: combatTargets, log: log)) { }
    public const string SystemKey = CoreNativeAdapters.SystemKey;
    public static readonly GameplayNativeFamily AddSpellFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "AddSpell");
    public static readonly GameplayNativeFamily GetAllCombatTargetsFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "GetAllCombatTargets");
    public static readonly GameplayNativeFamily IsDoingFavorFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "IsDoingFavor");
    public static readonly GameplayNativeFamily SetDoingFavorFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "SetDoingFavor");
    public static readonly GameplayNativeFamily SetDontMoveFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "SetDontMove");
    public static readonly GameplayNativeFamily SetRestrainedFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "SetRestrained");
    public static readonly GameplayNativeFamily AllowPcDialogueFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "AllowPCDialogue");
    public static readonly GameplayNativeFamily SetGhostFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "SetGhost");
    public static readonly GameplayNativeFamily IsGhostFamily = NativeBinding.Family("actor-runtime", SystemKey, "Actor", "IsGhost");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "runtime actor spell, combat target and favor state",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(AddSpellFamily, AddSpell),
        new NativeBinding.Native(GetAllCombatTargetsFamily, GetAllCombatTargets),
        new NativeBinding.Native(IsDoingFavorFamily, IsDoingFavor),
        new NativeBinding.Native(SetDoingFavorFamily, SetDoingFavor),
        new NativeBinding.Native(SetDontMoveFamily, SetDontMove),
        new NativeBinding.Native(SetRestrainedFamily, SetRestrained),
        new NativeBinding.Native(AllowPcDialogueFamily, AllowPcDialogue),
        new NativeBinding.Native(SetGhostFamily, SetGhost),
        new NativeBinding.Native(IsGhostFamily, IsGhost));

    private PapyrusValue AddSpell(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2)
            throw new InvalidOperationException("Actor.AddSpell takes a spell and an optional verbose flag");
        if (arguments[0].Kind == PapyrusValueKind.None)
            return PapyrusValue.FromBool(false);
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var spellKey = EnableNativeAdapters.ObjectKey(arguments[0]);
        var added = overlay.AddSpell(actorKey, spellKey);
        actorHost.Log($"Actor.AddSpell {actorKey} spell={spellKey} added={added}");
        return PapyrusValue.FromBool(added);
    }

    private PapyrusValue GetAllCombatTargets(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0)
            throw new InvalidOperationException("Actor.GetAllCombatTargets takes no arguments");
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var targets = actorHost.CombatTargetsOf(actorKey);
        return PapyrusValue.FromArray(targets.Select(PapyrusValue.FromObject).ToArray());
    }

    private PapyrusValue IsDoingFavor(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0)
            throw new InvalidOperationException("Actor.IsDoingFavor takes no arguments");
        return PapyrusValue.FromBool(overlay.IsDoingFavor(EnableNativeAdapters.ObjectKey(receiver)));
    }

    private PapyrusValue SetDoingFavor(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 2 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Actor.SetDoingFavor takes up to two bool arguments");
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var doingFavor = arguments.Count < 1 || arguments[0].Flag;
        var workshopMode = arguments.Count > 1 && arguments[1].Flag;
        overlay.SetDoingFavor(actorKey, doingFavor, workshopMode);
        actorHost.Log($"Actor.SetDoingFavor {actorKey} doingFavor={doingFavor} workshopMode={workshopMode}");
        return PapyrusValue.None;
    }

    private PapyrusValue SetDontMove(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Actor.SetDontMove takes at most one bool argument");
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var flag = arguments.Count < 1 || arguments[0].Flag;
        overlay.SetDontMove(actorKey, flag);
        actorHost.Log($"Actor.SetDontMove {actorKey} dontMove={flag}");
        return PapyrusValue.None;
    }

    private PapyrusValue SetRestrained(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Actor.SetRestrained takes at most one bool argument");
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var flag = arguments.Count < 1 || arguments[0].Flag;
        overlay.SetRestrained(actorKey, flag);
        actorHost.Log($"Actor.SetRestrained {actorKey} restrained={flag}");
        return PapyrusValue.None;
    }

    private PapyrusValue AllowPcDialogue(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Actor.AllowPCDialogue takes at most one bool argument");
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var flag = arguments.Count < 1 || arguments[0].Flag;
        overlay.SetAllowPcDialogue(actorKey, flag);
        actorHost.Log($"Actor.AllowPCDialogue {actorKey} allow={flag}");
        return PapyrusValue.None;
    }

    private PapyrusValue IsGhost(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 0)
            throw new InvalidOperationException("Actor.IsGhost takes no arguments");
        return PapyrusValue.FromBool(overlay.IsGhost(EnableNativeAdapters.ObjectKey(receiver)));
    }

    private PapyrusValue SetGhost(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 1 || arguments.Any(argument => argument.Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Actor.SetGhost takes at most one bool argument");
        var actorKey = EnableNativeAdapters.ObjectKey(receiver);
        var flag = arguments.Count < 1 || arguments[0].Flag;
        overlay.SetGhost(actorKey, flag);
        actorHost.Log($"Actor.SetGhost {actorKey} ghost={flag}");
        return PapyrusValue.None;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed class ActorStateCallbackHost(
    Func<string, bool>? reevaluate = null,
    ActorValueBaseReader? baseOf = null,
    Func<string, IReadOnlyList<EngineObjectReference>>? combatTargets = null,
    Action<string>? log = null) : IActorStateHost
{
    public bool ReevaluatePackage(string actorKey) => reevaluate?.Invoke(actorKey) ?? false;
    public double? ReadActorValueBase(string reference, string value, out string source)
    {
        if (baseOf != null) return baseOf(reference, value, out source);
        source = "";
        return null;
    }
    public IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) =>
        combatTargets?.Invoke(actorKey) ?? Array.Empty<EngineObjectReference>();
    public void Log(string message) => log?.Invoke(message);
}

public interface IActorStateHost
{
    bool ReevaluatePackage(string actorKey) => false;
    double? ReadActorValueBase(string reference, string value, out string source)
    {
        source = "";
        return null;
    }
    IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) => Array.Empty<EngineObjectReference>();
    void Log(string message) { }
}

}
