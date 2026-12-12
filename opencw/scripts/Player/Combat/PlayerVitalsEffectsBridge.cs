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

internal sealed class PlayerVitalsEffectsBridge
{
    private readonly ActiveMagicEffects _effects;
    private readonly List<Row> _applied = [];

    private sealed record Row(string Source, string Effect, double Magnitude, double Remaining)
    {
        public bool Matches(Row other) =>
            string.Equals(Source, other.Source, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Effect, other.Effect, StringComparison.OrdinalIgnoreCase)
            && Magnitude == other.Magnitude;
    }

    public PlayerVitalsEffectsBridge(ActiveMagicEffects effects)
    {
        _effects = effects;
        _effects.Changed += OnChanged;
    }

    private void OnChanged(string target, string actorValue)
    {
        if (!GameLoader.HasLoadOrder || !string.Equals(target, OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase)) return;
        if (PlayerHealth.Current is not { } vitals) return;
        Reconcile(vitals);
    }

    private readonly record struct ApplyRequest(PlayerVitals Vitals, Row Row, IReadOnlyList<ConsumableEffect> Effects, IMagicEffectRecords Records);

    private void Reconcile(PlayerVitals vitals)
    {
        var desired = _effects.Capture()
            .Where(effect => string.Equals(effect.Target, OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase))
            .Select(effect => new Row(effect.Source, effect.Effect, effect.Magnitude, effect.RemainingSeconds))
            .ToList();
        var stale = _applied.Where(row => !desired.Any(other => other.Matches(row))).ToList();
        foreach (var row in stale) vitals.DispelFrom(row.Source, row.Effect);
        _applied.RemoveAll(row => stale.Contains(row));
        foreach (var row in desired)
        {
            if (_applied.Any(other => other.Matches(row))) continue;
            if (TryApplyRow(new ApplyRequest(vitals, row, SpellEffectsFor(row), new LiveEffectRecords()))) _applied.Add(row);
        }
    }

    private IReadOnlyList<ConsumableEffect> SpellEffectsFor(Row row)
    {
        var effects = PlayerWeaponRecords.SpellEffectsOf(row.Source);
        if (effects is null) return [];
        return effects.Where(effect => string.Equals(effect.EffectId, row.Effect, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private bool TryApplyRow(ApplyRequest request)
    {
        if (request.Effects.Count == 0) return false;
        var duration = (int)Math.Min(Math.Max(1, Math.Round(request.Row.Remaining)), int.MaxValue);
        var scaled = request.Effects.Select(effect => new ConsumableEffect(effect.EffectId, effect.Magnitude, duration, effect.Conditional)).ToList();
        var before = request.Vitals.ActiveEffects.Count(active => string.Equals(active.Source, request.Row.Source, StringComparison.OrdinalIgnoreCase) && string.Equals(active.Effect, request.Row.Effect, StringComparison.OrdinalIgnoreCase));
        var applied = VitalsEffects.ApplyHostile(request.Vitals, request.Row.Source, scaled, request.Records, ResistOf);
        if (!applied) applied = VitalsEffects.Apply(request.Vitals, request.Row.Source, scaled, request.Records);
        if (!applied) return false;
        var after = request.Vitals.ActiveEffects.Count(active => string.Equals(active.Source, request.Row.Source, StringComparison.OrdinalIgnoreCase) && string.Equals(active.Effect, request.Row.Effect, StringComparison.OrdinalIgnoreCase));
        return after > before;
    }

    private double? ResistOf(string actorValue) => PlayerWeaponRecords.PlayerStatValue(actorValue);

    private sealed class LiveEffectRecords : IMagicEffectRecords
    {
        public MagicEffectInfo? Of(string effectKey) =>
            PlayRecordAccess.TryReadRecords(records => new RecordMagicEffects(new RadicleRecordReader(records)).Of(effectKey), out var info, ex => GD.PushWarning($"PlayerVitalsEffectsBridge.Of record read failed: {ex.Message}")) ? info : null;
    }
}
