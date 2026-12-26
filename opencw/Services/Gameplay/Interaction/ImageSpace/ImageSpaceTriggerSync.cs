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
    private readonly HashSet<string> _wantedScratch = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _removeScratch = [];
    private double _lastHealthFraction = double.NaN;
    private double _lastRads = double.NaN;

    public ImageSpaceTriggerSync(ImageSpaceModifierBlender blender, RecordImageSpaceTriggers records)
    {
        ArgumentNullException.ThrowIfNull(blender);
        ArgumentNullException.ThrowIfNull(records);
        _blender = blender;
        _records = records;
    }

    public void OnPlayerHit(double healthDroppedFraction, double? hitDirectionX = null, double? hitDirectionY = null, bool scaleBySeverity = false)
    {
        if (!double.IsFinite(healthDroppedFraction) || healthDroppedFraction <= 0.0) return;
        if (_records.HitRule is { } rule)
        {
            double strength = scaleBySeverity ? Math.Clamp(healthDroppedFraction * 2.5, 0.25, 1.0) : 1.0;
            if (hitDirectionX is { } dx && hitDirectionY is { } dy && double.IsFinite(dx) && double.IsFinite(dy))
            {
                _blender.SetOverrideBlurCenter(rule.ModifierKey, Math.Clamp(0.5 + dx * 0.35, 0.0, 1.0), Math.Clamp(0.5 + dy * 0.35, 0.0, 1.0));
            }
            ApplyOwned(rule.ModifierKey, strength, stack: true);
        }
    }

    public void OnRadiationGain(double radsGained)
    {
        if (!double.IsFinite(radsGained) || radsGained <= 0.0) return;
        var rule = _records.RadHitRule;
        if (rule is null && _records.HighRadsRule is { } fallback && _blender.IsTimedProfile(fallback.ModifierKey))
            rule = fallback;
        if (rule is not null)
        {
            double strength = Math.Clamp(radsGained / 50.0, 0.25, 1.0);
            ApplyOwned(rule.ModifierKey, strength, stack: true);
        }
    }

    public void SyncConcussion(bool headCrippled) => SyncRule(_records.ConcussionRule, headCrippled);

    public void SyncVatsTargeting(bool active, double fadeSeconds = 0.2)
    {
        if (_records.VatsTargetingRule is not { } rule) return;
        if (active)
        {
            if (_ownedRules.Add(rule.ModifierKey)) _blender.ApplyCrossFade(rule.ModifierKey, fadeSeconds);
        }
        else if (_ownedRules.Remove(rule.ModifierKey))
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(_blender.CurrentCrossFade, rule.ModifierKey))
                _blender.RemoveCrossFade(fadeSeconds);
            else
                _blender.Remove(rule.ModifierKey);
        }
    }

    public void SyncVitals(PlayerVitals? vitals)
    {
        if (vitals is null) return;
        ReleaseExpiredHit();
        double fraction = vitals.MaxHealth > 0 ? vitals.Health / vitals.MaxHealth : 0.0;
        double threshold = _records.Settings.LowHealthFraction;
        bool lowHealth = double.IsFinite(fraction) && fraction <= threshold && fraction > 0.0;
        SyncRule(_records.LowHealthRule, lowHealth, 1.0);
        SyncRule(_records.HighRadsRule, vitals.Rads >= _records.Settings.HighRads);
        _lastHealthFraction = fraction;
        _lastRads = vitals.Rads;
    }

    public void SyncActiveEffects(string targetKey, IReadOnlyList<string> activeEffectKeys, Func<string, string?> imadOfEffect)
    {
        ArgumentNullException.ThrowIfNull(activeEffectKeys);
        ArgumentNullException.ThrowIfNull(imadOfEffect);
        if (activeEffectKeys.Count == 0 && _ownedEffects.Count == 0) return;
        _wantedScratch.Clear();
        for (int i = 0; i < activeEffectKeys.Count; i++)
        {
            var effectKey = activeEffectKeys[i];
            if (string.IsNullOrWhiteSpace(effectKey)) continue;
            var imad = imadOfEffect(effectKey);
            if (!string.IsNullOrWhiteSpace(imad)) _wantedScratch.Add(imad);
        }
        if (_ownedEffects.Count > 0)
        {
            _removeScratch.Clear();
            foreach (var imad in _ownedEffects)
            {
                if (!_wantedScratch.Contains(imad)) _removeScratch.Add(imad);
            }
            for (int i = 0; i < _removeScratch.Count; i++)
            {
                var imad = _removeScratch[i];
                _blender.Remove(imad);
                _ownedEffects.Remove(imad);
            }
            _removeScratch.Clear();
        }
        foreach (var imad in _wantedScratch)
        {
            if (!_ownedEffects.Add(imad)) continue;
            _blender.Apply(imad, 1.0);
        }
        _wantedScratch.Clear();
    }

    public void Clear()
    {
        foreach (var key in _ownedRules) _blender.RemovePersistent(key);
        foreach (var key in _ownedHits) _blender.Remove(key);
        foreach (var key in _ownedEffects) _blender.Remove(key);
        _ownedRules.Clear();
        _ownedHits.Clear();
        _ownedEffects.Clear();
        _lastHealthFraction = double.NaN;
        _lastRads = double.NaN;
    }

    private void SyncRule(ImageSpaceTriggerRule? rule, bool active, double strength = 1.0)
    {
        if (rule is null) return;
        if (active)
        {
            bool added = _ownedRules.Add(rule.ModifierKey);
            double clamped = Math.Clamp(strength, 0.0, 1.0);
            if (added || Math.Abs(_blender.PersistentWeightOf(rule.ModifierKey) - clamped) > 0.05)
                _blender.SetPersistent(rule.ModifierKey, clamped);
        }
        else if (_ownedRules.Remove(rule.ModifierKey)) _blender.RemovePersistent(rule.ModifierKey);
    }

    private void ApplyOwned(string modifierKey, double strength = 1.0, bool stack = false)
    {
        _ownedHits.Add(modifierKey);
        _blender.Apply(modifierKey, strength, stack);
    }

    private void ReleaseExpiredHit()
    {
        if (_ownedHits.Count == 0) return;
        _removeScratch.Clear();
        foreach (var modifier in _ownedHits)
        {
            if (!_blender.IsActive(modifier)) _removeScratch.Add(modifier);
        }
        for (int i = 0; i < _removeScratch.Count; i++) _ownedHits.Remove(_removeScratch[i]);
        _removeScratch.Clear();
    }

    public bool Owns(string modifierKey) => _ownedRules.Contains(modifierKey) || _ownedHits.Contains(modifierKey) || _ownedEffects.Contains(modifierKey);

    public double LastHealthFraction => _lastHealthFraction;
    public double LastRads => _lastRads;
}
