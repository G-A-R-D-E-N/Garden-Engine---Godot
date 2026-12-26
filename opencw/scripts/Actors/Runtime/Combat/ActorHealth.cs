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
        var radiation = ReadAvifBase(records, key, DamageResistanceProfile.RadiationExposureValue);
        var poison = ReadAvifBase(records, key, DamageResistanceProfile.PoisonValue);
        var fire = ReadAvifBase(records, key, DamageResistanceProfile.FireValue);
        var frost = ReadAvifBase(records, key, DamageResistanceProfile.FrostValue);
        var electric = ReadAvifBase(records, key, DamageResistanceProfile.ElectricValue);
        if (ballistic is null && energy is null && radiation is null && poison is null && fire is null && frost is null && electric is null) return null;
        return new DamageResistanceProfile(ballistic ?? 0, energy ?? 0, radiation ?? 0, poison ?? 0, fire ?? 0, frost ?? 0, electric ?? 0);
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

    /* Requires: a record read is held; a stat with no AVIF record takes its engine-hardcoded form key, else keeps its editor id. */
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
        var hardcoded = EngineHardcodedActorValues.KeyOf(editorId);
        var fallback = hardcoded ?? editorId;
        if (hardcoded is null && MissingKeys.TryAdd(editorId, true))
            GD.PushWarning($"[Actors] no AVIF record named {editorId}; using {fallback} as its key");
        if (sessionId > 0) KeyCache[cacheKey] = fallback;
        return fallback;
    }

    /* Constraint: only a value the NPC_ record itself stores counts; a calculated or unproven base is refused, never guessed. */
    public static float? RecordBase(RecordSource records, RadicleKey npc, string actorValueEditorId) =>
        RecordStored(records, npc, actorValueEditorId) is { } value && value > 0 ? value : null;

    public static bool TryRecordBase(RecordSource records, RadicleKey npc, string actorValueEditorId, out float? value)
    {
        try
        {
            if (records.Winner(npc) is not { } record || records.FindEditorId(actorValueEditorId, "AVIF") is not { } avif)
            {
                value = null;
                return true;
            }
            var read = records.Environment.ActorValueBase(record, records.Info(avif).FormKey);
            value = read.Evidence == Radicle.Interop.Native.AvEvidence.RecordStored && read.Base > 0 ? (float)read.Base : null;
            return true;
        }
        catch (Exception)
        {
            value = null;
            return false;
        }
    }

    /* Constraint: the live S.P.E.C.I.A.L. value wins, because character creation writes it there and never to the player record. */
    public static float? PlayerBase(RecordSource records, RadicleKey player, string actorValueEditorId) =>
        ComposePlayerSpecial(actorValueEditorId, LiveSpecial(records, actorValueEditorId), () => RecordBase(records, player, actorValueEditorId));

    public static float? EffectivePlayerSpecial(string actorValueEditorId, string actorValueKey, float? recordBase) =>
        ComposePlayerSpecial(actorValueEditorId, LiveSpecialByKey(actorValueEditorId, actorValueKey), () => recordBase);

    private static float? ComposePlayerSpecial(string actorValueEditorId, float? live, Func<float?> recordBase) =>
        (live ?? recordBase()) is { } value ? (float)ActorProgressionPort.Current.EffectiveSpecial(actorValueEditorId, value) : null;

    internal static float? LiveSpecial(RecordSource records, string actorValueEditorId) =>
        PlayerSpecialRows.Ids.Contains(actorValueEditorId)
            ? LiveSpecialByKey(actorValueEditorId, KeyFor(records, actorValueEditorId))
            : null;

    private static float? LiveSpecialByKey(string actorValueEditorId, string actorValueKey)
    {
        if (!PlayerSpecialRows.Ids.Contains(actorValueEditorId)) return null;
        var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        var actors = ScriptRuntimeAccess.Of(node)?.Session?.Services?.ActorState;
        var live = PlayerSpecialRows.LiveOr(actors, PlayerIdentity.PlayerRefKey, _ => actorValueKey, _ => null)(actorValueEditorId);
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
        catch (Exception)
        {
            PlayRecordAccess.NoteFailedRead();
            return null;
        }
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
        PlayerExperience.Current.LeveledUp += OnLeveledUp;
    }

    private static void OnLeveledUp(int level)
    {
        if (GameLoader.HasLoadOrder) PlayerWeaponRecords.EnsurePlayerHealth();
        if (PlayerHealth.Current is { Health: > 0 } vitals)
        {
            vitals.AddHealth(vitals.EffectiveMaxHealth);
            vitals.AddActionPoints(vitals.MaxActionPoints);
        }
        if (ActorRegistry.Player?.Node is not { } player || !GodotObject.IsInstanceValid(player)) return;
        var runtime = PapyrusRuntime.Find(player);
        runtime?.ActorValueOverlay.NotifyLevelChanged(PlayerIdentity.PlayerRefKey);
        OpenCommonwealth.Services.Audio.MenuSounds.PlayEditorId(player, "UILevelUp");
        runtime?.Flow.QueueEngineStoryEvent("OnStoryIncreaseLevel",
            [OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue.FromInt(level)]);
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

    public static event Action<IdiotSavantProc>? IdiotSavantTriggered;

    public static void Reward(double amount, bool direct, bool isKill = false)
    {
        if (!(amount > 0)) return;
        EnsureCurve();
        if (!direct)
        {
            PlayerPerkEntry.SettleSpells();
            amount = PlayerPerkEntry.Apply(PerkEntryPointEvaluator.ModExperience, WithIntelligence(amount));
            var nowSeconds = System.Environment.TickCount64 / 1000.0;
            var nowGameHours = OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock?.TotalHours ?? double.NaN;
            var idiotRank = ReadIdiotSavantRank();
            var intel = PlayerWeaponRecords.PlayerStatValue("Intelligence") ?? 1.0;
            amount = IdiotSavantState.Current.ResolveExperience(
                amount,
                idiotRank,
                intel,
                Random.Shared.NextDouble(),
                nowSeconds,
                isKill,
                out var proc,
                nowGameHours);
            if (proc is { } triggered)
                NotifyIdiotSavant(triggered);
        }
        ActorProgressionPort.Current.AddExperience((long)Math.Round(amount));
    }

    private static int ReadIdiotSavantRank() =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var perkKey = reader.FindEditorId("IdiotSavant01", "PERK")
                ?? reader.FindEditorId("IdiotSavant", "PERK");
            if (string.IsNullOrWhiteSpace(perkKey)) return 0;
            var rank = PlayerPerks.Current.RankOf(perkKey);
            if (rank > 0) return rank;
            if (reader.FindEditorId("IdiotSavant03", "PERK") is { } r3 && PlayerPerks.Current.RankOf(r3) > 0) return 3;
            if (reader.FindEditorId("IdiotSavant02", "PERK") is { } r2 && PlayerPerks.Current.RankOf(r2) > 0) return 2;
            return 0;
        }, out var found) ? found : 0;

    private static void NotifyIdiotSavant(IdiotSavantProc proc)
    {
        IdiotSavantTriggered?.Invoke(proc);
        if (ActorRegistry.Player?.Node is { } player && GodotObject.IsInstanceValid(player))
            OpenCommonwealth.Services.Audio.MenuSounds.PlayEditorId(player, "UIIdiotSavant");
        if (GameUI.Current is { } ui && GodotObject.IsInstanceValid(ui))
        {
            var message = proc.ActivatedKillBuff
                ? $"Idiot Savant! {proc.Multiplier:0}x XP (3x kill XP for 60s)"
                : $"Idiot Savant! {proc.Multiplier:0}x XP";
            ui.Hud?.Toasts.Post(message, OpenCommonwealth.Services.Ui.Hud.ToastKind.Info);
        }
    }

    public static void Speech(double amount) =>
        Reward(PlayerPerkEntry.Apply(PerkEntryPointEvaluator.ModSpeechExperience, amount), false);

    private static double WithIntelligence(double amount)
    {
        if (PlayerWeaponRecords.PlayerStatValue("Intelligence") is not { } intelligence) return amount;
        return PlayRecordAccess.TryReadRecords(records => IntelligenceXp.Apply(new RadicleRecordReader(records)
                { OnFailure = ex => GD.PushWarning($"PlayerXp Intelligence bonus setting read failed: {ex.Message}") }, intelligence, amount),
            out var scaled, ex => GD.PushWarning($"PlayerXp Intelligence bonus record read failed: {ex.Message}")) ? scaled : amount;
    }

    public static long TotalFor(int level)
    {
        EnsureCurve();
        return ActorProgressionPort.Current.TotalExperienceForLevel(level);
    }

    public static void Kill(ActorCombat victim, bool flagged)
    {
        var state = victim.State;
        if (state.MaxHealth is not { } max || (!flagged && state.PlayerDamage <= 0f)) return;
        if (!PlayRecordAccess.TryReadRecords<double?>(records =>
            {
                if (!GameLoader.TryParseKey(victim.Identity.NpcKey, out RadicleKey npc)) return null;
                var reader = new RadicleRecordReader(records);
                if (!flagged && !KillExperience.Earned(reader, state.PlayerDamage, max)) return null;
                var npcs = RadicleNpcRecords.For(records);
                if (npcs.FactsOf(npc).Race is not { } race) return null;
                var stats = npcs.TemplateSource(npc, Radicle.Interop.Native.NpcTemplateSlot.Stats) ?? npc;
                return KillExperience.Reward(reader, RecordKey.Format(race), RecordKey.Format(stats), OpenCommonwealth.Core.GameDifficulty.Level);
            }, out var reward, ex => GD.PushWarning($"PlayerXp.Kill record read failed: {ex.Message}"))
            || reward is not > 0 || !state.ClaimKillXp()) return;
        var amount = state.PlayerDamage > 0f ? PlayerPerkEntry.Apply(PerkEntryPointEvaluator.ModKillExperience, reward.Value) : reward.Value;
        Reward(amount, false, isKill: true);
    }
}

/* Requires: main thread; the base is the NPC_ record value, else the AVIF default, with no race or derived modifier. */
internal static class RadicleActorValueBase
{
    internal static Func<string, string?>? RuntimeBaseKeyReader { get; set; }
    public static double? Read(string reference, string actorValue, out string source)
    {
        source = "";
        if (!GameLoader.HasLoadOrder) return null;
        var isKey = GameLoader.TryParseKey(actorValue, out RadicleKey avif);
        var label = "";
        var value = PlayRecordAccess.TryReadRecords<double?>(records =>
        {
            var editorId = !isKey ? actorValue
                : records.Winner(avif) is not { } avifRecord ? EngineHardcodedActorValues.NameOf(actorValue)
                : records.Info(avifRecord) is { Signature: "AVIF" } info ? info.EditorId : null;
            if (editorId is null) return null;
            var ai = ActorRegistry.Find(reference)?.NpcKey is { } resolved && GameLoader.TryParseKey(resolved, out RadicleKey live) ? live : NpcOf(reference, records);
            if (ai is { } owner && ServicesNpcCombatRuntimePort.AiValue(records, owner, editorId) is { } trait)
            {
                label = $"the NPC_ AI data of {owner}";
                return trait;
            }
            if (!isKey) return null;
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
