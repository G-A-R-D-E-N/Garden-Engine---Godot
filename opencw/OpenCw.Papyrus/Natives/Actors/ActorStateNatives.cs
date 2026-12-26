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
        bool resetAi = arguments.Count == 1 && arguments[0].Kind == PapyrusValueKind.Bool && arguments[0].Flag;
        var key = Key(receiver);
        if (actorHost.ReevaluatePackage(key, resetAi)) Reevaluated++;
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
    public double PermanentValue => Base + Permanent;

    public double Maximum => Base + Permanent + Temporary;

    public double Current => Maximum + Damage;
}

public sealed record SavedActorValue(string Reference, string Value, ActorValueState State)
{
    public long Revision { get; init; }

    public bool ExplicitBase { get; init; }

    public bool Equals(SavedActorValue? other) => other is not null && Reference == other.Reference && Value == other.Value && State == other.State;

    public override int GetHashCode() => HashCode.Combine(Reference, Value, State);
}

public interface IActorLevelProvider
{
    int LevelOf(string reference);
}

public interface IDerivedActorValueFormulas
{
    double MaxHealth(double endurance, int level);
    double MaxActionPoints(double agility);
    double CarryWeight(double strength);
}

public sealed class DefaultDerivedActorValueFormulas : IDerivedActorValueFormulas
{
    public static DefaultDerivedActorValueFormulas Instance { get; } = new();

    public double MaxHealth(double endurance, int level) =>
        80 + 5 * endurance + (2.5 + 0.5 * endurance) * (Math.Max(1, level) - 1);

    public double MaxActionPoints(double agility) => 60 + 10 * agility;

    public double CarryWeight(double strength) => 200 + 10 * strength;
}

public sealed record ConfiguredDerivedActorValueFormulas(
    double HealthBase,
    double HealthPerEndurance,
    double HealthPerLevelBase,
    double HealthPerLevelPerEndurance,
    double ActionPointsBase,
    double ActionPointsPerAgility,
    double CarryWeightBase,
    double CarryWeightPerStrength) : IDerivedActorValueFormulas
{
    public double MaxHealth(double endurance, int level) =>
        HealthBase + HealthPerEndurance * endurance + (HealthPerLevelBase + HealthPerLevelPerEndurance * endurance) * (Math.Max(1, level) - 1);

    public double MaxActionPoints(double agility) =>
        ActionPointsBase + ActionPointsPerAgility * agility;

    public double CarryWeight(double strength) =>
        CarryWeightBase + CarryWeightPerStrength * strength;
}

