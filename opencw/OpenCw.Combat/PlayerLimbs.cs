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

    public Func<bool>? IgnoresCrippling { get; set; }

    public bool IsCrippled(LimbKind limb) =>
        Get(limb) is { Crippled: true } condition && condition.Fraction <= _crippleFraction && IgnoresCrippling?.Invoke() != true;

    public double OneLegCrippledSpeedMult { get; set; } = 1;

    public double BothLegsCrippledSpeedMult { get; set; } = 1;

    public double MoveSpeedMult => (IsCrippled(LimbKind.LeftLeg), IsCrippled(LimbKind.RightLeg)) switch
    {
        (true, true) => BothLegsCrippledSpeedMult,
        (false, false) => 1,
        _ => OneLegCrippledSpeedMult,
    };

    public IReadOnlyList<(ConsumableEffect Effect, LimbKind Limb)> Restores(IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records)
    {
        var stimpak = effects.Any(effect => !effect.Conditional && records.Of(effect.EffectId)?.Archetype == MagicEffectKind.Stimpak);
        var restores = new List<(ConsumableEffect, LimbKind)>();
        foreach (var effect in effects)
        {
            if ((effect.Conditional && !stimpak) || !double.IsFinite(effect.Magnitude) || effect.Magnitude <= 0) continue;
            if (records.Of(effect.EffectId) is not { Archetype: MagicEffectKind.ValueModifier, Conditions: 0, ActorValueKey: { } actorValue } info
                || (info.Flags & (VitalsEffects.HostileFlag | VitalsEffects.DetrimentalFlag)) != 0) continue;
            foreach (var (limb, rule) in _rules)
                if (string.Equals(rule.ActorValue?.TrimStart('0'), actorValue.TrimStart('0'), StringComparison.OrdinalIgnoreCase))
                    restores.Add((effect, limb));
        }
        return restores;
    }

    public bool Restore(IReadOnlyList<ConsumableEffect> effects, IMagicEffectRecords records)
    {
        var restored = false;
        foreach (var (effect, limb) in Restores(effects, records))
        {
            if (Get(limb) is not { Fraction: < 1 }) continue;
            Heal(limb, effect.Magnitude / 100);
            restored = true;
        }
        return restored;
    }

    public bool ApplyDamage(LimbKind limb, double damageFraction) =>
        ApplyDamage(limb, damageFraction, partDamageAlreadyMultiplied: false);

    public bool ApplyDamage(LimbKind limb, double damageFraction, bool partDamageAlreadyMultiplied)
    {
        if (!double.IsFinite(damageFraction) || damageFraction <= 0) return false;
        var before = Get(limb) ?? new LimbCondition(1);
        if (before.Crippled && before.Fraction <= _crippleFraction) return false;
        var rule = RuleOf(limb);
        var ruleMultiplier = rule is { } known && double.IsFinite(known.DamageMultiplier) && known.DamageMultiplier >= 0 ? known.DamageMultiplier : 1;
        var multiplier = partDamageAlreadyMultiplied ? 1 : ruleMultiplier;
        var share = rule is { HealthShare: > 0 } knownShare && double.IsFinite(knownShare.HealthShare) ? Math.Clamp(knownShare.HealthShare, 0.01, 1) : 1;
        var fraction = Math.Clamp(before.Fraction - damageFraction * multiplier / share, 0, 1);
        var crippled = multiplier > 0 && fraction <= _crippleFraction && IgnoresCrippling?.Invoke() != true;
        Store(limb, new LimbCondition(fraction, crippled));
        return crippled;
    }

    public bool Heal(LimbKind limb, double healFraction)
    {
        if (!double.IsFinite(healFraction) || healFraction <= 0) return false;
        var before = Get(limb);
        if (before is null || before.Fraction >= 1) return false;
        var wasCrippled = IsCrippled(limb);
        var fraction = Math.Clamp(before.Fraction + healFraction, 0, 1);
        Set(limb, fraction);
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
        var held = Get(limb);
        var spared = held is { Crippled: false } && held.Fraction <= _crippleFraction && fraction >= held.Fraction;
        Store(limb, new LimbCondition(clamped, clamped <= _crippleFraction
            && (crippled || held is { Crippled: true } || (!spared && IgnoresCrippling?.Invoke() != true))));
    }

    private void Store(LimbKind limb, LimbCondition condition)
    {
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
            _limbs[limb] = new LimbCondition(clamped, condition.Crippled);
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_limbs.Count == 0) return;
        _limbs.Clear();
        Changed?.Invoke();
    }

    public int CrippledCount => _limbs.Keys.Count(IsCrippled);
}
}
