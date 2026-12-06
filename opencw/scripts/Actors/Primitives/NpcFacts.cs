using System.Collections.Generic;
using System.Linq;
using System;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using NpcTemplateSlot = Radicle.Interop.Native.NpcTemplateSlot;

namespace OpenCommonwealth;

internal sealed record NpcFacts(FormKey? Race, IReadOnlyDictionary<FormKey, int>? Factions, IReadOnlySet<FormKey>? Keywords)
{
    public static readonly NpcFacts Unknown = new(null, null, null);
}

internal interface INpcRecords
{
    uint? TemplateFlags(FormKey npc);

    // Constraint: null means undecided; Own and TemplateNpc must return the slot's owner.
    FormKey? TemplateSource(FormKey npc, NpcTemplateSlot slot);

    FormKey? Race(FormKey npc);

    IReadOnlyDictionary<FormKey, int>? Factions(FormKey npc);

    IReadOnlyList<FormKey>? Keywords(FormKey record);
}

internal readonly record struct NpcCrimeFaction(bool Known, FormKey? Faction);

internal static class NpcTemplates
{
    public static readonly uint TraitsFlag = TemplateFlag("Traits");
    public static readonly uint FactionsFlag = TemplateFlag("Factions");
    public static readonly uint KeywordsFlag = TemplateFlag("Keywords");

    private static uint TemplateFlag(string name) =>
        RecordFieldSchemaEx.ValueOf("NPC_", "NPC_\\TemplateFlags", name) is { } bit
            ? checked((uint)bit)
            : throw new InvalidOperationException($"Radicle's NPC_ schema has no template flag {name}.");

    // Requires: ownCrimeFaction answers the NPC_ own CRIF (null for none) and may throw for an unreadable record; the Factions template slot owner is used, UNVERIFIED.
    public static NpcCrimeFaction CrimeFactionOf(FormKey npc, INpcRecords records, Func<FormKey, FormKey?> ownCrimeFaction)
    {
        var template = records.TemplateFlags(npc) ?? uint.MaxValue;
        FormKey? owner = (template & FactionsFlag) == 0 ? npc : records.TemplateSource(npc, NpcTemplateSlot.Factions);
        return owner is { } source ? new NpcCrimeFaction(true, ownCrimeFaction(source)) : new NpcCrimeFaction(false, null);
    }

    // Requires: a Known direct answer wins; an unknown one is replaced by the runtime-base answer and stays unknown if that is unknown too, never None.
    public static NpcCrimeFaction FirstKnown(NpcCrimeFaction direct, Func<NpcCrimeFaction> viaRuntimeBase) => direct.Known ? direct : viaRuntimeBase();

    // Requires: a null stored faction is a recorded "reports to nobody" (Known, None); a stored key the host cannot parse is unknown.
    public static NpcCrimeFaction OverrideOf(string? stored, Func<string, FormKey?> parse) =>
        stored is null ? new NpcCrimeFaction(true, null) : parse(stored) is { } key ? new NpcCrimeFaction(true, key) : default;

    public static NpcFacts FactsOf(FormKey npc, INpcRecords records)
    {
        var template = records.TemplateFlags(npc) ?? uint.MaxValue;
        FormKey? traitsOwner = (template & TraitsFlag) == 0 ? npc : records.TemplateSource(npc, NpcTemplateSlot.Traits);
        FormKey? race = traitsOwner is { } raceOwner ? records.Race(raceOwner) : null;
        FormKey? factionsOwner = (template & FactionsFlag) == 0 ? npc : records.TemplateSource(npc, NpcTemplateSlot.Factions);
        var factions = factionsOwner is { } factionsFrom ? records.Factions(factionsFrom) : null;
        FormKey? keywordsOwner = (template & KeywordsFlag) == 0 ? npc : records.TemplateSource(npc, NpcTemplateSlot.Keywords);
        HashSet<FormKey>? keywords = null;
        if (keywordsOwner is { } owner && race is { } raceKey && records.Keywords(owner) is { } own && records.Keywords(raceKey) is { } inherited)
            keywords = own.Concat(inherited).ToHashSet();
        return new NpcFacts(race, factions, keywords);
    }
}

public enum ActorLife
{
    Alive,
    Dead,
    EssentialDown,
}

