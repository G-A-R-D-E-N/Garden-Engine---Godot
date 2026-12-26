using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;
using WeaponAnimTimings = OpenCommonwealth.Services.Combat.WeaponAnimTimings;

namespace OpenCommonwealth;

internal static class PlayerWeaponRecords
{
    private const float MeleeRangeMeters = 2f;

    private static int _combatSession = -1;
    private static int _limbsSession = -1;
    private static string? _limbsBaseKey;
    private static bool _radiationLoaded;
    private static int _radiationSession = -1;
    private static bool _radiationFailureLogged;
    private static PerkEntryPointEvaluator? _radiationPerks;
    private static RadicleBarterPerks? _radiationPerkSource;
    private static bool _radiationCapUnread;
    private static bool _radiationPerkFailureLogged;
    private static (ulong Frame, double Rads, double Value)? _radiationCapRads;

    /* Requires: main thread only; reads the radiation settings, the player vitals curve and the DamageResist AV base once per load-order session, keeping exe defaults without a load order. */
    public static void EnsurePlayerHealth()
    {
        EnsureCombatSettings();
        EnsureRadiationSettings();
        if (PlayerStatValue("DamageResist") is { } resist && double.IsFinite(resist) && resist >= 0) PlayerHealth.DamageResistance = resist;
        var vitals = PlayerHealth.EnsureFrom(PlayerHealthDerivationStatValue, PlayerLevelSource.Current);
        SubscribeDerivedVitals(vitals);
        PlayerHealth.Rederive(PlayerHealthDerivationStatValue, PlayerLevelSource.Current);
        EnsurePlayerLimbs();
    }

    private static PlayerVitals? _derivedVitalsHooked;

    private static void SubscribeDerivedVitals(PlayerVitals? vitals)
    {
        if (ReferenceEquals(vitals, _derivedVitalsHooked)) return;
        if (_derivedVitalsHooked is not null)
            _derivedVitalsHooked.DerivedStatBuffChanged -= OnDerivedStatBuffChanged;
        _derivedVitalsHooked = vitals;
        if (vitals is not null)
            vitals.DerivedStatBuffChanged += OnDerivedStatBuffChanged;
    }

    private static void OnDerivedStatBuffChanged(string actorValue)
    {
        if (string.Equals(actorValue, "Strength", StringComparison.OrdinalIgnoreCase))
            PlayerBurden.Invalidate();
        if (GameLoader.HasLoadOrder || PlayerHealth.Current is not null)
            PlayerHealth.Rederive(PlayerHealthDerivationStatValue, PlayerLevelSource.Current);
    }

    internal static void EnsurePlayerLimbs()
    {
        var playerBase = ActorRegistry.Player?.Node is { } pn && GodotObject.IsInstanceValid(pn)
            ? pn.GetMeta("fo4_base_form_key", "").AsString()
            : "";
        if (string.IsNullOrWhiteSpace(playerBase) || !PlayRecordAccess.HasRecords) return;
        int session = GameLoader.SessionId;
        if (_limbsSession == session && string.Equals(_limbsBaseKey, playerBase, StringComparison.Ordinal)) return;
        if (PlayRecordAccess.TryReadRecords(records =>
        {
            var env = records.Environment;
            var source = new OpenCommonwealth.Services.Papyrus.Actors.RadicleActorBodyPartSource(env, records.Strings);
            var owner = OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm(playerBase);
            foreach (var rule in source.Rules(owner) ?? Array.Empty<OpenCommonwealth.Services.Papyrus.Actors.ActorBodyPartRule>())
            {
                if (MapLimb(rule.Part) is { } limbKind)
                    PlayerLimbs.Current.SetRule(limbKind, new LimbRule(rule.DamageMultiplier, rule.HealthShare, rule.ActorValue));
            }
            var reader = new RadicleRecordReader(records);
            PlayerLimbs.Current.CrippleFraction = Math.Clamp(
                GmstSettings.Float(reader, OpenCommonwealth.Services.Papyrus.Actors.LimbGameSettings.CrippleLimitSetting, 0f) / 100f, 0f, 1f);
            PlayerLimbs.Current.OneLegCrippledSpeedMult = MoveSetting(reader, "fPlayerMobilityOneLegCrippledSpeedMult");
            PlayerLimbs.Current.BothLegsCrippledSpeedMult = MoveSetting(reader, "fPlayerMobilityBothLegsCrippledSpeedMult");
            return 0;
        }, out _, ex => GD.PushWarning($"PlayerWeaponRecords.EnsurePlayerLimbs record read failed: {ex.Message}")))
        {
            _limbsSession = session;
            _limbsBaseKey = playerBase;
        }
    }

