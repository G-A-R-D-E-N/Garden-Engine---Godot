using System;
using Godot;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services;
using Radicle.Interop;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class ActorHealth
{
    private static readonly ActorHealthBridge Bridge = new(new GameLoaderActorHealthHost());

    public static float? Read(RadicleKey key) => Bridge.Read(key);
    public static float? Read(RecordSource records, RadicleKey key) => Bridge.Read(records, key);
    public static float? ReadResistance(RadicleKey key) => Bridge.ReadResistance(key);
    public static float? ReadResistance(RecordSource records, RadicleKey key) => Bridge.ReadResistance(records, key);
    public static ActorProtection? ReadProtection(RadicleKey key) => Bridge.ReadProtection(key);
    public static ActorProtection? ReadProtection(RecordSource records, RadicleKey key) => Bridge.ReadProtection(records, key);
    public static uint? ReadConfigurationFlags(RadicleKey key) => Bridge.ReadConfigurationFlags(key);
    internal static ActorProtection ProtectionOf(uint configurationFlags) => Bridge.ProtectionOf(configurationFlags);
}

public interface IActorHealthHost
{
    RecordSource Records { get; }
    bool EnterRead();
    void ExitRead(bool entered);
}

internal sealed class GameLoaderActorHealthHost : IActorHealthHost
{
    public RecordSource Records => GameLoader.Records;
    public bool EnterRead()
    {
        if (GameLoader.EnvLifetime.IsReadLockHeld || GameLoader.EnvLifetime.IsWriteLockHeld) return false;
        GameLoader.EnvLifetime.EnterReadLock();
        return true;
    }

    public void ExitRead(bool entered)
    {
        if (entered) GameLoader.EnvLifetime.ExitReadLock();
    }
}

public sealed class ActorHealthBridge
{
    private readonly IActorHealthHost _host;

    public ActorHealthBridge(IActorHealthHost host) => _host = host ?? throw new ArgumentNullException(nameof(host));

    private const string HealthEditorId = "Health";
    private const string ResistanceEditorId = "DamageResist";

    public float? Read(RadicleKey key)
    {
        try { return Read(_host.Records, key); }
        catch (Exception) { return null; }
    }

    public float? Read(RecordSource records, RadicleKey key) => ActorValues.RecordBase(records, key, HealthEditorId);

    public float? ReadResistance(RadicleKey key)
    {
        var entered = _host.EnterRead();
        try { return ReadResistance(_host.Records, key); }
        finally { _host.ExitRead(entered); }
    }

    public float? ReadResistance(RecordSource records, RadicleKey key)
    {
        if (records.Winner(key) is not { } npc || records.FindEditorId(ResistanceEditorId, "AVIF") is not { } avif) return null;
        var read = records.Environment.ActorValueBase(npc, records.Info(avif).FormKey);
        return read.Evidence == Radicle.Interop.Native.AvEvidence.RecordStored ? (float)read.Base : null;
    }

    public ActorProtection? ReadProtection(RadicleKey key)
    {
        try { return ReadProtection(_host.Records, key); }
        catch (Exception) { return null; }
    }

    public ActorProtection? ReadProtection(RecordSource records, RadicleKey key) =>
        ReadConfigurationFlags(records, key) is { } flags ? ProtectionOf(flags) : null;

    public uint? ReadConfigurationFlags(RadicleKey key)
    {
        try { return ReadConfigurationFlags(_host.Records, key); }
        catch (Exception) { return null; }
    }

    public uint? ReadConfigurationFlags(RecordSource records, RadicleKey key)
    {
        try { return records.Winner(key) is { } npc ? records.Environment.NpcGameplay(npc).ConfigurationFlags : null; }
        catch (Exception) { return null; }
    }

    internal ActorProtection ProtectionOf(uint configurationFlags) => ActorSpawnRules.ProtectionOf(configurationFlags);
}

public readonly record struct ActorLevelResult(ushort Level, string? Unresolved);

public static class ActorLevel
{
    public const ushort Fallback = 1;

    private const string MultiplierReason = "PC Level Mult is set, so the level is a multiplier of the player level";

    public static ActorLevelResult Read(RadicleKey key)
    {
        try { return Read(GameLoader.Records, key); }
        catch (Exception ex) { return Stand($"Radicle is not available ({ex.GetType().Name})"); }
    }