// Invariant: the numbers are the engine's KNOCK_STATE_ENUM values (commonlibf4-nomad), which NpcStates.KnockedOut and PickpocketTarget.KnockState compare as plain ints.
public enum ActorKnock
{
    Normal = 0,
    Explode = 1,
    ExplodeLeadIn = 2,
    Out = 3,
    OutLeadIn = 4,
    Queued = 5,
    GetUp = 6,
    Down = 7,
    WaitForTaskQueue = 8,
}

public enum ActorProtection
{
    None,
    Essential,
    Protected,
    Invulnerable,
}

public sealed class ActorState
{
    public ActorState(ushort level, string? levelUnresolved)
    {
        Level = level;
        LevelUnresolved = levelUnresolved;
    }

    public ushort Level { get; }
    public ushort? ResolvedLevel => LevelUnresolved == null ? Level : null;
    public string? LevelUnresolved { get; }
    public float? Health { get; private set; }
    public float? MaxHealth { get; private set; }
    public double Resistance { get; private set; }
    public bool ResistanceProven { get; private set; }
    public ActorProtection Protection { get; set; }

    public void SetEssential(bool on)
    {
        if (Protection == ActorProtection.Invulnerable) return;
        if (on) Protection = ActorProtection.Essential;
        else if (Protection == ActorProtection.Essential) Protection = ActorProtection.None;
    }

    public void SetProtected(bool on)
    {
        if (Protection == ActorProtection.Invulnerable) return;
        if (on) Protection = ActorProtection.Protected;
        else if (Protection == ActorProtection.Protected) Protection = ActorProtection.None;
    }

    public void SetResistance(double resistance)
    {
        Resistance = resistance;
        ResistanceProven = true;
    }
    public ActorLife Life { get; private set; }
    public string? Killer { get; private set; }
    public bool IsDead => Life == ActorLife.Dead;
    public bool IsEssentialDown => Life == ActorLife.EssentialDown;
    public bool CanSpeakWhenDown { get; set; }
    public bool NoBleedoutRecovery { get; set; }
    public bool IgnoreFriendlyHits { get; set; }
    public bool NotShowOnStealthMeter { get; set; }
    public bool IsMount { get; set; }
    public string? Rider { get; set; }
    public bool Unconscious { get; private set; }
    public ActorKnock Knock => _knockLeft > 0f ? _knock : ActorKnock.Normal;
    public bool Staggered => _staggerLeft > 0f;
    public bool Timed => IsEssentialDown || _knockLeft > 0f || _staggerLeft > 0f;

    private ActorKnock _knock;
    private float _knockLeft;
    private float _staggerLeft;
    private float _downFor;

    public event Action<ActorState>? Died;

    public void SetHealth(float max)
    {
        if (!float.IsFinite(max) || max <= 0f) throw new ArgumentOutOfRangeException(nameof(max));
        MaxHealth = max;
        Health = max;
    }

    public bool Damage(float amount, string? source, Action? hit = null, bool fromPlayer = false)
    {
        if (IsDead || Protection == ActorProtection.Invulnerable || Health is not { } health || !float.IsFinite(amount) || amount <= 0f) return false;
        bool floored = Protection == ActorProtection.Essential || (Protection == ActorProtection.Protected && !fromPlayer);
        Health = Math.Max(floored ? Math.Min(health, 1f) : 0f, health - amount);
        try { hit?.Invoke(); }
        finally
        {
            if (!IsDead && Health <= 0f) Die(source);
            else if (Protection == ActorProtection.Essential && Health <= 1f && Life == ActorLife.Alive) GoDown();
        }
        return true;
    }

    public bool Heal(float amount)
    {
        if (IsDead || !float.IsFinite(amount) || amount <= 0f || Health is not { } health || MaxHealth is not { } max || health >= max) return false;
        Health = Math.Min(max, health + amount);
        return true;
    }

    public bool SetKnock(ActorKnock knock, float seconds)
    {
        if (IsDead || !float.IsFinite(seconds) || seconds <= 0f) return false;
        _knock = knock;
        _knockLeft = knock == ActorKnock.Normal ? 0f : seconds;
        return true;
    }

