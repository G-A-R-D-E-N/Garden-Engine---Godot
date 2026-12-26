using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal sealed record ActorRuntimeWiring(
    ActorRuntimeOverlay Overlay,
    PlayerTeammates Teammates,
    Func<string, bool> IsPlayerReference,
    Func<string, bool> ReevaluatePackage,
    Func<string, bool, bool>? ReevaluatePackageWithReset = null);

internal static class PapyrusActorServiceWiring
{
    private static readonly string[] DerivedActorValueNames =
    [
        "Endurance",
        "Strength",
        "Agility",
        "Health",
        "ActionPoints",
        "CarryWeight",
    ];

    private sealed class LiveActorLevelProvider(Func<string, bool> isPlayer, ActorStateService state) : IActorLevelProvider
    {
        public int LevelOf(string reference)
        {
            if (isPlayer(reference)) return Math.Max(1, (int)PlayerLevelSource.Current);
            if (state.TryGetDerivedLevel(reference, out var explicitLevel) && explicitLevel >= 1) return explicitLevel;
            if (ActorRegistry.Find(reference)?.Node is { } node && ActorCombat.Of(node)?.State.ResolvedLevel is { } resolved && resolved >= 1)
                return resolved;
            return 1;
        }
    }

    private static void RegisterDerivedActorValueAliases(ActorStateService state, ActorValueOverlay overlay)
    {
        if (!GameLoader.HasLoadOrder) return;
        foreach (var name in DerivedActorValueNames)
        {
            var key = PapyrusRecordBinder.ResolveActorValueKey(name);
            if (string.IsNullOrWhiteSpace(key) || string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) continue;
            state.RegisterActorValueAlias(key, name);
            overlay.RegisterAlias(key, name);
        }
    }