    public static ActorLevelResult Read(RecordSource records, RadicleKey key, uint? playerLevel = null,
                                        int levelModifier = 0, RadicleKey? encounterZone = null)
    {
        try
        {
            if (records.Winner(key) is not { } record) return Stand("no winning NPC_ record in the load order");
            if (playerLevel is null && records.Environment.NpcGameplay(record).LevelIsMultiplier) return Stand(MultiplierReason);
            return Translate(records.Environment.ActorLevelForSpawn(record, playerLevel ?? PlayerLevelSource.Current, levelModifier, encounterZone), playerLevel);
        }
        catch (Radicle.Interop.RadicleException ex) { return Stand($"Radicle refused the NPC_ level read ({ex.Message})"); }
        catch (Exception ex) { return Stand($"Radicle is not available ({ex.GetType().Name})"); }
    }

    internal static ActorLevelResult Translate(Radicle.Interop.ActorLevelResult level, uint? playerLevel) =>
        level.Reason == Radicle.Interop.Native.LevelReason.Fixed && level.Level is > 0 and <= ushort.MaxValue
            ? new ActorLevelResult((ushort)level.Level, null)
            : Stand(level.Reason switch
            {
                Radicle.Interop.Native.LevelReason.TemplateStatsUnproven => "the NPC_ takes its stats from a template",
                Radicle.Interop.Native.LevelReason.XlcmUnproven => "a level modifier makes the level unproven",
                Radicle.Interop.Native.LevelReason.LevelMultUnproven => MultiplierReason,
                Radicle.Interop.Native.LevelReason.ZoneUnproven => "the encounter zone level is unproven",
                _ => playerLevel is { } known
                    ? $"the NPC_ level is {level.Level} at player level {known}"
                    : $"the NPC_ level is {level.Level} at an unknown player level",
            });

    private static ActorLevelResult Stand(string reason) => new(Fallback, reason);
}

public sealed class ActorLifeSource : IActorLifeSource
{
    public bool TryIsDead(PapyrusOwnerId owner, out bool dead)
    {
        dead = false;
        if (ActorRegistry.Find(owner) is not { } actor || !GodotObject.IsInstanceValid(actor.Node) || ActorCombat.Of(actor.Node) is not { } combat) return false;
        dead = combat.State.IsDead;
        return true;
    }
}

public static class ActorValues
{
    public const string Agility = "Agility";
    public const string Perception = "Perception";
    public const string Charisma = "Charisma";

    /* Constraint: only a value the NPC_ record itself stores counts; a calculated or unproven base is refused, never guessed. */
    public static float? RecordBase(RecordSource records, RadicleKey npc, string actorValueEditorId) =>
        RecordStored(records, npc, actorValueEditorId) is { } value && value > 0 ? value : null;

    public static float? PlayerBase(RecordSource records, RadicleKey player, string actorValueEditorId) =>
        RecordBase(records, player, actorValueEditorId) is { } value ? (float)ActorProgressionPort.Current.EffectiveSpecial(actorValueEditorId, value) : null;

    /* Requires: returns the stored base including 0; null when the record stores none or the base is unproven. */
    public static float? RecordStored(RecordSource records, RadicleKey npc, string actorValueEditorId)
    {
        try
        {
            if (records.Winner(npc) is not { } record || records.FindEditorId(actorValueEditorId, "AVIF") is not { } avif) return null;
            var read = records.Environment.ActorValueBase(record, records.Info(avif).FormKey);
            return read.Evidence == Radicle.Interop.Native.AvEvidence.RecordStored ? (float)read.Base : null;
        }
        catch (Exception) { return null; }
    }

    /* Requires: the stored base including 0; null when the record stores none or the base is unproven. */
    public static double? RecordStoredByKey(RecordSource records, RadicleKey npc, RadicleKey actorValue)
    {
        try
        {
            if (records.Winner(npc) is not { } record) return null;
            var read = records.Environment.ActorValueBase(record, actorValue);
            return read.Evidence == Radicle.Interop.Native.AvEvidence.RecordStored ? read.Base : null;
        }
        catch (Exception) { return null; }
    }

    /* Requires: both keys parse; the thief is the player base record and the target the actor's resolved base record, its Perception taken through the Stats template chain. */
    public static (float ThiefAgility, float TargetPerception)? PickpocketSkills(RecordSource records, string playerBaseKey, string targetBaseKey) =>
        GameLoader.TryParseKey(playerBaseKey, out var player) && GameLoader.TryParseKey(targetBaseKey, out var target)
        && PlayerBase(records, player, Agility) is { } agility
        && ActorProgressionPort.Current.ResolvePickpocketTargetPerception(target, key => RecordStored(records, key, Perception), key => RadicleNpcRecords.For(records).TemplateSource(key, Radicle.Interop.Native.NpcTemplateSlot.Stats)) is { } perception
            ? (agility, perception)
            : null;