    public bool Stagger(float seconds)
    {
        if (IsDead || !float.IsFinite(seconds) || seconds <= 0f) return false;
        _staggerLeft = seconds;
        return true;
    }

    public void Tick(float seconds, float recoverSeconds, float regainFraction)
    {
        if (!float.IsFinite(seconds) || seconds <= 0f) return;
        _knockLeft = Math.Max(0f, _knockLeft - seconds);
        _staggerLeft = Math.Max(0f, _staggerLeft - seconds);
        if (Life != ActorLife.EssentialDown || NoBleedoutRecovery) return;
        _downFor += seconds;
        if (_downFor < recoverSeconds || Health is not { } health || MaxHealth is not { } max) return;
        Health = Math.Max(health, max * Math.Clamp(regainFraction, 0f, 1f));
        Life = ActorLife.Alive;
        _downFor = 0f;
    }

    public bool Kill(string? source)
    {
        if (IsDead) return false;
        Health = 0f;
        Die(source);
        return true;
    }

    public bool Slay(string? source, bool fromPlayer)
    {
        if (Health is { } health && health > 0f) return Damage(health, source, null, fromPlayer);
        bool killable = Protection == ActorProtection.None || (Protection == ActorProtection.Protected && fromPlayer);
        return killable && Kill(source);
    }

    public bool SetUnconscious(bool on)
    {
        if (IsDead || Unconscious == on) return false;
        Unconscious = on;
        return true;
    }

    public bool RestoreHealth(float health, ActorLife life)
    {
        if (IsDead || life == ActorLife.Dead || MaxHealth is not { } max || !float.IsFinite(health) || health <= 0f) return false;
        Health = Math.Min(health, max);
        Life = life;
        _downFor = 0f;
        return true;
    }

    public void RestoreDead()
    {
        Health = 0f;
        Life = ActorLife.Dead;
    }

    public void RestoreAlive()
    {
        Life = ActorLife.Alive;
        Health = MaxHealth;
        Killer = null;
        Unconscious = false;
        _knockLeft = 0f;
        _staggerLeft = 0f;
        _downFor = 0f;
    }

    private void GoDown()
    {
        Life = ActorLife.EssentialDown;
        _downFor = 0f;
    }

    private void Die(string? source)
    {
        Life = ActorLife.Dead;
        Killer = source;
        Died?.Invoke(this);
    }
}

public static class ActorSpawnRules
{
    // Invariant: bits are NPC_ ACBS ConfigurationFlags 1 Essential, 11 Protected, 31 Invulnerable (Radicle docs/NPCS.md); Essential wins over Protected.
    internal static ActorProtection ProtectionOf(uint configurationFlags) =>
        (configurationFlags & InvulnerableBit) != 0 ? ActorProtection.Invulnerable
        : (configurationFlags & EssentialBit) != 0 ? ActorProtection.Essential
        : (configurationFlags & ProtectedBit) != 0 ? ActorProtection.Protected
        : ActorProtection.None;

    internal static int SexOf(uint configurationFlags) => (configurationFlags & FemaleBit) != 0 ? 1 : 0;

    internal static uint BitOf(ActorBaseFlag flag) => flag switch
    {
        ActorBaseFlag.Essential => EssentialBit,
        ActorBaseFlag.Protected => ProtectedBit,
        ActorBaseFlag.Invulnerable => InvulnerableBit,
        _ => UniqueBit,
    };

    internal static uint WithEssential(uint flags, bool on) => on ? (flags | EssentialBit) & ~ProtectedBit : flags & ~EssentialBit;

    internal static uint WithProtected(uint flags, bool on) => on ? (flags | ProtectedBit) & ~EssentialBit : flags & ~ProtectedBit;

    internal static uint WithInvulnerable(uint flags, bool on) => on ? flags | InvulnerableBit : flags & ~InvulnerableBit;

    internal const uint FemaleBit = 1u;
    internal const uint EssentialBit = 1u << 1;
    internal const uint UniqueBit = 1u << 5;
    internal const uint ProtectedBit = 1u << 11;
    internal const uint InvulnerableBit = 1u << 31;

    internal static float? ProvenHealth(float? health) => health is { } value && float.IsFinite(value) && value > 0f ? value : null;

