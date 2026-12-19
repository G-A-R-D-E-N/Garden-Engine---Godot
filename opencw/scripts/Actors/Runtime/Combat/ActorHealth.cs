using System;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class ActorHealth
{
    private static readonly ActorHealthBridge Bridge = new(new GameLoaderActorHealthHost());

    public static IRagdollDismemberService RagdollService() => ActorCombatPuppet.RagdollService();

    public static float? Read(RadicleKey key) => Bridge.Read(key);
    public static float? Read(RecordSource records, RadicleKey key) => Bridge.Read(records, key);
    public static float? ReadResistance(RadicleKey key) => Bridge.ReadResistance(key);
    public static float? ReadResistance(RecordSource records, RadicleKey key) => Bridge.ReadResistance(records, key);
    public static DamageResistanceProfile? ReadResistanceProfile(RadicleKey key) => Bridge.ReadResistanceProfile(key);
    public static DamageResistanceProfile? ReadResistanceProfile(RecordSource records, RadicleKey key) => Bridge.ReadResistanceProfile(records, key);
    public static ActorProtection? ReadProtection(RadicleKey key) => Bridge.ReadProtection(key);
    public static ActorProtection? ReadProtection(RecordSource records, RadicleKey key) => Bridge.ReadProtection(records, key);
    public static uint? ReadConfigurationFlags(RadicleKey key) => Bridge.ReadConfigurationFlags(key);
    internal static ActorProtection ProtectionOf(uint configurationFlags) => Bridge.ProtectionOf(configurationFlags);
}

public interface IActorHealthHost
{
    bool TryRead<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null);
}

internal sealed class GameLoaderActorHealthHost : IActorHealthHost
{
    public bool TryRead<T>(Func<RecordSource, T> read, out T value, Action<Exception>? onError = null) =>
        PlayRecordAccess.TryReadRecords(read, out value, onError);
}

public sealed class ActorHealthBridge
{
    private readonly IActorHealthHost _host;

    public ActorHealthBridge(IActorHealthHost host) => _host = host ?? throw new ArgumentNullException(nameof(host));

    private const string HealthEditorId = "Health";
    private const string ResistanceEditorId = "DamageResist";

    public float? Read(RadicleKey key)
    {
        try { return _host.TryRead(records => Read(records, key), out var value) ? value : null; }
        catch (Exception) { return null; }
    }

    public float? Read(RecordSource records, RadicleKey key) => ActorValues.RecordBase(records, key, HealthEditorId);

    public float? ReadResistance(RadicleKey key) =>
        _host.TryRead(records => ReadResistance(records, key), out var value) ? value : null;

    public float? ReadResistance(RecordSource records, RadicleKey key) =>
        ReadResistanceProfile(records, key)?.ResistanceOf(DamageType.Ballistic) is { } value && value > 0 ? (float)value : ReadAvifBase(records, key, ResistanceEditorId);

    public DamageResistanceProfile? ReadResistanceProfile(RadicleKey key) =>
        _host.TryRead(records => ReadResistanceProfile(records, key), out var value) ? value : null;

    public DamageResistanceProfile? ReadResistanceProfile(RecordSource records, RadicleKey key)
    {
        if (records.Winner(key) is not { } npc) return null;
        _ = npc;
        var ballistic = ReadAvifBase(records, key, DamageResistanceProfile.BallisticValue);
        var energy = ReadAvifBase(records, key, DamageResistanceProfile.EnergyValue);
        var radiation = ReadAvifBase(records, key, DamageResistanceProfile.RadiationValue);
        var poison = ReadAvifBase(records, key, DamageResistanceProfile.PoisonValue);
        if (ballistic is null && energy is null && radiation is null && poison is null) return null;
        return new DamageResistanceProfile(ballistic ?? 0, energy ?? 0, radiation ?? 0, poison ?? 0);
    }

    private float? ReadAvifBase(RecordSource records, RadicleKey key, string editorId)
    {
        if (records.Winner(key) is not { } npc || records.FindEditorId(editorId, "AVIF") is not { } avif) return null;
        var read = records.Environment.ActorValueBase(npc, records.Info(avif).FormKey);
        return read.Evidence == Radicle.Interop.Native.AvEvidence.RecordStored ? (float)read.Base : null;
    }