    private static void ConfigureDerivedFormulas(ActorStateService state, ActorValueOverlay overlay)
    {
        var defaults = DerivedActorValueConfig.Default;
        var config = defaults;
        if (GameLoader.HasLoadOrder)
        {
            PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                var vitals = PlayerVitalsSettings.Read(reader);
                var carry = CarryCapacitySettings.Read(reader);
                config = new DerivedActorValueConfig(
                    vitals.HealthBase,
                    vitals.HealthPerEndurance,
                    vitals.HealthPerLevelBase,
                    vitals.HealthPerLevelPerEndurance,
                    vitals.ActionPointsBase,
                    vitals.ActionPointsPerAgility,
                    carry.Base ?? defaults.CarryWeightBase,
                    carry.Mult ?? defaults.CarryWeightPerStrength);
            }, ex => GD.PushWarning($"[ActorValues] derived formulas were unreadable: {ex.Message}"));
        }
        state.DerivedConfig = config;
        overlay.DerivedFormulas = new ConfiguredDerivedActorValueFormulas(
            config.HealthBase,
            config.HealthPerEndurance,
            config.HealthPerLevelBase,
            config.HealthPerLevelPerEndurance,
            config.ActionPointsBase,
            config.ActionPointsPerAgility,
            config.CarryWeightBase,
            config.CarryWeightPerStrength);
    }

    internal static IActorStateService CreateActorValueService(
        ActorValueOverlay overlay,
        ActiveMagicEffects activeMagicEffects,
        ActorValueBaseReader readBase,
        Func<string, LiveActorLife?> readLife,
        ActorRuntimeWiring runtime,
        Action<string, string>? onSpellCast = null)
    {
        GameDifficulty.SetSurvivalIndexSource(ReadSurvivalIndex);
        GameDifficulty.SetCurrentIndexSource(ReadCurrentIndex);
        var stateService = new ActorStateService { Difficulty = GameDifficulty.ScriptValue, DifficultySource = () => GameDifficulty.ScriptValue };
        RegisterDerivedActorValueAliases(stateService, overlay);
        ConfigureDerivedFormulas(stateService, overlay);
        overlay.LevelProvider = new LiveActorLevelProvider(runtime.IsPlayerReference, stateService);
        LiveActorValueService? service = null;
        return service = new LiveActorValueService(
            stateService,
            overlay,
            activeMagicEffects,
            readBase,
            new LiveActorHosts(
                readLife,
                PapyrusActorHostPorts.CreateFacts(),
                PapyrusActorHostPorts.CreateCombat(),
                PapyrusActorHostPorts.CreateRuntime(runtime.Overlay, runtime.Teammates, runtime.IsPlayerReference, runtime.ReevaluatePackage, runtime.ReevaluatePackageWithReset) with { Spells = Spells(activeMagicEffects, () => service), CarriedEffect = Carried, ActorValueModified = ApplyPlayerActorValueDelta, SpellCast = onSpellCast }),
            DamageIsPositive);
    }

    private static readonly Dictionary<string, bool> PositiveDamage = new(StringComparer.OrdinalIgnoreCase);
    private static int _positiveDamageSession = -1;

    private static bool DamageIsPositive(string actorValue)
    {
        if (_positiveDamageSession != PlayRecordAccess.RecordSessionId)
        {
            PositiveDamage.Clear();
            _positiveDamageSession = PlayRecordAccess.RecordSessionId;
        }
        if (PositiveDamage.TryGetValue(actorValue, out var known)) return known;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                var key = GameLoader.TryParseKey(actorValue, out _) ? actorValue : reader.FindEditorId(actorValue, "AVIF");
                return key is not null && uint.TryParse(reader.Scalar(key, "AVIF\\Flags"), out var flags)
                    && global::Radicle.Interop.RecordFieldSchemaEx.ValueOf("AVIF", "AVIF\\Flags", "Damage Is Positive") is { } mask
                    && (flags & unchecked((uint)mask)) != 0;
            }, out var positive, ex => GD.PushWarning($"[ActorValues] the flags of {actorValue} were unreadable: {ex.Message}")))
            return false;
        return PositiveDamage[actorValue] = positive;
    }

    private static int _fatigueKeySession = -1;
    private static string? _fatigueKey;

    private static string? FatigueActorValueKey()
    {
        if (!PlayRecordAccess.HasRecords) return null;
        if (_fatigueKeySession != PlayRecordAccess.RecordSessionId)
        {
            _fatigueKey = null;
            _fatigueKeySession = PlayRecordAccess.RecordSessionId;
            PlayRecordAccess.TryReadRecords(records =>
                _fatigueKey = new RadicleRecordReader(records).FindEditorId("Fatigue", "AVIF"),
                ex => GD.PushWarning($"[ActorValues] Fatigue AVIF key was unreadable: {ex.Message}"));
        }
        return _fatigueKey;
    }

    internal static bool IsFatigueActorValue(string value) =>
        string.Equals(value, "Fatigue", StringComparison.OrdinalIgnoreCase)
        || (FatigueActorValueKey() is { } key && string.Equals(value, key, StringComparison.OrdinalIgnoreCase));

    internal static void ApplyPlayerActorValueDelta(string actor, string value, ActorValueModifierKind kind, double actualDelta)
    {
        if (!IsPlayer(actor) || PlayerHealth.Current is not { } vitals || actualDelta == 0 || !double.IsFinite(actualDelta)) return;
        if (!IsFatigueActorValue(value)) return;
        // Fatigue is a positive-damage actor value: Damage subtracts in overlay space and adds fatigue.
        vitals.AddFatigue(kind == ActorValueModifierKind.Damage ? -actualDelta : actualDelta);
    }

    internal static MagicEffectApplication Spells(ActiveMagicEffects effects, Func<IActorStateService?> actors) => MagicEffectApplication.WithImmediate(effects, (spell, caster, target) =>
    {
        SettleSpellTime(effects);
        var subject = Subject(target, effects, actors()) with { Caster = string.IsNullOrWhiteSpace(caster) ? null : caster };
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = SpellReader(records, spell);
            var scaling = IsPlayer(target) ? PlayerPerkEntry.Scaling(reader) : null;
            Func<RecordSpellEffect, RecordSpellEffect>? scale = scaling is null ? null : effect => scaling.Cast(effect, IsPlayer(caster));
            var instantDelivered = ApplyInstant(reader, spell, caster, target, effects, subject, scale);
            var modifiers = ActiveSpellEffects.Arrive(reader, spell, target, effects, out var dispelled, subject, scale);
            return ((IReadOnlyList<ResolvedMagicModifier>?)modifiers, instantDelivered || dispelled);
        }, out var outcome, ex => GD.PushWarning($"[Spells] {spell} was not applied: {ex.Message}")) ? outcome : (null, false);
    }, spell => PlayRecordAccess.TryReadRecords(records => ActiveSpellEffects.DeliversToSelf(SpellReader(records, spell), spell), out var self,
        ex => GD.PushWarning($"[Spells] {spell} delivery type was unreadable: {ex.Message}")) && self);

    private static RadicleRecordReader SpellReader(OpenCommonwealth.Services.RecordSource records, string spell) =>
        new(records) { OnFailure = ex => GD.PushWarning($"[Spells] {spell} record read failed: {ex.Message}") };

    private static bool ApplyInstant(RadicleRecordReader reader, string spell, string caster, string target, ActiveMagicEffects effects, ConditionSubject subject,
        Func<RecordSpellEffect, RecordSpellEffect>? scale)
    {
        if (!IsPlayer(target) || PlayerHealth.Current is not { } vitals) return false;
        var instant = ActiveSpellEffects.Instant(reader, spell, target, effects, subject, scale);
        if (instant.Count == 0) return false;
        VitalsEffects.ApplyArriving(vitals, spell, instant, new RecordMagicEffects(reader), PlayerWeaponRecords.PlayerStatValue, PlayerDamageResistanceService.Settings(),
            cureDiseases: () => ActiveSpellEffects.DispelDiseases(reader, effects, target) > 0);
        foreach (var effect in instant) effects.Delivered(target, spell, effect.EffectId, caster);
        return true;
    }

    private static RadicleRecordReader ItemReader(OpenCommonwealth.Services.RecordSource records, string item) =>
        new(records) { OnFailure = ex => GD.PushWarning($"[Consume] {item} record read failed: {ex.Message}") };

    internal static bool Consume(ActiveMagicEffects effects, IActorStateService actors, string actor, string item)
    {
        SettleSpellTime(effects);
        var subject = Subject(actor, effects, actors);
        if (!PlayRecordAccess.TryReadRecords(records => Passing(records, item, subject, keepInactive: true), out var passing,
                ex => GD.PushWarning($"[Consume] {item} was not applied: {ex.Message}")) || passing is null) return false;
        if (IsPlayer(actor) && PlayRecordAccess.TryReadRecords(records => passing.Select(PlayerPerkEntry.Scaling(new RadicleRecordReader(records)).Consumed).ToArray(),
                out var scaled, ex => GD.PushWarning($"[Consume] {item} was not scaled: {ex.Message}"))) passing = scaled;
        if (!PlayRecordAccess.TryReadRecords(records => new KeywordDispel(ItemReader(records, item), () => effects, actor).Run(passing),
                out var dispelled, ex => GD.PushWarning($"[Consume] {item} dispel was not applied: {ex.Message}"))) return false;
        return ActiveSpellEffects.Consume(effects, actor, item, passing, instant => (IsPlayer(actor) && Deliver(effects, actor, item, instant)) || dispelled,
            IsPlayer(actor) ? null : effect => ActorModifier(item, effect, actor));
    }

    private static ResolvedMagicModifier ActorModifier(string item, ConsumableEffect effect, string actor) =>
        PlayRecordAccess.TryReadRecords(records => ActiveSpellEffects.Modifier(ItemReader(records, item), effect, actor), out var modifier,
            ex => GD.PushWarning($"[Consume] {item} actor value was not read: {ex.Message}"))
            ? modifier
            : new ResolvedMagicModifier(effect.EffectId, "", effect.Magnitude, effect.Duration);

    private static bool Deliver(ActiveMagicEffects effects, string actor, string item, IReadOnlyList<ConsumableEffect> instant) => PlayerHealth.Current is { } vitals
        && PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = ItemReader(records, item);
            return VitalsEffects.Apply(vitals, item, instant, new RecordMagicEffects(reader),
                cureDiseases: () => ActiveSpellEffects.DispelDiseases(reader, effects, actor) > 0);
        }, out var applied, ex => GD.PushWarning($"[Consume] {item} instant effects were not applied: {ex.Message}")) && applied;

    internal static ConditionSubject Subject(string actor, ActiveMagicEffects? effects, IActorStateService? actors) => new(actor, effects,
        (who, value) => actors is not null && actors.TryGetActorValue(who, value, out var entry) ? entry.CurrentValue : null,
        (who, perk) => IsPlayer(who) ? PlayerPerks.Current.Has(perk) : null,
        Carried,
        FactsOf,
        who => IsPlayer(who) ? PlayerOverEncumbered() : null,
        who => IsPlayer(who) ? PlayerFurniture() : null);

    private static IConditionFacts? FactsOf(string actor, IRecordReader reader)
    {
        if (IsPlayer(actor))
            return new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
                records: () => reader, keywords: () => EngineLiveState.Store.Keywords, live: new PlayerLiveConditionFacts(reader));
        var store = EngineLiveState.Store;
        return store.Actor(actor) is { } facts ? new ActorConditionFacts(facts, store) : null;
    }

    private static readonly CarryWeightReading CarriedWeight =
        new(() => PlayerItems.Current.Entries, () => OpenCommonwealth.UI.UiRecordSources.Current()?.Items, PlayerWeaponRecords.ModRecords());

    internal static bool? PlayerOverEncumbered() =>
        CarriedWeight.Weight is { } weight && PlayerBurden.Capacity() is { } capacity ? weight > capacity : null;

    internal static string? PlayerFurniture()
    {
        if (ActorRegistry.Player?.Node is not PlayerController player || !GodotObject.IsInstanceValid(player)) return null;
        return player.SeatedFurniture is { } furniture ? OpenCommonwealth.UI.Dialogs.PlayerSleepWaitBridge.BedKeyOf(furniture) : "";
    }

    private const string RetestIntervalSetting = "fActiveEffectConditionUpdateInterval";
    private static int _retestSession = -1;
    private static double _retestInterval;
    private static double _sinceRetest;

    // Constraint: an unread interval retests on every call rather than inventing one.
    internal static void RetestConditions(ActiveMagicEffects effects, IActorStateService? actors, double delta)
    {
        _sinceRetest += delta;
        if (effects.Count == 0 || (_retestSession == GameLoader.SessionId && _sinceRetest < _retestInterval)) return;
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"[Effects] condition read failed: {ex.Message}") };
            if (_retestSession != GameLoader.SessionId)
            {
                _retestInterval = GmstSettings.FloatOrNull(reader, RetestIntervalSetting) ?? 0;
                _retestSession = GameLoader.SessionId;
                if (_sinceRetest < _retestInterval) return;
            }
            _sinceRetest = 0;
            var subjects = new Dictionary<string, ConditionSubject>(StringComparer.OrdinalIgnoreCase);
            effects.Retest(entry =>
            {
                if (!subjects.TryGetValue(entry.Target, out var subject))
                    subjects[entry.Target] = subject = Subject(entry.Target, effects, actors);
                return ActiveSpellEffects.Holds(reader, entry, subject);
            });
        }, ex => GD.PushWarning($"[Effects] conditions were not retested: {ex.Message}"));
    }

    private static bool Carried(string actor, string effect) =>
        IsPlayer(actor) && PlayerHealth.Current?.ActiveEffects.Any(row => string.Equals(row.Effect, effect, StringComparison.OrdinalIgnoreCase)) == true;

    private static bool IsPlayer(string actor) => string.Equals(actor, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<ConsumableEffect>? Passing(RecordSource records, string item, ConditionSubject subject, bool keepInactive = false) =>
        ActiveSpellEffects.Passing(ItemReader(records, item), item, RadicleEffectConditions.Read(records, item), subject, keepInactive);

    internal static void SettleSpellTime(ActiveMagicEffects effects)
    {
        if (OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock is { } clock) effects.AdvanceTo(clock.TotalHours, clock.TimeScale);
    }

    private static int _cachedSurvivalSession = -1;
    private static int? _cachedSurvivalIndex;
    private static int _cachedCurrentSession = -1;
    private static int? _cachedCurrentIndex;

    private static int? ReadSurvivalIndex()
    {
        var session = GameLoader.SessionId;
        if (session > 0 && _cachedSurvivalSession == session) return _cachedSurvivalIndex;
        if (!PlayRecordAccess.TryReadActiveRecords(records => GmstSettings.Int(new RadicleRecordReader(records), GameDifficulty.SurvivalIndexSetting),
            out var index, ex => GD.PushWarning($"[Papyrus] survival difficulty index is unavailable: {ex.Message}")))
            return null;
        if (session > 0)
        {
            _cachedSurvivalIndex = index;
            _cachedSurvivalSession = session;
        }
        return index;
    }

    private static int? ReadCurrentIndex()
    {
        var session = GameLoader.SessionId;
        if (session > 0 && _cachedCurrentSession == session) return _cachedCurrentIndex;
        if (!PlayRecordAccess.TryReadActiveRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            return reader.FindEditorId(GameDifficulty.DifficultyIndexGlobal, "GLOB") is { } id
                && double.TryParse(reader.Scalar(id, "GLOB\\Value"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? (int?)System.Math.Round(value) : null;
        }, out var index, ex => GD.PushWarning($"[Papyrus] current difficulty index is unavailable: {ex.Message}")))
            return null;
        if (session > 0)
        {
            _cachedCurrentIndex = index;
            _cachedCurrentSession = session;
        }
        return index;
    }

    internal static LiveActorLife? LifeOf(string refKey) => PapyrusActorHostPorts.LifeOf(refKey);
}