    internal static ActorState StateFor(ushort level, string? levelUnresolved, float? health, ActorProtection? protection, double? resistance = null)
    {
        var state = new ActorState(level, levelUnresolved);
        if (resistance is { } armor) state.SetResistance(armor);
        if (levelUnresolved == null && ProvenHealth(health) is { } proven && protection is { } known)
        {
            state.Protection = known;
            state.SetHealth(proven);
        }
        return state;
    }
}

public sealed class ActorBaseFlagStore(Func<string, uint?> read, Func<string, IEnumerable<ActorState>> live) : IActorBaseHost
{
    private readonly Dictionary<string, uint> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public ActorProtection? OverriddenProtection(string baseKey) =>
        _overrides.TryGetValue(baseKey, out var flags) ? ActorSpawnRules.ProtectionOf(flags) : null;

    public void Clear() => _overrides.Clear();

    public bool TryGetFlag(string baseKey, ActorBaseFlag flag, out bool value)
    {
        value = false;
        if (FlagsOf(baseKey) is not { } flags) return false;
        value = (flags & ActorSpawnRules.BitOf(flag)) != 0;
        return true;
    }

    public bool TrySetFlag(string baseKey, ActorBaseFlag flag, bool value)
    {
        if (flag == ActorBaseFlag.Unique || FlagsOf(baseKey) is not { } flags) return false;
        flags = flag switch
        {
            ActorBaseFlag.Essential => ActorSpawnRules.WithEssential(flags, value),
            ActorBaseFlag.Protected => ActorSpawnRules.WithProtected(flags, value),
            _ => ActorSpawnRules.WithInvulnerable(flags, value),
        };
        _overrides[baseKey] = flags;
        var protection = ActorSpawnRules.ProtectionOf(flags);
        foreach (var state in live(baseKey)) state.Protection = protection;
        return true;
    }

    private uint? FlagsOf(string baseKey) => _overrides.TryGetValue(baseKey, out var flags) ? flags : read(baseKey);
}

public static class ActorResistance
{
    internal static double For(ActorState state, string npcKey, Func<string, double?> read)
    {
        if (state.ResistanceProven) return state.Resistance;
        if (read(npcKey) is not { } resistance) return 0;
        state.SetResistance(resistance);
        return resistance;
    }

    internal static bool Damage(ActorState state, string npcKey, Func<string, double?> read, float amount, string? attacker, Action? hit = null, bool fromPlayer = false) =>
        state.Damage((float)ArmorMitigation.Mitigate(amount, For(state, npcKey, read)), attacker, hit, fromPlayer);
}

// Requires: main thread; find returns the actor's ActorState or null, all lists every live actor state (the on-mount answer scans mounts for this rider).
public sealed class ActorStateAccess(Func<string, ActorState?> find, Func<IEnumerable<ActorState>> all) : IActorStateAccess
{
    public bool TrySet(string refKey, ActorStateFlag flag, bool value)
    {
        if (find(refKey) is not { } state) return false;
        if (flag == ActorStateFlag.CanSpeakWhenDown) state.CanSpeakWhenDown = value;
        else if (flag == ActorStateFlag.IgnoreFriendlyHits) state.IgnoreFriendlyHits = value;
        else if (flag == ActorStateFlag.NotShowOnStealthMeter) state.NotShowOnStealthMeter = value;
        else if (flag == ActorStateFlag.Essential) state.SetEssential(value);
        else if (flag == ActorStateFlag.Protected) state.SetProtected(value);
        else state.NoBleedoutRecovery = value;
        return true;
    }

    public bool TryGet(string refKey, ActorStateQuery query, out bool value)
    {
        value = false;
        if (query == ActorStateQuery.OnMount)
        {
            value = all().Any(mount => mount.IsMount && mount.Rider == refKey);
            return true;
        }
        if (find(refKey) is not { } state) return false;
        value = query switch
        {
            ActorStateQuery.BleedingOut => state.IsEssentialDown,
            ActorStateQuery.BeingRidden => state.Rider is not null,
            ActorStateQuery.Essential => state.Protection == ActorProtection.Essential,
            _ => state.NoBleedoutRecovery,
        };
        return true;
    }
}

