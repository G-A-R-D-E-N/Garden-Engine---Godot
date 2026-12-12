using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Interaction;

public sealed class ImageSpaceTriggerSync
{
    private readonly ImageSpaceModifierBlender _blender;
    private readonly RecordImageSpaceTriggers _records;
    private readonly HashSet<string> _ownedRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ownedHits = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ownedEffects = new(StringComparer.OrdinalIgnoreCase);
    private double _lastHealthFraction = double.NaN;
    private double _lastRads = double.NaN;

    public ImageSpaceTriggerSync(ImageSpaceModifierBlender blender, RecordImageSpaceTriggers records)
    {
        ArgumentNullException.ThrowIfNull(blender);
        ArgumentNullException.ThrowIfNull(records);
        _blender = blender;
        _records = records;
    }

    public void OnPlayerHit(double healthDroppedFraction)
    {
        if (!double.IsFinite(healthDroppedFraction) || healthDroppedFraction <= 0.0) return;
        if (_records.HitRule is { } rule) ApplyOwned(rule.ModifierKey);
    }

    public void SyncVitals(PlayerVitals? vitals)
    {
        if (vitals is null) return;
        ReleaseExpiredHit();
        double fraction = vitals.MaxHealth > 0 ? vitals.Health / vitals.MaxHealth : 0.0;
        SyncRule(_records.LowHealthRule, double.IsFinite(fraction) && fraction <= _records.Settings.LowHealthFraction && fraction > 0.0);
        SyncRule(_records.HighRadsRule, vitals.Rads >= _records.Settings.HighRads);
        _lastHealthFraction = fraction;
        _lastRads = vitals.Rads;
    }

    public void SyncActiveEffects(string targetKey, IReadOnlyList<string> activeEffectKeys, Func<string, string?> imadOfEffect)
    {
        ArgumentNullException.ThrowIfNull(activeEffectKeys);
        ArgumentNullException.ThrowIfNull(imadOfEffect);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var effectKey in activeEffectKeys)
        {
            if (string.IsNullOrWhiteSpace(effectKey)) continue;
            var imad = imadOfEffect(effectKey);
            if (!string.IsNullOrWhiteSpace(imad)) wanted.Add(imad);
        }
        foreach (var imad in _ownedEffects.ToArray())
        {
            if (!wanted.Contains(imad))
            {
                _blender.Remove(imad);
                _ownedEffects.Remove(imad);
            }
        }
        foreach (var imad in wanted)
        {
            if (!_ownedEffects.Add(imad)) continue;
            _blender.Apply(imad, 1.0);
        }
    }

    public void Clear()
    {
        foreach (var key in _ownedRules) _blender.Remove(key);
        foreach (var key in _ownedHits) _blender.Remove(key);
        foreach (var key in _ownedEffects) _blender.Remove(key);
        _ownedRules.Clear();
        _ownedHits.Clear();
        _ownedEffects.Clear();
        _lastHealthFraction = double.NaN;
        _lastRads = double.NaN;
    }

    private void SyncRule(ImageSpaceTriggerRule? rule, bool active)
    {
        if (rule is null) return;
        if (active)
        {
            if (_ownedRules.Add(rule.ModifierKey)) _blender.Apply(rule.ModifierKey, 1.0);
        }
        else if (_ownedRules.Remove(rule.ModifierKey)) _blender.Remove(rule.ModifierKey);
    }

    private void ApplyOwned(string modifierKey)
    {
        if (!_ownedHits.Add(modifierKey) && _blender.IsActive(modifierKey)) return;
        _ownedHits.Add(modifierKey);
        _blender.Apply(modifierKey, 1.0);
    }

    private void ReleaseExpiredHit()
    {
        foreach (var modifier in _ownedHits.ToArray())
        {
            if (!_blender.IsActive(modifier)) _ownedHits.Remove(modifier);
        }
    }

    public bool Owns(string modifierKey) => _ownedRules.Contains(modifierKey) || _ownedHits.Contains(modifierKey) || _ownedEffects.Contains(modifierKey);

    public double LastHealthFraction => _lastHealthFraction;
    public double LastRads => _lastRads;
}