    public ActorProtection? ReadProtection(RadicleKey key)
    {
        try { return _host.TryRead(records => ReadProtection(records, key), out var value) ? value : null; }
        catch (Exception) { return null; }
    }

    public ActorProtection? ReadProtection(RecordSource records, RadicleKey key) =>
        ReadConfigurationFlags(records, key) is { } flags ? ProtectionOf(flags) : null;

    public uint? ReadConfigurationFlags(RadicleKey key)
    {
        try { return _host.TryRead(records => ReadConfigurationFlags(records, key), out var value) ? value : null; }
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
        Exception? failure = null;
        if (PlayRecordAccess.TryReadRecords(records => Read(records, key), out var value, ex =>
            {
                failure = ex;
                GD.PushWarning($"ActorLevel.Read record read failed: {ex.Message}");
            }))
            return value;
        return Stand(failure is null ? "Radicle is not available (no load order)" : $"Radicle is not available ({failure.GetType().Name})");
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
    internal delegate bool DeadReader(PapyrusOwnerId owner, out bool dead);

    internal static DeadReader? TryReadDead { get; set; }

    public bool TryIsDead(PapyrusOwnerId owner, out bool dead)
    {
        if (TryReadDead is { } read) return read(owner, out dead);
        dead = false;
        return false;
    }
}

public static class ActorValues
{
    public const string Agility = "Agility";
    public const string Perception = "Perception";
    public const string Charisma = "Charisma";
    public const string Luck = "Luck";

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> MissingKeys = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int SessionId, string EditorId), string> KeyCache = new();

    /* Requires: a record read is held; a stat with no AVIF record gets its canonical Fallout4.esm key. */
    public static string KeyFor(RecordSource records, string editorId)
    {
        int sessionId = GameLoader.SessionId;
        var cacheKey = (sessionId, editorId);
        if (sessionId > 0 && KeyCache.TryGetValue(cacheKey, out var cached)) return cached;
        if (records.FindEditorId(editorId, "AVIF") is { } avif)
        {
            var found = RecordKey.Format(records.Info(avif).FormKey);
            if (sessionId > 0) KeyCache[cacheKey] = found;
            return found;
        }
        if (MissingKeys.TryAdd(editorId, true))
            GD.PushWarning($"[Actors] no AVIF record named {editorId}; using its canonical Fallout4.esm key");
        var fallback = SpecialAllocationFactory.FormKeyFor(editorId);
        if (sessionId > 0) KeyCache[cacheKey] = fallback;
        return fallback;
    }

    public static string? EngineName(RadicleKey key)
    {
        var formatted = RecordKey.Format(key);
        foreach (var (name, known) in SpecialAllocationFactory.CanonicalFormKeys)
            if (known.Equals(formatted, StringComparison.OrdinalIgnoreCase)) return name;
        return null;
    }

    /* Constraint: only a value the NPC_ record itself stores counts; a calculated or unproven base is refused, never guessed. */
    public static float? RecordBase(RecordSource records, RadicleKey npc, string actorValueEditorId) =>
        RecordStored(records, npc, actorValueEditorId) is { } value && value > 0 ? value : null;

    /* Constraint: the live S.P.E.C.I.A.L. value wins, because character creation writes it there and never to the player record. */
    public static float? PlayerBase(RecordSource records, RadicleKey player, string actorValueEditorId) =>
        (LiveSpecial(records, actorValueEditorId) ?? RecordBase(records, player, actorValueEditorId)) is { } value ? (float)ActorProgressionPort.Current.EffectiveSpecial(actorValueEditorId, value) : null;

    internal static float? LiveSpecial(RecordSource records, string actorValueEditorId)
    {
        if (!PlayerSpecialRows.Ids.Contains(actorValueEditorId)) return null;
        var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        var actors = ScriptRuntimeAccess.Of(node)?.Session?.Services?.ActorState;
        var live = PlayerSpecialRows.LiveOr(actors, PlayerIdentity.PlayerRefKey, id => KeyFor(records, id), _ => null)(actorValueEditorId);
        return live is { } value && double.IsFinite(value) && value > 0 ? (float)value : null;
    }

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