public sealed class ActorCombatAccess(
    Func<string, ActorState?> find,
    Func<string, NpcCombatBrain?> brainOf,
    Func<string, string?> aggroOf,
    Action<string> clearAggro,
    Func<IEnumerable<string>> everyone,
    Action<string> revive,
    Func<string, string> toEngine,
    Func<string, string> toScript,
    string playerKey) : IActorCombatControl
{
    public bool IsLive(string actorKey) => find(actorKey) is not null;

    public bool Kill(string actorKey, string? killerKey)
    {
        if (find(actorKey) is not { } state) return false;
        var source = killerKey is null ? null : toEngine(killerKey);
        state.Slay(source, source == playerKey);
        return true;
    }

    public bool Resurrect(string actorKey)
    {
        if (find(actorKey) is not { } state) return false;
        if (state.IsDead) revive(actorKey);
        return true;
    }

    public bool TryIsInCombat(string actorKey, out bool value)
    {
        value = false;
        if (find(actorKey) is null) return false;
        value = brainOf(actorKey)?.Engaged == true || aggroOf(actorKey) is not null;
        return true;
    }

    public string? CombatTarget(string actorKey)
    {
        if (find(actorKey) is null) return null;
        var target = brainOf(actorKey) is { Engaged: true, Target: { } held } ? held : aggroOf(actorKey);
        return target is null ? null : toScript(target);
    }

    public void StopCombat(string actorKey)
    {
        clearAggro(actorKey);
        brainOf(actorKey)?.Reset();
    }

    public bool StopCombatAgainst(string actorKey)
    {
        var engine = toEngine(actorKey);
        if (find(actorKey) is null && engine != playerKey) return false;
        StopCombat(actorKey);
        foreach (var other in everyone().ToArray())
            if (brainOf(other)?.Target == engine || aggroOf(other) == engine) StopCombat(other);
        return true;
    }

    public string? Killer(string actorKey) => find(actorKey)?.Killer is { } killer ? toScript(killer) : null;

    public bool TryIsUnconscious(string actorKey, out bool value)
    {
        value = false;
        if (find(actorKey) is not { } state) return false;
        value = !state.IsDead && state.Unconscious;
        return true;
    }

    public bool SetUnconscious(string actorKey, bool unconscious, out bool changed)
    {
        changed = false;
        if (find(actorKey) is not { } state) return false;
        changed = state.SetUnconscious(unconscious);
        return true;
    }
}

public sealed class PlayerEnemyFactions : IPlayerEnemyFactions
{
    private readonly HashSet<string> _flagged = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _flagged.Count;

    public int Version { get; private set; }

    public bool IsEnemy(string factionKey) => _flagged.Contains(factionKey);

    public void Set(string factionKey, bool enemy)
    {
        if (enemy ? _flagged.Add(factionKey) : _flagged.Remove(factionKey)) Version++;
    }

    public bool CoversAny(Func<string, bool> isMember) => _flagged.Any(isMember);

    public void Clear()
    {
        _flagged.Clear();
        Version++;
    }
}

// Requires: main thread only; no Godot types here so the unit tests can link this file. isValid false reads as dead.
public sealed class ActorStateTarget(ActorState state, Func<float, bool>? damage = null, Func<bool>? isValid = null) : IEffectTarget
{
    public bool IsDead => state.IsDead || isValid?.Invoke() == false;

    public bool Tracks(string actorValue) => actorValue == VitalsEffects.HealthValue;

    public bool Change(string actorValue, double amount)
    {
        if (IsDead || !Tracks(actorValue) || !double.IsFinite(amount) || amount == 0 || state.Health is not { } before) return false;
        var step = (float)Math.Abs(amount);
        if (amount < 0) _ = damage?.Invoke(step) ?? state.Damage(step, null);
        else state.Heal(step);
        return state.Health != before;
    }
}

