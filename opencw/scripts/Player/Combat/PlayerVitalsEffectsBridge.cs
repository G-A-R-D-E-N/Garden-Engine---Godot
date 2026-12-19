using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public sealed class PlayerVitalsEffectsBridge : IDisposable
{
    private readonly ActiveMagicEffects _effects;
    private readonly IMagicEffectRecords _records;
    private readonly List<Row> _applied = [];

    private sealed record Row(string Source, string Effect, double Magnitude, double Remaining)
    {
        public bool Matches(Row other) =>
            string.Equals(Source, other.Source, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Effect, other.Effect, StringComparison.OrdinalIgnoreCase)
            && Magnitude == other.Magnitude;

        public bool SharesKey(Row other) =>
            string.Equals(Source, other.Source, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Effect, other.Effect, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Take(List<Row> rows, Row wanted)
    {
        var at = rows.FindIndex(wanted.Matches);
        if (at < 0) return false;
        rows.RemoveAt(at);
        return true;
    }

    private static string SourceOf(Row row) => $"active:{row.Source}";

    public PlayerVitalsEffectsBridge(ActiveMagicEffects effects, IMagicEffectRecords? records = null)
    {
        _effects = effects;
        _records = records ?? new LiveEffectRecords();
        _effects.Changed += OnChanged;
    }

    public void Dispose()
    {
        _effects.Changed -= OnChanged;
    }

    private void OnChanged(string target, string actorValue)
    {
        if (!GameLoader.HasLoadOrder || !string.Equals(target, OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase)) return;
        if (PlayerHealth.Current is not { } vitals) return;
        Reconcile(vitals);
    }

    private readonly record struct ApplyRequest(PlayerVitals Vitals, Row Row, IReadOnlyList<ConsumableEffect> Effects, IMagicEffectRecords Records);

    public void Reconcile(PlayerVitals vitals, Func<string, IReadOnlyList<ConsumableEffect>?>? spellEffectsOf = null)
    {
        var (health, actionPoints) = (vitals.Health, vitals.ActionPoints);
        Rebuild(vitals, spellEffectsOf);
        vitals.AddHealth(Math.Max(0, health - vitals.Health));
        vitals.AddActionPoints(Math.Max(0, actionPoints - vitals.ActionPoints));
    }

    private void Rebuild(PlayerVitals vitals, Func<string, IReadOnlyList<ConsumableEffect>?>? spellEffectsOf)
    {
        var desired = _effects.Capture()
            .Where(effect => string.Equals(effect.Target, OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase))
            .Select(effect => new Row(effect.Source, effect.Effect, effect.Magnitude, effect.RemainingSeconds))
            .ToList();
        var unmatched = desired.ToList();
        var stale = _applied.Where(row => !Take(unmatched, row)).ToList();
        foreach (var row in stale) vitals.DispelFrom(SourceOf(row), row.Effect);
        _applied.RemoveAll(row => stale.Any(row.SharesKey));
        unmatched = desired.ToList();
        foreach (var row in _applied) Take(unmatched, row);
        var ready = unmatched.Select(row => (Row: row, Effects: SpellEffectsFor(row, spellEffectsOf)))
            .Where(next => next.Effects.Count > 0 && _records.Of(next.Row.Effect) is not null)
            .ToList();
        foreach (var row in ready.Select(next => next.Row).Where(next => !_applied.Any(next.SharesKey) && !stale.Any(next.SharesKey)))
        {
            vitals.DispelFrom(SourceOf(row), row.Effect);
            vitals.DispelFrom(row.Source, row.Effect, left => Math.Abs(left - row.Remaining) <= 1);
        }
        foreach (var (row, effects) in ready)
        {
            if (TryApplyRow(new ApplyRequest(vitals, row, effects, _records))) _applied.Add(row);
        }
    }

    private static IReadOnlyList<ConsumableEffect> SpellEffectsFor(Row row, Func<string, IReadOnlyList<ConsumableEffect>?>? spellEffectsOf)
    {
        var effects = spellEffectsOf is not null ? spellEffectsOf(row.Source)
            : PlayerWeaponRecords.SpellEffectsOf(row.Source) ?? PlayerWeaponRecords.AlchRecordEffectsOf(row.Source);
        if (effects is null) return [];
        return effects.Where(effect => string.Equals(effect.EffectId, row.Effect, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
    }

    public static int ResolveDurationSeconds(double remaining) =>
        !double.IsFinite(remaining) || remaining <= 0 ? 0 : (int)Math.Min(Math.Max(1, Math.Round(remaining)), int.MaxValue);

    public static double ResolveEffectMagnitude(double rowMagnitude, double recordMagnitude) =>
        double.IsFinite(rowMagnitude) && rowMagnitude >= 0 ? rowMagnitude : recordMagnitude;

    private bool TryApplyRow(ApplyRequest request)
    {
        if (request.Effects.Count == 0) return false;
        var duration = ResolveDurationSeconds(request.Row.Remaining);
        var scaled = request.Effects.Select(effect => new ConsumableEffect(
            effect.EffectId,
            ResolveEffectMagnitude(request.Row.Magnitude, effect.Magnitude),
            duration, ConditionsMet: true)).ToList();
        var applied = VitalsEffects.ApplyHostile(request.Vitals, SourceOf(request.Row), scaled, request.Records, ResistOf, PlayerDamageResistanceService.Settings());
        if (!applied) applied = VitalsEffects.Apply(request.Vitals, SourceOf(request.Row), scaled, request.Records);
        return applied;
    }

    private double? ResistOf(string actorValue) => PlayerWeaponRecords.PlayerStatValue(actorValue);

    private sealed class LiveEffectRecords : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) =>
            PlayRecordAccess.TryReadRecords(records => new RecordMagicEffects(new RadicleRecordReader(records)).Of(effectKey), out var info, ex => GD.PushWarning($"PlayerVitalsEffectsBridge.Of record read failed: {ex.Message}")) ? info : null;
    }
}