    public static double PlayerLuck(RecordSource records)
    {
        if (ActorRegistry.Player?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return 0;
        using var playerBase = node.GetMeta(NpcPuppetMeta.BaseKeyMeta, "");
        return PlayRecordAccess.TryParseFormKey(playerBase.AsString(), out var key)
            ? PlayerBase(records, key, Luck) ?? 0
            : 0;
    }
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

    
    public static void EnsureCurve()
    {
        if (!GameLoader.HasLoadOrder || _curveSession == GameLoader.SessionId) return;
        int? skull = null;
        var synced = false;
        var loaded = PlayRecordAccess.TryReadRecords(records =>
        {
            OpenCommonwealth.UI.Menus.BookAndSleepHost.Current.SyncXpCurve(new RadicleRecordReader(records));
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
        ActorProgressionPort.Current.AddExperience(direct ? amount : WithActiveEffects(amount));
    }

    private static long WithActiveEffects(long amount)
    {
        if (OpenCommonwealth.Lighting.EnvironmentController.Active is not { } environment || PapyrusRuntime.Find(environment) is not { } runtime) return amount;
        PapyrusActorServiceWiring.SettleSpellTime(runtime.ActiveMagicEffects);
        if (PlayRecordAccess.TryReadRecords(records => ActiveSpellEffects.Experience(new RadicleRecordReader(records), runtime.ActiveMagicEffects, PlayerIdentity.PlayerRefKey, amount),
                out var scaled, ex => GD.PushWarning($"PlayerXp.Reward effect read failed: {ex.Message}"))) return (long)Math.Round(scaled);
        GD.PushWarning($"PlayerXp.Reward could not read the active effects; {amount} xp was granted unscaled");
        return amount;
    }

    public static long TotalFor(int level)
    {
        EnsureCurve();
        return ActorProgressionPort.Current.TotalExperienceForLevel(level);
    }

    public static void Kill(ushort level, string? levelUnresolved)
    {
        if (ActorProgressionPort.Current.KillExperienceOf(level, levelUnresolved) is { } amount) Reward(amount, false);
    }
}

/* Requires: main thread; the base is the NPC_ record value, else the AVIF default, with no race or derived modifier. */
internal static class RadicleActorValueBase
{
    internal static Func<string, string?>? RuntimeBaseKeyReader { get; set; }
    public static double? Read(string reference, string actorValue, out string source)
    {
        source = "";
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(actorValue, out RadicleKey avif)) return null;
        var label = "";
        var value = PlayRecordAccess.TryReadRecords<double?>(records =>
        {
            var editorId = records.Winner(avif) is not { } avifRecord ? ActorValues.EngineName(avif)
                : records.Info(avifRecord) is { Signature: "AVIF" } info ? info.EditorId : null;
            if (editorId is null) return null;
            var ai = ActorRegistry.Find(reference)?.NpcKey is { } resolved && GameLoader.TryParseKey(resolved, out RadicleKey live) ? live : NpcOf(reference, records);
            if (ai is { } owner && ServicesNpcCombatRuntimePort.AiValue(records, owner, editorId) is { } trait)
            {
                label = $"the NPC_ AI data of {owner}";
                return trait;
            }
            if (NpcOf(reference, records) is { } npc && ActorValues.RecordStoredByKey(records, npc, avif) is { } stored)
            {
                label = $"the NPC_ record {npc}";
                return stored;
            }
            return ActorProgressionPort.Current.ReadAvifDefault(records, avif, out label);
        }, out var found, ex => GD.PushWarning($"RadicleActorValueBase.Read record read failed: {ex.Message}")) ? found : null;
        source = label;
        return value;
    }

    private static RadicleKey? NpcOf(string reference, RecordSource records)
    {
        if (GameLoader.TryParseKey(reference, out RadicleKey parsed) && records.Winner(parsed) is { } record)
        {
            if (records.Info(record).Signature == "NPC_") return parsed;
            if (records.Environment.PlacedReference(record).Base is { } basis && records.Winner(basis) is { } baseRecord && records.Info(baseRecord).Signature == "NPC_") return basis;
        }
        if (RuntimeBaseKeyReader?.Invoke(reference) is { } key && GameLoader.TryParseKey(key, out RadicleKey runtime)) return runtime;
        return null;
    }
}