// Requires: main thread; a reference with no ledger row is frozen from baseStacks, and has no inventory when that answers null.
public sealed class LedgerInventoryAccess(ContainerLedger ledger, PlayerItems player, Func<string, bool> isPlayer,
    Func<string, IReadOnlyList<InventoryStack>?>? baseStacks = null, Action<string, PlayerItems>? existingRow = null) : IReferenceInventoryAccess
{
    public LedgerInventoryAccess(ContainerLedger ledger, PlayerItems player, Func<string, bool> isPlayer,
        Func<string, ActorSetup?> readActor, Func<string, IReadOnlyList<InventoryStack>?> containerStacks, Func<string, bool> isDead)
        : this(ledger, player, isPlayer, refKey => ActorInventory.BaseStacks(readActor(refKey), () => containerStacks(refKey)),
            (refKey, held) => ActorInventory.ApplyDeathStacksIfDead(ledger, refKey, held, () => isDead(refKey), () => readActor(refKey)))
    {
    }

    private PlayerItems? Of(string refKey)
    {
        if (isPlayer(refKey)) return player;
        if (ledger.Find(refKey) is { } held)
        {
            existingRow?.Invoke(refKey, held);
            return held;
        }
        if (baseStacks?.Invoke(refKey) is not { } stacks) return null;
        var seeded = ledger.Freeze(refKey, stacks);
        existingRow?.Invoke(refKey, seeded);
        return seeded;
    }

    public bool TryAdd(string refKey, string itemKey, int count)
    {
        if (count <= 0 || Of(refKey) is not { } items) return false;
        var state = items.NewState(itemKey);
        if (!items.CanAdd(itemKey, state, count)) return false;
        items.Add(itemKey, state, count);
        return true;
    }

    public int Count(string refKey, string? itemKey) =>
        Of(refKey) is not { } items ? 0 : itemKey is null ? items.Entries.Sum(entry => entry.Count) : items.CountOf(itemKey);

    public IReadOnlyList<(string Item, int Count)> Held(string refKey) =>
        Of(refKey) is not { } items ? Array.Empty<(string, int)>() : items.Stacks.Select(stack => (stack.Id, stack.Count)).ToArray();

    public int Move(string refKey, string? toRefKey, string? itemKey, int count)
    {
        if (Of(refKey) is not { } source) return 0;
        PlayerItems? target = null;
        if (toRefKey is not null && ((target = Of(toRefKey)) is null || ReferenceEquals(target, source))) return 0;
        if (itemKey is not null)
        {
            var moved = Math.Min(count, source.CountOf(itemKey));
            return moved > 0 && source.MoveTo(target, itemKey, moved) ? moved : 0;
        }
        var all = source.Entries.ToArray();
        var total = all.Sum(entry => (long)entry.Count);
        if (target is not null && all.GroupBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Sum(entry => (long)entry.Count) > int.MaxValue - target.CountOf(group.Key))) return 0;
        foreach (var entry in all) target?.Add(entry.Id, entry.State, entry.Count);
        source.Clear();
        return (int)Math.Min(total, int.MaxValue);
    }
}

public readonly record struct SpawnChoice(string NpcKey, string BaseType, bool Leveled);

// Invariant: no Godot types and no record reads here, so the placed-versus-chosen decision stays unit-testable.
public static class SpawnIdentity
{
    public const string LeveledType = "LeveledNpc";

    // Requires: a pinned choice wins over a fresh pick; null means a leveled marker gave no NPC_ and spawns no puppet; a leveled marker with no pin and no pick seam keeps its list key and type.
    public static SpawnChoice? Choose(string baseType, string baseKey, string? pinned, Func<string?>? pick)
    {
        if (baseType != LeveledType) return new SpawnChoice(baseKey, baseType, false);
        string? chosen = pinned is { Length: > 0 } ? pinned : pick?.Invoke();
        if (chosen is null && pick is null) return new SpawnChoice(baseKey, baseType, false);
        return chosen is { Length: > 0 } ? new SpawnChoice(chosen, "Npc", true) : null;
    }

    public static string KeyOf(string baseKey, string? resolved) => string.IsNullOrEmpty(resolved) ? baseKey : resolved;

    // Requires: the reference's own attachments win over a chosen attachment of the same name, because one owner cannot hold a script twice; null when nothing remains.
    public static string? MergeScripts(string? ownMetadata, IReadOnlyList<ScriptAttachment> chosen)
    {
        var own = ScriptAttachments.Parse(ownMetadata);
        var merged = chosen.Where(script => !own.Any(item => string.Equals(item.Name, script.Name, StringComparison.OrdinalIgnoreCase))).Concat(own).ToList();
        return merged.Count == 0 ? null : ScriptAttachments.ToMetadataJson(merged);
    }
}
