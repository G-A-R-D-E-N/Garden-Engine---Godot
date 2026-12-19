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
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal sealed record ActorRuntimeWiring(
    ActorRuntimeOverlay Overlay,
    PlayerTeammates Teammates,
    Func<string, bool> IsPlayerReference,
    Func<string, bool> ReevaluatePackage);

internal static class PapyrusActorServiceWiring
{
    internal static IActorStateService CreateActorValueService(
        ActorValueOverlay overlay,
        ActiveMagicEffects activeMagicEffects,
        ActorValueBaseReader readBase,
        Func<string, LiveActorLife?> readLife,
        ActorRuntimeWiring runtime)
    {
        GameDifficulty.SetSurvivalIndexSource(ReadSurvivalIndex);
        GameDifficulty.SetCurrentIndexSource(ReadCurrentIndex);
        LiveActorValueService? service = null;
        return service = new LiveActorValueService(
            new ActorStateService { Difficulty = GameDifficulty.ScriptValue, DifficultySource = () => GameDifficulty.ScriptValue },
            overlay,
            activeMagicEffects,
            readBase,
            new LiveActorHosts(
                readLife,
                PapyrusActorHostPorts.CreateFacts(),
                PapyrusActorHostPorts.CreateCombat(),
                PapyrusActorHostPorts.CreateRuntime(runtime.Overlay, runtime.Teammates, runtime.IsPlayerReference, runtime.ReevaluatePackage) with { Spells = Spells(activeMagicEffects, () => service), CarriedEffect = Carried }));
    }

    internal static MagicEffectApplication Spells(ActiveMagicEffects effects, Func<IActorStateService?> actors) => new(effects, (spell, _, target) =>
    {
        SettleSpellTime(effects);
        var subject = Subject(target, effects, actors());
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = SpellReader(records, spell);
            ApplyInstant(reader, spell, target, effects, subject);
            return ActiveSpellEffects.Arrive(reader, spell, target, effects, subject);
        }, out var modifiers, ex => GD.PushWarning($"[Spells] {spell} was not applied: {ex.Message}")) ? modifiers : null;
    }, spell => PlayRecordAccess.TryReadRecords(records => ActiveSpellEffects.DeliversToSelf(SpellReader(records, spell), spell), out var self,
        ex => GD.PushWarning($"[Spells] {spell} delivery type was unreadable: {ex.Message}")) && self);

    private static RadicleRecordReader SpellReader(OpenCommonwealth.Services.RecordSource records, string spell) =>
        new(records) { OnFailure = ex => GD.PushWarning($"[Spells] {spell} record read failed: {ex.Message}") };

    private static void ApplyInstant(RadicleRecordReader reader, string spell, string target, ActiveMagicEffects effects, ConditionSubject subject)
    {
        if (!IsPlayer(target) || PlayerHealth.Current is not { } vitals) return;
        var instant = ActiveSpellEffects.Instant(reader, spell, target, effects, subject);
        if (instant.Count == 0) return;
        VitalsEffects.ApplyArriving(vitals, spell, instant, new RecordMagicEffects(reader), PlayerWeaponRecords.PlayerStatValue, PlayerDamageResistanceService.Settings());
    }

    private static RadicleRecordReader ItemReader(OpenCommonwealth.Services.RecordSource records, string item) =>
        new(records) { OnFailure = ex => GD.PushWarning($"[Consume] {item} record read failed: {ex.Message}") };

    internal static bool Consume(ActiveMagicEffects effects, IActorStateService actors, string actor, string item)
    {
        SettleSpellTime(effects);
        var subject = Subject(actor, effects, actors);
        if (!PlayRecordAccess.TryReadRecords(records => Passing(records, item, subject), out var passing,
                ex => GD.PushWarning($"[Consume] {item} was not applied: {ex.Message}")) || passing is null) return false;
        var dispelled = false;
        if (IsPlayer(actor) && !PlayRecordAccess.TryReadRecords(records => new KeywordDispel(ItemReader(records, item), () => effects, actor).Run(passing),
                out dispelled, ex => GD.PushWarning($"[Consume] {item} dispel was not applied: {ex.Message}"))) return false;
        return ActiveSpellEffects.Consume(effects, actor, item, passing, instant => Deliver(item, instant) || dispelled);
    }

    private static bool Deliver(string item, IReadOnlyList<ConsumableEffect> instant) => PlayerHealth.Current is { } vitals
        && PlayRecordAccess.TryReadRecords(records => VitalsEffects.Apply(vitals, item, instant, new RecordMagicEffects(ItemReader(records, item))), out var applied,
            ex => GD.PushWarning($"[Consume] {item} instant effects were not applied: {ex.Message}")) && applied;

    internal static ConditionSubject Subject(string actor, ActiveMagicEffects? effects, IActorStateService? actors) => new(actor, effects,
        (who, value) => actors is not null && actors.TryGetActorValue(who, value, out var entry) ? entry.CurrentValue : null,
        (who, perk) => IsPlayer(who) ? PlayerPerks.Current.Has(perk) : null,
        Carried);

    private static bool Carried(string actor, string effect) =>
        IsPlayer(actor) && PlayerHealth.Current?.ActiveEffects.Any(row => string.Equals(row.Effect, effect, StringComparison.OrdinalIgnoreCase)) == true;

    private static bool IsPlayer(string actor) => string.Equals(actor, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<ConsumableEffect>? Passing(RecordSource records, string item, ConditionSubject subject) =>
        ActiveSpellEffects.Passing(ItemReader(records, item), item, RadicleEffectConditions.Read(records, item), subject);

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