    /* Requires: the key is the player base record; null when the record does not store Charisma, and barter then keeps its 1:1 price. */
    public static float? PlayerCharisma(RecordSource records, string playerBaseKey) =>
        GameLoader.TryParseKey(playerBaseKey, out var player) ? PlayerBase(records, player, Charisma) : null;
}

public static class PlayerLevelSource
{
    /* Constraint: 1 as the FO4 new-game player level is UNVERIFIED (no source found). */
    public const ushort NewGameLevel = 1;

    private static ushort _current = NewGameLevel;

    /* Invariant: never 0, because Radicle rejects a player level of 0. */
    public static ushort Current
    {
        get => _current;
        set => _current = value == 0 ? (ushort)1 : value;
    }
}

public static class PlayerXp
{
    private static bool _installed;
    private static int _curveSession = -1;

    public static int? SkullLevelDifference { get; private set; }

    /* Requires: main thread only; one subscription for the process, so a second call changes nothing. */
    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        ActorProgressionPort.Current.SubscribeLevelChanged(level => PlayerLevelSource.Current = level);
    }

    /* Requires: main thread only; the read reuses a held GameLoader.EnvLifetime read lock. Reads the two level GMSTs once per load-order session, keeping the default curve without a load order. */
    public static void EnsureCurve()
    {
        if (!GameLoader.HasLoadOrder || _curveSession == GameLoader.SessionId) return;
        int? skull = null;
        var synced = false;
        var loaded = PlayRecordAccess.TryReadRecords(records =>
        {
            if (!ActorProgressionPort.Current.TrySyncCurve(records, out var diff, out var warnedDefault)) return;
            if (warnedDefault) GD.PushWarning("[Xp] iXPBase and iXPBumpBase are unreadable or invalid; using the default XP curve");
            skull = diff;
            synced = true;
        }, ex =>
        {
            _curveSession = GameLoader.SessionId;
            GD.PushWarning($"PlayerXp.EnsureCurve record read failed: {ex.Message}");
        });
        if (!loaded || !synced) return;
        _curveSession = GameLoader.SessionId;
        SkullLevelDifference = skull;
    }

    public static void Reward(long amount, bool direct)
    {
        EnsureCurve();
        ActorProgressionPort.Current.AddExperience(amount);
    }

    public static long TotalFor(int level)
    {
        EnsureCurve();
        return ActorProgressionPort.Current.TotalExperienceForLevel(level);
    }

    public static void Kill(ActorCombat combat)
    {
        if (ActorProgressionPort.Current.KillExperienceOf(combat.State.Level, combat.State.LevelUnresolved) is { } amount) Reward(amount, false);
    }
}

/* Requires: main thread; the base is the NPC_ record value, else the AVIF default, with no race or derived modifier. */
internal static class RadicleActorValueBase
{
    public static double? Read(string reference, string actorValue, out string source)
    {
        source = "";
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(actorValue, out RadicleKey avif)) return null;
        var label = "";
        var value = PlayRecordAccess.TryReadRecords<double?>(records =>
        {
            if (records.Winner(avif) is not { } avifRecord || records.Info(avifRecord).Signature != "AVIF") return null;
            if (NpcOf(reference) is { } npc && ActorValues.RecordStoredByKey(records, npc, avif) is { } stored)
            {
                label = $"the NPC_ record {npc}";
                return stored;
            }
            return ActorProgressionPort.Current.ReadAvifDefault(records, avif, out label);
        }, out var found, ex => GD.PushWarning($"RadicleActorValueBase.Read record read failed: {ex.Message}")) ? found : null;
        source = label;
        return value;
    }

    private static RadicleKey? NpcOf(string reference)
    {
        var records = GameLoader.Records;
        if (GameLoader.TryParseKey(reference, out RadicleKey parsed) && records.Winner(parsed) is { } record)
        {
            if (records.Info(record).Signature == "NPC_") return parsed;
            if (records.Environment.PlacedReference(record).Base is { } basis && records.Winner(basis) is { } baseRecord && records.Info(baseRecord).Signature == "NPC_") return basis;
        }
        if (ActorRegistry.Find(reference)?.Node is { } node && GameLoader.TryParseKey(NpcPuppetMeta.BaseKeyOf(node), out RadicleKey runtime)) return runtime;
        return null;
    }
}