    private static double MoveSetting(RadicleRecordReader reader, string name)
    {
        var executable = EngineDefaultSettings.Number(name);
        if (executable is null) GD.PushWarning($"PlayerWeaponRecords: {name} has no Fallout4.exe default; it is 1 unless a record sets it.");
        return GmstSettings.Float(reader, name, (float)(executable ?? 1));
    }

    internal static LimbKind? MapLimb(ActorBodyPart part)
    {
        if (part == ActorBodyPart.Head) return LimbKind.Head;
        if (part == ActorBodyPart.LeftArm) return LimbKind.LeftArm;
        if (part == ActorBodyPart.RightArm) return LimbKind.RightArm;
        if (part == ActorBodyPart.LeftLeg) return LimbKind.LeftLeg;
        if (part == ActorBodyPart.RightLeg) return LimbKind.RightLeg;
        return null;
    }

    private static void EnsureRadiationSettings()
    {
        if (_radiationSession != GameLoader.SessionId)
        {
            _radiationLoaded = false;
            _radiationFailureLogged = false;
            _radiationPerks = null;
            _radiationPerkSource = null;
            _radiationCapRads = null;
            _radiationCapUnread = false;
            _radiationPerkFailureLogged = false;
            _radiationSession = GameLoader.SessionId;
            RadiationSettings.Reset();
            FatigueSettings.Reset();
        }
        if (_radiationLoaded || !GameLoader.HasLoadOrder || PlayRecordAccess.IsRecordLockHeld) return;
        var missing = new List<string>();
        _radiationLoaded = PlayRecordAccess.TryReadRecords(records =>
        {
            Exception? failure = null;
            var reader = new RadicleRecordReader(records) { OnFailure = ex => failure = ex };
            float? ReadFloat(string name) => GmstSettings.FloatValue(reader, name) is { } value && float.IsFinite((float)value) ? (float)value : null;
            var complete = RadiationSettings.Load(ReadFloat, missing);
            var fatigueComplete = FatigueSettings.Load(ReadFloat);
            if ((!complete || !fatigueComplete) && failure is not null) throw new InvalidOperationException(failure.Message, failure);
        }, ex => LogRadiationFailure(ex.Message));
        if (!_radiationLoaded) return;
        if (missing.Count > 0)
            GD.PushWarning($"PlayerWeaponRecords: no record or Fallout4.exe default for {string.Join(", ", missing)}; radiation does not lower max health.");
        RadiationSettings.PerkRads = RadiationCapRads;
        RadiationSettings.PerkRadsUnread = () => _radiationCapUnread;
        RadiationSettings.PerkHealthPerRad = () =>
        {
            var scale = RadiationPerkValue(PerkEntryPointEvaluator.ModRadiationHealthGain, 0, out var unread, out _);
            return unread ? null : scale;
        };
        PlayerHealth.Current?.ApplyRadiationLimit();
        PlayerHealth.Current?.ApplyFatigueLimit();
    }

    private static double RadiationCapRads(double rads)
    {
        var frame = Engine.GetProcessFrames();
        if (_radiationCapRads is { } held && held.Frame == frame && held.Rads == rads) return held.Value;
        _radiationCapRads = (frame, rads, rads);
        _radiationCapUnread = !PlayerPerks.Current.HoldsNone;
        var value = RadiationPerkValue(PerkEntryPointEvaluator.ModRadiationMaxHealth, rads, out var unread, out var undecided);
        _radiationCapUnread = unread || undecided;
        _radiationCapRads = (frame, rads, value);
        return value;
    }

