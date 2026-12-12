namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public sealed record LimbRule(double DamageMultiplier, double HealthShare, string? ActorValue = null);

public sealed class PlayerLimbs
{
    private readonly Dictionary<LimbKind, LimbCondition> _limbs = new();
    private readonly Dictionary<LimbKind, LimbRule> _rules = new();
    private double _crippleFraction;

    public static PlayerLimbs Current { get; } = new();

    public event Action? Changed;

    public LimbCondition? Get(LimbKind limb) => _limbs.TryGetValue(limb, out var condition) ? condition : null;

    public void SetRule(LimbKind limb, LimbRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (_rules.TryGetValue(limb, out var held) && held == rule) return;
        _rules[limb] = rule;
    }

    public LimbRule? RuleOf(LimbKind limb) => _rules.TryGetValue(limb, out var rule) ? rule : null;

    public double CrippleFraction
    {
        get => _crippleFraction;
        set => _crippleFraction = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    }

    public bool IsCrippled(LimbKind limb) => Get(limb) is { } condition && condition.Fraction <= _crippleFraction;

    public bool ApplyDamage(LimbKind limb, double damageFraction) =>
        ApplyDamage(limb, damageFraction, partDamageAlreadyMultiplied: false);

    public bool ApplyDamage(LimbKind limb, double damageFraction, bool partDamageAlreadyMultiplied)
    {
        if (!double.IsFinite(damageFraction) || damageFraction <= 0) return false;
        var before = Get(limb) ?? new LimbCondition(1);
        if (before.Fraction <= _crippleFraction) return false;
        var rule = RuleOf(limb);
        var ruleMultiplier = rule is { } known && double.IsFinite(known.DamageMultiplier) && known.DamageMultiplier >= 0 ? known.DamageMultiplier : 1;
        var multiplier = partDamageAlreadyMultiplied ? 1 : ruleMultiplier;
        var share = rule is { HealthShare: > 0 } knownShare && double.IsFinite(knownShare.HealthShare) ? Math.Clamp(knownShare.HealthShare, 0.01, 1) : 1;
        var fraction = Math.Clamp(before.Fraction - damageFraction * multiplier / share, 0, 1);
        var crippled = fraction <= _crippleFraction;
        Set(limb, fraction, crippled);
        return crippled;
    }

    public bool Heal(LimbKind limb, double healFraction)
    {
        if (!double.IsFinite(healFraction) || healFraction <= 0) return false;
        var before = Get(limb);
        if (before is null || before.Fraction >= 1) return false;
        var wasCrippled = before.Fraction <= _crippleFraction;
        var fraction = Math.Clamp(before.Fraction + healFraction, 0, 1);
        Set(limb, fraction, fraction <= _crippleFraction);
        return wasCrippled && fraction > _crippleFraction;
    }

    public bool CureAll()
    {
        var any = false;
        foreach (var limb in _limbs.Keys.ToArray())
        {
            if (IsCrippled(limb)) any = true;
            Set(limb, 1);
        }
        return any;
    }

    public void Set(LimbKind limb, double fraction, bool crippled = false)
    {
        if (!double.IsFinite(fraction)) return;
        var clamped = Math.Clamp(fraction, 0, 1);
        var condition = new LimbCondition(clamped, clamped <= _crippleFraction || (crippled && clamped <= 0));
        if (_limbs.TryGetValue(limb, out var held) && held == condition) return;
        _limbs[limb] = condition;
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<LimbKind, LimbCondition> All => _limbs;

    public void ReplaceAll(IReadOnlyDictionary<LimbKind, LimbCondition> limbs)
    {
        _limbs.Clear();
        foreach (var (limb, condition) in limbs)
        {
            var clamped = Math.Clamp(double.IsFinite(condition.Fraction) ? condition.Fraction : 0, 0, 1);
            _limbs[limb] = new LimbCondition(clamped, clamped <= _crippleFraction || (condition.Crippled && clamped <= 0));
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_limbs.Count == 0) return;
        _limbs.Clear();
        Changed?.Invoke();
    }

    public int CrippledCount => _limbs.Count(pair => pair.Value.Fraction <= _crippleFraction);
}
}
