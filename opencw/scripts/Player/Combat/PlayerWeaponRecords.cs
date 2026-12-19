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
    private static RadiationValues? _radiationValues;
    private static int _radiationSession = -1;
    private static bool _radiationFailureLogged;

    /* Requires: main thread only; reads the GMST armor curve, the player vitals curve and the DamageResist AV base once per load-order session, keeping exe defaults without a load order. */
    public static void EnsurePlayerHealth()
    {
        EnsureCombatSettings();
        EnsureRadiationSettings();
        if (PlayerStatValue("DamageResist") is { } resist && double.IsFinite(resist) && resist >= 0) PlayerHealth.DamageResistance = resist;
        PlayerHealth.EnsureFrom(PlayerHealthDerivationStatValue, PlayerLevelSource.Current);
        PlayerHealth.Rederive(PlayerHealthDerivationStatValue, PlayerLevelSource.Current);
        EnsurePlayerLimbs();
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
            PlayerLimbs.Current.CrippleFraction = OpenCommonwealth.Services.Papyrus.Actors.LimbGameSettings.CrippleFraction(env);
            var reader = new RadicleRecordReader(records);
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
            _radiationValues = null;
            _radiationFailureLogged = false;
            _radiationSession = GameLoader.SessionId;
            RadiationSettings.Reset();
        }
        if (_radiationValues is not null || _radiationFailureLogged) return;
        if (!GameLoader.HasLoadOrder)
        {
            RadiationSettings.Reset();
            return;
        }
        if (PlayRecordAccess.IsRecordLockHeld) return;
        if (ReadRadiationValues() is { } values)
        {
            _radiationValues = values;
            _radiationFailureLogged = false;
            ApplyRadiationValues(values);
            return;
        }
        LogRadiationFailure("using the built-in values.");
        RadiationSettings.Reset();
    }

    private static void LogRadiationFailure(string detail)
    {
        if (_radiationFailureLogged) return;
        _radiationFailureLogged = true;
        GD.PushWarning($"PlayerWeaponRecords radiation settings read failed; {detail}");
    }

    private static void ApplyRadiationValues(RadiationValues values)
    {
        if (!RadiationSettings.Set(values.RadsDamageFactor, values.RadiationHealthCurve, values.RadsMaxDamageReduction, values.RadsScale))
            GD.PushWarning("PlayerWeaponRecords radiation settings are invalid; keeping the previous values.");
    }

    private static RadiationValues? ReadRadiationValues()
    {
        return PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records);
                return RadiationSettings.Load(RadiationGmstValue.From(reader)) ? RadiationSettings.CurrentValues : (RadiationValues?)null;
            },
            out var values,
            ex => LogRadiationFailure(ex.Message))
            ? values
            : null;
    }

    private static void EnsureCombatSettings()
    {
        if (!GameLoader.HasLoadOrder) return;
        if (_combatSession == GameLoader.SessionId && PlayerHealth.MitigationCurve is not null) return;
        var loaded = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var curve = ArmorSettings.Read(reader, out var invalidArmor);
            PlayerHealth.MitigationCurve = curve;
            if (invalidArmor) GD.PushWarning("[Combat] fDamageResistance* GMSTs are unreadable or invalid; using the default armor curve");
            var vitals = PlayerVitalsSettings.Read(reader, out var invalidVitals);
            PlayerHealth.VitalsCurve = vitals;
            if (invalidVitals) GD.PushWarning("[Combat] Health or ActionPoints AVIF DefaultValue is unreadable or invalid; using the default vitals curve");
        }, ex => GD.PushWarning($"PlayerWeaponRecords.EnsureCombatSettings record read failed: {ex.Message}"));
        if (loaded) _combatSession = GameLoader.SessionId;
    }

    internal static double? PlayerBaseStatValue(string actorValue)
    {
        var playerBase = ActorRegistry.Player?.Node is { } pn && GodotObject.IsInstanceValid(pn)
            ? pn.GetMeta("fo4_base_form_key", "").AsString()
            : "";
        return PlayRecordAccess.TryParseFormKey(playerBase, out var key)
            && PlayRecordAccess.TryReadRecords(
                records => ActorValues.PlayerBase(records, key, actorValue),
                out var baseValue,
                ex => GD.PushWarning($"PlayerWeaponRecords.PlayerStatValue record read failed: {ex.Message}"))
            ? baseValue
            : null;
    }

    internal static double? PlayerStatValue(string actorValue) =>
        PlayerBaseStatValue(actorValue) is { } value
            ? ApplyActiveStatBuff(value, PlayerHealth.Current?.Buff(actorValue) ?? 0.0)
            : null;

    internal static double? PlayerHealthDerivationStatValue(string actorValue) =>
        IsResistanceBaseActorValue(actorValue) ? PlayerBaseStatValue(actorValue) : PlayerStatValue(actorValue);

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

    private static class RadiationGmstValue
    {
        public static Func<string, string?> From(RadicleRecordReader reader) =>
            name => reader.FindEditorId(name, GmstSettings.Signature) is { } id ? reader.Scalar(id, GmstSettings.FloatPath) : null;
    }

    public static float SwingRangeMeters(double reach)
    {
        var distance = PlayRecordAccess.TryReadRecords(
            WeaponRecords.CombatDistance,
            out var value,
            ex => GD.PushWarning($"PlayerWeaponRecords.SwingRangeMeters record read failed: {ex.Message}"))
            ? value
            : 0.0;
        return (float)(WeaponReach.Meters(reach, distance, WorldScale.Fo4UnitsPerMeter) ?? MeleeRangeMeters);
    }

    internal static RadicleObjectMods ModRecords() => new(PlayRecordAccess.ReadOmodProperties, AmmoDamageOf);

    private static double? AmmoDamageOf(string ammoKey) =>
        PlayRecordAccess.TryReadRecords(records => WeaponRecords.AmmoDamage(records, ammoKey), out var damage,
            ex => GD.PushWarning($"PlayerWeaponRecords.AmmoDamageOf record read failed: {ex.Message}"))
            ? damage
            : null;

    public static WeaponController BuildWeapons(Action<WeaponAttack> onAttack)
    {
        _ = UiRecordSources.Current();
        var mods = ModRecords();
        PerkEntryPointEvaluator? perks = null;
        if (PlayRecordAccess.TryReadRecords(records => records, out var recordSource) && recordSource is not null)
        {
            var facts = new PlayerRecipeFacts(
                PlayerItems.Current,
                () => PlayerLevelSource.Current,
                PlayerPerks.Current,
                records: () => new RadicleRecordReader(recordSource),
                keywords: () => EngineLiveState.Store.Keywords);
            var source = new RadicleBarterPerks(recordSource, PlayerPerks.Current, string.Empty, facts);
            perks = PerkEntryPointEvaluator.ForPlayer(source, (owner, actorValue) => PlayerStatValue(actorValue));
        }
        var weapons = new WeaponController(PlayerItems.Current, mods: mods)
        {
            Performs = _ => true,
            Perks = perks,
            MeleeSettings = PlayRecordAccess.TryReadRecords(
                WeaponRecords.MeleeSettings,
                out var meleeSettings,
                ex => GD.PushWarning($"PlayerWeaponRecords.BuildWeapons melee settings read failed: {ex.Message}"))
                ? meleeSettings
                : null,
        };
        weapons.Attacked += onAttack;
        return weapons;
    }

    public static void EquipFirstCarried(WeaponController weapons)
    {
        if (!GameLoader.HasLoadOrder) return;
        foreach (var (key, state, count) in PlayerItems.Current.Entries)
        {
            if (count > 0 && WeaponInfoOf(key) is { } info && weapons.Equip(key, info, item: state))
                return;
        }
    }

    public static InventoryEquipBinding CreateEquipBinding(
        UiDataSources sources,
        PlayerEquipment equipment,
        WeaponController weapons,
        CharacterBody3D owner,
        Func<Camera3D> camera,
        PipBoyHolotapeService? holotapes = null)
    {
        var vitals = PlayerHealth.EnsureFrom(PlayerStatValue, PlayerLevelSource.Current);
        var host = new WeaponInventoryHost(
            weapons,
            PlayerItems.Current,
            WeaponInfoOf,
            new WeaponHostOptions(
                Vitals: vitals,
                Magic: new RecordMagicEffects(sources.Records),
                Effects: AlchEffectsOf,
                Spawn: drop => PlayerDropService.DropAhead(owner, camera(), drop),
                Chems: new LiveChemRecords(),
                Roll: () => Random.Shared.NextDouble(),
                Dispel: new KeywordDispel(sources.Records, () => PapyrusRuntime.Find(owner)?.ActiveMagicEffects, PlayerIdentity.PlayerRefKey))
            {
                Consumed = id =>
                {
                    InteractionSounds.Play(owner, id, InteractionSound.Consume);
                    PapyrusRuntime.Find(owner)?.References.ItemEvents?.ItemEquipped(PlayerIdentity.PlayerRefKey, id);
                },
                SecondaryThrow = ThrowHold.UserDelay() is not null,
                EquipSlot = RadicleFormLookup.EquipSlot,
                Limbs = PlayerLimbs.Current,
            });
        return new InventoryEquipBinding(
            new InventoryEquipDependencies(PlayerItems.Current, equipment, weapons, host, AlchEffectsOf, holotapes),
            new InventoryEquipRecords(sources.Items, sources.Records, ModRecords()));
    }
}