    private static double RadiationPerkValue(byte entryPoint, double value, out bool unread, out bool undecided)
    {
        unread = false;
        undecided = false;
        if (PlayerPerks.Current.HoldsNone) return value;
        var swallowed = PlayRecordAccess.FailedReads;
        var failures = _radiationPerkSource?.ReadFailures ?? 0;
        var decided = true;
        var read = PlayRecordAccess.TryReadRecords(records =>
        {
            if (_radiationPerks is null)
            {
                var reader = new RadicleRecordReader(records);
                _radiationPerks = PlayerPerkEvaluator(reader, new PlayerLiveConditionFacts(reader), out _radiationPerkSource);
            }
            decided = _radiationPerks.TryApply(entryPoint, "Player", value, out var result);
            return result;
        }, out var applied, LogRadiationPerkFailure);
        undecided = !decided;
        unread = !read || PlayRecordAccess.FailedReads != swallowed || (_radiationPerkSource?.ReadFailures ?? 0) > failures;
        if (read && unread) LogRadiationPerkFailure(null);
        return read ? applied : value;
    }

    private static void LogRadiationPerkFailure(Exception? failure)
    {
        if (_radiationPerkFailureLogged) return;
        _radiationPerkFailureLogged = true;
        GD.PushWarning($"PlayerWeaponRecords radiation perk read failed; radiation cannot lower health until it reads. {failure?.Message}");
    }

    private static PerkEntryPointEvaluator PlayerPerkEvaluator(IRecordReader reader, PlayerLiveConditionFacts live, out RadicleBarterPerks source)
    {
        var facts = new PlayerRecipeFacts(
            PlayerItems.Current,
            () => PlayerLevelSource.Current,
            PlayerPerks.Current,
            records: () => reader,
            keywords: () => EngineLiveState.Store.Keywords,
            live: live);
        var perks = source = new RadicleBarterPerks(reader, PlayerPerks.Current, string.Empty, facts);
        return PerkEntryPointEvaluator.ForPlayer(perks, (owner, actorValue) => PlayerStatValue(reader.EditorId(actorValue) ?? actorValue));
    }

    private static void LogRadiationFailure(string detail)
    {
        if (_radiationFailureLogged) return;
        _radiationFailureLogged = true;
        GD.PushWarning($"PlayerWeaponRecords radiation settings read failed; radiation does not lower max health. {detail}");
    }