public sealed class ActorValueOverlay
{
    private readonly Dictionary<(string Reference, string Value), ActorValueState> _values = new();
    private readonly Dictionary<(string Reference, string Value), long> _revisions = new();
    private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Reference, string Value)> _explicitBases = new();
    private bool _recomputingDerived;

    private static (string, string) Key(string reference, string value) => (reference.ToLowerInvariant(), value.ToLowerInvariant());

    public event Action<string, string>? Changed;

    public IActorLevelProvider? LevelProvider { get; set; }

    public ActorValueBaseReader? BaseReader { get; set; }

    public IDerivedActorValueFormulas DerivedFormulas { get; set; } = DefaultDerivedActorValueFormulas.Instance;

    public void RegisterAlias(string aliasKey, string canonicalName)
    {
        if (!string.IsNullOrWhiteSpace(aliasKey) && !string.IsNullOrWhiteSpace(canonicalName))
            _aliases[aliasKey] = canonicalName;
    }

    public void NotifyLevelChanged(string reference) => RecomputeDerived(reference, "Level");

    public bool Has(string reference, string value) => _values.ContainsKey(Key(reference, value));

    public bool HasExplicitBase(string reference, string value) => _explicitBases.Contains(Key(reference, value));

    public long Revision(string reference, string value) => _revisions.GetValueOrDefault(Key(reference, value));

    public ActorValueState? State(string reference, string value) => _values.TryGetValue(Key(reference, value), out var state) ? state : null;

    public double? Get(string reference, string value) => State(reference, value)?.Current;

    public double? BaseOf(string reference, string value) => State(reference, value)?.Base;

    public void Set(string reference, string value, double amount) => WriteExplicitBase(reference, value, amount);

    public void SetBase(string reference, string value, double amount) => WriteExplicitBase(reference, value, amount);

    private void WriteExplicitBase(string reference, string value, double amount)
    {
        _explicitBases.Add(Key(reference, value));
        Write(reference, value, State(reference, value) is { } state ? state with { Base = amount } : new ActorValueState(amount, 0, 0, 0));
    }

    public void ClearBase(string reference, string value)
    {
        if (State(reference, value) is not { } state) return;
        var key = Key(reference, value);
        _explicitBases.Remove(key);
        if (state.Permanent != 0 || state.Temporary != 0 || state.Damage != 0)
        {
            Write(reference, value, state with { Base = 0 });
            return;
        }
        _values.Remove(key);
        _revisions[key] = _revisions.GetValueOrDefault(key) + 1;
        Changed?.Invoke(reference, value);
    }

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
        }, baseWrite: false);
    }

    public void Damage(string reference, string value, double amount)
    {
        if (amount > 0) Modify(reference, value, ActorValueModifier.Damage, -amount);
    }

    public void Restore(string reference, string value, double amount)
    {
        if (amount > 0) Modify(reference, value, ActorValueModifier.Damage, amount);
    }

    public IReadOnlyList<SavedActorValue> Capture() => _values.Select(pair => new SavedActorValue(pair.Key.Reference, pair.Key.Value, pair.Value)
    {
        Revision = _revisions.GetValueOrDefault(pair.Key),
        ExplicitBase = _explicitBases.Contains(pair.Key),
    }).ToArray();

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
        foreach (var entry in entries)
        {
            var key = Key(entry.Reference, entry.Value);
            Write(entry.Reference, entry.Value, entry.State, recomputeDerived: false);
            _revisions[key] = entry.Revision;
            if (entry.ExplicitBase) _explicitBases.Add(key);
        }
    }

    public void Clear()
    {
        _values.Clear();
        _explicitBases.Clear();
    }

    private void Write(string reference, string value, ActorValueState state, bool baseWrite = true, bool recomputeDerived = true)
    {
        var key = Key(reference, value);
        _values[key] = state;
        if (baseWrite) _revisions[key] = _revisions.GetValueOrDefault(key) + 1;
        Changed?.Invoke(reference, value);
        if (recomputeDerived && !_recomputingDerived)
            RecomputeDerived(reference, value);
    }

    private string CanonicalOf(string value) => _aliases.TryGetValue(value, out var mapped) ? mapped : value;

    private string ResolveKey(string reference, string canonical)
    {
        if (Has(reference, canonical)) return canonical;
        foreach (var pair in _aliases)
            if (string.Equals(pair.Value, canonical, StringComparison.OrdinalIgnoreCase) && Has(reference, pair.Key))
                return pair.Key;
        foreach (var pair in _aliases)
            if (string.Equals(pair.Value, canonical, StringComparison.OrdinalIgnoreCase))
                return pair.Key;
        return canonical;
    }

    private bool TryReadBase(string reference, string preferredKey, string canonical, out double value)
    {
        value = 0;
        if (BaseReader is null) return false;
        if (BaseReader(reference, preferredKey, out _) is { } primary && double.IsFinite(primary))
        {
            value = primary;
            return true;
        }
        if (!string.Equals(preferredKey, canonical, StringComparison.OrdinalIgnoreCase)
            && BaseReader(reference, canonical, out _) is { } fallback && double.IsFinite(fallback))
        {
            value = fallback;
            return true;
        }
        return false;
    }

    private bool TryReadDerivedSource(string reference, string canonical, out double value)
    {
        var sourceKey = ResolveKey(reference, canonical);
        if (Get(reference, sourceKey) is { } overlayValue && double.IsFinite(overlayValue))
        {
            value = overlayValue;
            return true;
        }
        if (!string.Equals(sourceKey, canonical, StringComparison.OrdinalIgnoreCase)
            && Get(reference, canonical) is { } canonicalValue && double.IsFinite(canonicalValue))
        {
            value = canonicalValue;
            return true;
        }
        return TryReadBase(reference, sourceKey, canonical, out value);
    }

    private void RecomputeDerived(string reference, string changedValue)
    {
        var canonical = CanonicalOf(changedValue);
        string? targetCanonical = null;
        double newBase = 0;
        if (string.Equals(canonical, "Endurance", StringComparison.OrdinalIgnoreCase)
            || string.Equals(canonical, "Level", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadDerivedSource(reference, "Endurance", out var endurance)) return;
            var level = Math.Max(1, LevelProvider?.LevelOf(reference) ?? 1);
            targetCanonical = "Health";
            newBase = DerivedFormulas.MaxHealth(Math.Max(0, endurance), level);
        }
        else if (string.Equals(canonical, "Agility", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadDerivedSource(reference, "Agility", out var agility)) return;
            targetCanonical = "ActionPoints";
            newBase = DerivedFormulas.MaxActionPoints(Math.Max(0, agility));
        }
        else if (string.Equals(canonical, "Strength", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryReadDerivedSource(reference, "Strength", out var strength)) return;
            targetCanonical = "CarryWeight";
            newBase = DerivedFormulas.CarryWeight(Math.Max(0, strength));
        }
        if (targetCanonical is null || !double.IsFinite(newBase) || newBase < 0) return;
        var targetKey = ResolveKey(reference, targetCanonical);
        ActorValueState next;
        if (State(reference, targetKey) is { } existing)
        {
            next = existing with { Base = newBase };
        }
        else if (TryReadBase(reference, targetKey, targetCanonical, out _))
        {
            next = new ActorValueState(newBase, 0, 0, 0);
        }
        else
        {
            return;
        }
        _recomputingDerived = true;
        try
        {
            Write(reference, targetKey, next);
        }
        finally
        {
            _recomputingDerived = false;
        }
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
    public static readonly GameplayNativeFamily GetPermanentFamily = Family("GetPermanentValue");
    public static readonly GameplayNativeFamily DamageFamily = Family("DamageValue");
    public static readonly GameplayNativeFamily RestoreFamily = Family("RestoreValue");
    public static readonly GameplayNativeFamily PercentageFamily = Family("GetValuePercentage");

    private static GameplayNativeFamily Family(string name) => NativeBinding.Family("actor-value", SystemKey, "ObjectReference", name);

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "base, permanent, temporary and damage modifiers per reference and actor value form",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(SetFamily, Set), new NativeBinding.Native(GetFamily, Get), new NativeBinding.Native(ModFamily, Mod),
        new NativeBinding.Native(GetBaseFamily, GetBase), new NativeBinding.Native(GetPermanentFamily, GetPermanent),
        new NativeBinding.Native(DamageFamily, Damage),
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

    private PapyrusValue GetPermanent(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (reference, value) = Names(receiver, arguments, 1);
        return PapyrusValue.FromFloat(Existing(reference, value).PermanentValue);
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
        if (!set.Add(spell)) return false;
        SpellRevision++;
        return true;
    }

    public long SpellRevision { get; private set; }

    public IReadOnlyList<string> SpellsOf(string actorKey) =>
        _spells.TryGetValue(NormalizeKey(actorKey), out var set) ? set.ToArray() : [];

    public bool HasSpell(string actorKey, string spellKey) =>
        _spells.TryGetValue(NormalizeKey(actorKey), out var set) && set.Contains(NormalizeKey(spellKey));

    public bool RemoveSpell(string actorKey, string spellKey)
    {
        if (!_spells.TryGetValue(NormalizeKey(actorKey), out var set) || !set.Remove(NormalizeKey(spellKey))) return false;
        SpellRevision++;
        return true;
    }

    public string? ActiveFavorActor { get; private set; }

    public long FavorRevision { get; private set; }

    public void SetDoingFavor(string actorKey, bool doingFavor, bool workshopMode = false)
    {
        var actor = NormalizeKey(actorKey);
        if (!doingFavor)
        {
            _favors.Remove(actor);
            if (string.Equals(ActiveFavorActor, actor, StringComparison.OrdinalIgnoreCase))
                ActiveFavorActor = null;
            FavorRevision++;
            return;
        }
        _favors[actor] = (true, workshopMode);
        if (!workshopMode)
            ActiveFavorActor = actor;
        FavorRevision++;
    }

    public bool IsDoingFavor(string actorKey) =>
        _favors.TryGetValue(NormalizeKey(actorKey), out var state) && state.DoingFavor;

    public bool IsDoingFavorWorkshop(string actorKey) =>
        _favors.TryGetValue(NormalizeKey(actorKey), out var state) && state.DoingFavor && state.WorkshopMode;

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
        SpellRevision++;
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
    bool ReevaluatePackage(string actorKey, bool resetAi) => ReevaluatePackage(actorKey);
    double? ReadActorValueBase(string reference, string value, out string source)
    {
        source = "";
        return null;
    }
    IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) => Array.Empty<EngineObjectReference>();
    void Log(string message) { }
}

}