    private static void EnsureCombatSettings()
    {
        if (!GameLoader.HasLoadOrder) return;
        if (_combatSession == GameLoader.SessionId && PlayerHealth.HasVitalsCurve) return;
        var loaded = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var vitals = PlayerVitalsSettings.Read(reader, out var invalidVitals);
            PlayerHealth.VitalsCurve = vitals;
            if (invalidVitals) GD.PushWarning("[Combat] Health or ActionPoints AVIF DefaultValue is unreadable or invalid; using the default vitals curve");
        }, ex => GD.PushWarning($"PlayerWeaponRecords.EnsureCombatSettings record read failed: {ex.Message}"));
        if (loaded) _combatSession = GameLoader.SessionId;
    }

    private static StringName? _baseFormKeyMetaSn;
    private static ulong _cachedPlayerNodeId;
    private static int _cachedPlayerBaseSession;
    private static long _cachedPlayerBaseRegVersion = -1;
    private static string _cachedPlayerBase = "";
    private static ulong _cachedRuntimeFrame = ulong.MaxValue;
    private static ulong _cachedRuntimeNodeId;
    private static IScriptRuntime? _cachedRuntime;
    private static readonly Dictionary<string, (int Session, string PlayerBase, float? RecordBase, string? AvifKey)> RecordStatCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (int Session, string PlayerBase, float? RecordStored, string? AvifKey)> StoredStatCache = new(StringComparer.OrdinalIgnoreCase);

    internal static double? PlayerBaseStatValue(string actorValue) => PlayerBaseStatValue(actorValue, false);

    private static double? PlayerBaseStatValue(string actorValue, bool liveOnly)
    {
        int session = PlayRecordAccess.RecordSessionId;
        Node? pn = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        ulong pnId = pn is not null ? pn.GetInstanceId() : 0UL;
        var cached = RecordStat(actorValue, session, PlayerBaseKey(pn, pnId, session));
        float? live = PlayerSpecialRows.Ids.Contains(actorValue) ? LiveSpecial(pn, pnId, cached.AvifKey, liveOnly) : null;
        return PlayerSpecialRows.Stored(cached.RecordBase, live, liveOnly) is { } value ? (float)ActorProgressionPort.Current.EffectiveSpecial(actorValue, value, liveOnly ? 0 : 1) : null;
    }

    private static string PlayerBaseKey(Node? pn, ulong pnId, int session)
    {
        if (pn is null) return "";
        long actorRegVersion = ActorRegistry.Version;
        if (pnId == _cachedPlayerNodeId && session == _cachedPlayerBaseSession && actorRegVersion == _cachedPlayerBaseRegVersion && _cachedPlayerBase.Length > 0)
            return _cachedPlayerBase;
        using var meta = pn.GetMeta(_baseFormKeyMetaSn ??= new("fo4_base_form_key"), "");
        _cachedPlayerNodeId = pnId;
        _cachedPlayerBaseSession = session;
        _cachedPlayerBaseRegVersion = actorRegVersion;
        _cachedPlayerBase = meta.AsString();
        return _cachedPlayerBase;
    }

    private static (int Session, string PlayerBase, float? RecordBase, string? AvifKey) RecordStat(string actorValue, int session, string playerBase)
    {
        if (RecordStatCache.TryGetValue(actorValue, out var cached) && cached.Session == session && string.Equals(cached.PlayerBase, playerBase, StringComparison.Ordinal))
            return cached;
        float? recordBase = null;
        string? avifKey = null;
        var failures = PlayRecordAccess.FailedReads;
        if (PlayRecordAccess.TryParseFormKey(playerBase, out var key))
        {
            PlayRecordAccess.TryReadRecords(
                records =>
                {
                    recordBase = ActorValues.RecordBase(records, key, actorValue);
                    avifKey = ActorValues.KeyFor(records, actorValue);
                },
                ex => GD.PushWarning($"PlayerWeaponRecords.PlayerStatValue record read failed: {ex.Message}"));
        }
        cached = (session, playerBase, recordBase, avifKey);
        if (PlayRecordAccess.FailedReads == failures) RecordStatCache[actorValue] = cached;
        return cached;
    }

    private static float? LiveSpecial(Node? pn, ulong pnId, string? avifKey, bool liveOnly) =>
        PlayerSpecialRows.Live(ResolveRuntimeCached(pn, pnId)?.Session?.Services?.ActorState, PlayerIdentity.PlayerRefKey, avifKey, liveOnly);

    private static IScriptRuntime? ResolveRuntimeCached(Node? pn, ulong pnId)
    {
        ulong frame = Engine.GetProcessFrames() ^ (Engine.GetPhysicsFrames() << 32);
        if (_cachedRuntimeFrame == frame && _cachedRuntimeNodeId == pnId)
            return _cachedRuntime;
        _cachedRuntime = ScriptRuntimeAccess.Of(pn);
        _cachedRuntimeFrame = frame;
        _cachedRuntimeNodeId = pnId;
        return _cachedRuntime;
    }

    internal static double? PlayerStatValue(string actorValue) =>
        PlayerBaseStatValue(actorValue) is { } value
            ? ApplyActiveStatBuff(value, PlayerHealth.Current?.Buff(actorValue) ?? 0.0)
            : null;

    internal static double PlayerEffectiveStatValue(string actorValue)
    {
        int session = PlayRecordAccess.RecordSessionId;
        Node? pn = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        ulong pnId = pn is not null ? pn.GetInstanceId() : 0UL;
        var cached = StoredStat(actorValue, session, PlayerBaseKey(pn, pnId, session));
        double baseValue = cached.RecordStored is { } stored && double.IsFinite(stored) ? stored : 0.0;
        if (cached.AvifKey is { } avifKey
            && ResolveRuntimeCached(pn, pnId)?.Session?.Services?.ActorState is { } actors
            && actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, avifKey, out var entry)
            && double.IsFinite(entry.CurrentValue))
        {
            baseValue = entry.CurrentValue;
        }
        return ApplyActiveStatBuff(baseValue, PlayerHealth.Current?.Buff(actorValue) ?? 0.0);
    }

    private static (int Session, string PlayerBase, float? RecordStored, string? AvifKey) StoredStat(string actorValue, int session, string playerBase)
    {
        if (StoredStatCache.TryGetValue(actorValue, out var cached) && cached.Session == session && string.Equals(cached.PlayerBase, playerBase, StringComparison.Ordinal))
            return cached;
        float? recordStored = null;
        string? avifKey = null;
        var failures = PlayRecordAccess.FailedReads;
        if (PlayRecordAccess.TryParseFormKey(playerBase, out var key))
        {
            PlayRecordAccess.TryReadRecords(
                records =>
                {
                    recordStored = ActorValues.RecordStored(records, key, actorValue);
                    avifKey = ActorValues.KeyFor(records, actorValue);
                },
                ex => GD.PushWarning($"PlayerWeaponRecords.PlayerEffectiveStatValue record read failed: {ex.Message}"));
        }
        cached = (session, playerBase, recordStored, avifKey);
        if (PlayRecordAccess.FailedReads == failures) StoredStatCache[actorValue] = cached;
        return cached;
    }

    internal static double? PlayerLiveSpecialValue(string actorValue) =>
        PlayerBaseStatValue(actorValue, true) is { } value
            ? ApplyActiveStatBuff(value, PlayerHealth.Current?.Buff(actorValue) ?? 0.0)
            : null;

    internal static double? PlayerHealthDerivationStatValue(string actorValue) =>
        IsResistanceBaseActorValue(actorValue)
            ? PlayerBaseStatValue(actorValue) : PlayerStatValue(actorValue);

    internal static bool IsResistanceBaseActorValue(string actorValue) =>
        string.Equals(actorValue, VitalsActorValues.Name(TrackedActorValue.RadResistExposure), StringComparison.OrdinalIgnoreCase)
        || string.Equals(actorValue, VitalsActorValues.Name(TrackedActorValue.RadResistIngestion), StringComparison.OrdinalIgnoreCase);

    internal static double ApplyActiveStatBuff(double baseValue, double buff) =>
        Math.Max(0.0, baseValue + (double.IsFinite(buff) ? buff : 0.0));

    public static IReadOnlyList<ConsumableEffect>? AlchEffectsOf(string id)
    {
        var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
        var runtime = PlayHost.RuntimeOf(node);
        var subject = PapyrusActorServiceWiring.Subject(PlayerIdentity.PlayerRefKey, runtime?.ActiveMagicEffects, runtime?.Session?.Services?.ActorState);
        return PlayRecordAccess.TryReadRecords(
            records => PapyrusActorServiceWiring.Passing(records, id, subject),
            out var effects,
            ex => GD.PushWarning($"PlayerWeaponRecords.AlchEffectsOf record read failed: {ex.Message}"))
            ? effects
            : null;
    }

    public static IReadOnlyList<ConsumableEffect>? AlchRecordEffectsOf(string id) =>
        PlayRecordAccess.TryReadRecords(
            records => new RecordAlchEffects(new RadicleRecordReader(records)).Read(id),
            out var effects,
            ex => GD.PushWarning($"PlayerWeaponRecords.AlchRecordEffectsOf record read failed: {ex.Message}"))
            ? effects
            : null;

    public static IReadOnlyList<ConsumableEffect>? SpellEffectsOf(string id) =>
        PlayRecordAccess.TryReadRecords(
            records => new RecordAlchEffects(new RadicleRecordReader(records)).ReadSpell(id),
            out var effects,
            ex => GD.PushWarning($"PlayerWeaponRecords.SpellEffectsOf record read failed: {ex.Message}"))
            ? effects
            : null;

    public static ChemDefinition? ChemOf(string id) =>
        PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records);
                var alch = new RecordAlchEffects(reader);
                return new RecordChemRecords(reader, new RecordMagicEffects(reader),
                    owner => reader.Signature(owner) == "ALCH" ? alch.Read(owner) : alch.ReadSpell(owner)).Of(id);
            },
            out var chem,
            ex => GD.PushWarning($"PlayerWeaponRecords.ChemOf record read failed: {ex.Message}"))
            ? chem
            : null;

    public static int? ZoomOverlayOf(string key) =>
        PlayRecordAccess.TryReadRecords(
            records => WeaponRecords.ZoomOverlay(records, key),
            out var overlay,
            ex => GD.PushWarning($"PlayerWeaponRecords.ZoomOverlayOf record read failed: {ex.Message}"))
            ? overlay ?? WeaponScopeSource.NoOverlay
            : null;

    public static WeaponInfo? WeaponInfoOf(string key) => WeaponRecords.Of(key);

    public static ProjectileInfo? ProjectileInfoOf(string key) => WeaponRecords.ProjectileOf(key);

    public static IRecordReader? ReaderOf() =>
        PlayRecordAccess.TryReadRecords(records => (IRecordReader)new RadicleRecordReader(records), out var reader, ex => GD.PushWarning($"PlayerWeaponRecords.ReaderOf record read failed: {ex.Message}"))
            ? reader
            : null;

    public static WeaponAnimTimings? TimingsOf(string key) =>
        PlayRecordAccess.TryReadRecords(
            records => WeaponAnimTimings.ReadFrom(new RadicleRecordReader(records), key, PlayerWeaponClipEvents.MarkerFraction),
            out var timings, ex => GD.PushWarning($"PlayerWeaponRecords.TimingsOf record read failed: {ex.Message}"))
            ? timings
            : null;

    public static bool HasRecordSession() => PlayRecordAccess.HasRecords;

    public static UpperBodyLayerProfile UpperBodyProfileOf(string? weaponKey)
    {
        if (string.IsNullOrWhiteSpace(weaponKey)) return UpperBodyLayerProfile.Unread;
        return PlayRecordAccess.TryReadRecords(
            records => UpperBodyLayerProfile.Read(new RadicleRecordReader(records), weaponKey),
            out var profile,
            ex => GD.PushWarning($"PlayerWeaponRecords.UpperBodyProfileOf record read failed: {ex.Message}"))
            ? profile
            : UpperBodyLayerProfile.Unread;
    }

    private sealed class LiveChemRecords : IChemRecords
    {
        public ChemDefinition? Of(string itemId) => ChemOf(itemId);
    }

    private static readonly SessionValueCache<double> CombatDistanceCache = new();

    public static float SwingRangeMeters(double reach)
    {
        var distance = CombatDistanceCache.TryGetOrLoad(
            PlayRecordAccess.RecordSessionId,
            () => PlayRecordAccess.TryReadRecords(
                WeaponRecords.CombatDistance,
                out var value,
                ex => GD.PushWarning($"PlayerWeaponRecords.SwingRangeMeters record read failed: {ex.Message}"))
                ? (true, value)
                : default,
            out var cached)
            ? cached
            : 0.0;
        return (float)(WeaponReach.Meters(reach, distance, WorldScale.Fo4UnitsPerMeter) ?? MeleeRangeMeters);
    }

    internal static RadicleObjectMods ModRecords() =>
        new(PlayRecordAccess.ReadOmodProperties, AmmoDamageOf, PlayRecordAccess.ReadOmodFormType, ZoomFovOf, PlayRecordAccess.ReadOmodPriority, AimModelOf);

    private static WeaponAimModelData? AimModelOf(string aimModelKey) =>
        PlayRecordAccess.TryReadRecords(records => WeaponRecords.AimModelData(records, aimModelKey), out var data,
            ex => GD.PushWarning($"PlayerWeaponRecords.AimModelOf record read failed: {ex.Message}"))
            ? data
            : null;

    private static double? AmmoDamageOf(string ammoKey) =>
        PlayRecordAccess.TryReadRecords(records => WeaponRecords.AmmoDamage(records, ammoKey), out var damage,
            ex => GD.PushWarning($"PlayerWeaponRecords.AmmoDamageOf record read failed: {ex.Message}"))
            ? damage
            : null;

    private static float? ZoomFovOf(string zoomKey) =>
        PlayRecordAccess.TryReadRecords(records => WeaponRecords.ZoomFovMultiplier(records, zoomKey), out var fov,
            ex => GD.PushWarning($"PlayerWeaponRecords.ZoomFovOf record read failed: {ex.Message}"))
            ? fov
            : null;

    public static WeaponController BuildWeapons(Action<WeaponAttack> onAttack)
    {
        _ = UiRecordSources.Current();
        var mods = ModRecords();
        PerkEntryPointEvaluator? perks = null;
        PlayerLiveConditionFacts? live = null;
        if (PlayRecordAccess.TryReadRecords(records => records, out var recordSource) && recordSource is not null)
        {
            var reader = new RadicleRecordReader(recordSource);
            live = new PlayerLiveConditionFacts(reader);
            perks = PlayerPerkEvaluator(reader, live, out _);
        }
        var weapons = new WeaponController(PlayerItems.Current, mods: mods)
        {
            Performs = _ => true,
            Perks = perks,
            StrengthDamageProvider = PlayerStrengthDamage,
            MeleeSettings = PlayRecordAccess.TryReadRecords(
                WeaponRecords.MeleeSettings,
                out var meleeSettings,
                ex => GD.PushWarning($"PlayerWeaponRecords.BuildWeapons melee settings read failed: {ex.Message}"))
                ? meleeSettings
                : null,
        };
        if (live is not null) live.Weapons = weapons;
        weapons.BashFactor = PlayerBashFactor;
        weapons.Attacked += onAttack;
        return weapons;
    }

    private static (int Session, StrengthDamageSettings Settings)? _strengthDamage;

    private static DerivedStrengthDamage PlayerStrengthDamage()
    {
        var settings = _strengthDamage is { } held && held.Session == GameLoader.SessionId ? held.Settings : ReadStrengthDamage();
        return settings?.Derive(PlayerStatValue("Strength"),
            PlayerHealth.Current?.Buff("MeleeDamage") ?? 0, PlayerHealth.Current?.Buff("UnarmedDamage") ?? 0) ?? default;
    }

    private static StrengthDamageSettings? ReadStrengthDamage()
    {
        if (!GameLoader.HasLoadOrder || PlayRecordAccess.IsRecordLockHeld) return null;
        StrengthDamageSettings? read = null;
        var complete = false;
        if (!PlayRecordAccess.TryReadRecords(records => { complete = StrengthDamageSettings.TryRead(new RadicleRecordReader(records), out read); },
                ex => GD.PushWarning($"PlayerWeaponRecords.PlayerStrengthDamage record read failed: {ex.Message}"))
            || read is null)
            return null;
        if (complete) _strengthDamage = (GameLoader.SessionId, read);
        else GD.PushWarning("PlayerWeaponRecords.PlayerStrengthDamage record read failed; the settings are read again.");
        return read;
    }

    private static double? PlayerBashFactor() =>
        PlayerLiveSpecialValue("Strength") is { } strength
        && PlayRecordAccess.TryReadRecords(records => BashStrength.PlayerFactor(new RadicleRecordReader(records), strength), out var factor,
            ex => GD.PushWarning($"PlayerWeaponRecords.PlayerBashFactor record read failed: {ex.Message}"))
            ? factor
            : null;

    public static void EquipFirstCarried(WeaponController weapons)
    {
        if (!GameLoader.HasLoadOrder) return;
        foreach (var (key, state, count) in PlayerItems.Current.Entries)
        {
            if (count <= 0 || WeaponInfoOf(key) is not { } info || !weapons.Equip(key, info, item: state)) continue;
            weapons.TryRefillClip();
            return;
        }
    }

    public static void NotifyItemConsumed(Node3D owner, string itemId)
    {
        if (owner is PlayerController player && IsStimpakItem(itemId))
            player.OnWeaponAnimationTriggered(PlayerWeaponAnimEvent.UseStimpak);
    }

    public static bool IsStimpakItem(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return false;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var effects = new RecordAlchEffects(reader).Read(itemId);
            if (effects is null || effects.Count == 0) return false;
            var magic = new RecordMagicEffects(reader);
            for (int i = 0; i < effects.Count; i++)
                if (magic.Of(effects[i].EffectId)?.Archetype == MagicEffectKind.Stimpak)
                    return true;
            return false;
        }, out var isStimpak, ex => GD.PushWarning($"PlayerWeaponRecords.IsStimpakItem record read failed: {ex.Message}")) && isStimpak;
    }

    public static InventoryEquipBinding CreateEquipBinding(
        UiDataSources sources,
        PlayerEquipment equipment,
        WeaponController weapons,
        CharacterBody3D owner,
        Func<Camera3D> camera,
        PipBoyHolotapeService? holotapes = null)
    {
        var vitals = PlayerHealth.EnsureFrom(PlayerHealthDerivationStatValue, PlayerLevelSource.Current);
        var magic = new RecordMagicEffects(sources.Records);
        var host = new WeaponInventoryHost(
            weapons,
            PlayerItems.Current,
            WeaponInfoOf,
            new WeaponHostOptions(
                Vitals: vitals,
                Magic: magic,
                Effects: AlchEffectsOf,
                Spawn: drop => PlayerDropService.DropAhead(owner, camera(), drop),
                Chems: new LiveChemRecords(),
                Roll: () => Random.Shared.NextDouble(),
                Dispel: new KeywordDispel(sources.Records, () => PapyrusRuntime.Find(owner)?.ActiveMagicEffects, PlayerIdentity.PlayerRefKey))
            {
                Consumed = id =>
                {
                    InteractionSounds.Play(owner, id, InteractionSound.Consume);
                    NotifyItemConsumed(owner, id);
                    PapyrusRuntime.Find(owner)?.References.ItemEvents?.ItemEquipped(PlayerIdentity.PlayerRefKey, id);
                },
                AddictionOdds = chance => PlayerPerkEntry.Apply(PerkEntryPointEvaluator.ModAddictionChance, chance),
                AddictionOddsForItem = (id, chance) => PlayerPerkEntry.ApplyForItem(PerkEntryPointEvaluator.ModAddictionChance, chance, id),
                Scale = effect => PlayerPerkEntry.Scaling(sources.Records).Consumed(effect),
                Addicted = (id, chem) =>
                {
                    MenuSounds.PlayEditorId(owner, "UIHealthChemsAddicted");
                    if (GmstSettings.Text(sources.Records, "sChemsAddicted") is not { Length: > 0 } text) return;
                    var name = sources.Records.Name(chem.EffectGroupKey ?? id) ?? sources.Records.Name(id) ?? id;
                    UiRuntimeHost.Current?.PapyrusUiService?.Notify(text.Contains("%s") ? text.Replace("%s", name) : $"{text} {name}");
                },
                SecondaryThrow = ThrowHold.UserDelay() is not null,
                EquipSlot = RadicleFormLookup.EquipSlot,
                Limbs = PlayerLimbs.Current,
                IsRemovalPrevented = id => PapyrusRuntime.Find(owner)?.Equipment.IsRemovalPrevented(PlayerIdentity.PlayerRefKey, id) == true,
                CureDiseases = () => PapyrusRuntime.Find(owner)?.ActiveMagicEffects is { } active
                    && ActiveSpellEffects.DispelDiseases(sources.Records, active, PlayerIdentity.PlayerRefKey) > 0,
                StartScript = (source, effect, _) =>
                {
                    if (effect.Duration <= 0 || PapyrusRuntime.Find(owner)?.ActiveMagicEffects is not { } active) return false;
                    var refreshable = magic.Of(effect.EffectId) is { } info && (info.Flags & VitalsEffects.NoRefreshFlag) == 0;
                    return refreshable
                        ? active.ReplaceEffect(PlayerIdentity.PlayerRefKey, source, effect.EffectId, "", effect.Magnitude, effect.Duration, index: effect.Index, inactive: effect.Inactive)
                        : active.Apply(PlayerIdentity.PlayerRefKey, source, effect.EffectId, "", effect.Magnitude, effect.Duration, index: effect.Index, inactive: effect.Inactive);
                },
                TrackScriptInVitals = false,
            });
        return new InventoryEquipBinding(
            new InventoryEquipDependencies(PlayerItems.Current, equipment, weapons, host, AlchEffectsOf, holotapes),
            new InventoryEquipRecords(sources.Items, sources.Records, ModRecords()));
    }
}
