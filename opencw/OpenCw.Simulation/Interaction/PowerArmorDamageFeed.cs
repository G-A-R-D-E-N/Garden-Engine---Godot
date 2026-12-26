namespace OpenCommonwealth.Services.Interaction
{
using global::System;
public sealed class PowerArmorDamageFeed
{
    private readonly PowerArmorSession _session;
    private double? _last;
    private double _lastMax;
    private int _restores;

    public PowerArmorDamageFeed(PowerArmorSession session)
    {
        _session = session;
        _restores = session.RestoreCount;
    }

    public void Reset() => _last = null;

    public void Exclude(double healthLost)
    {
        if (healthLost > 0) _last -= healthLost;
    }

    public void Tick(double health, double maxHealth)
    {
        if (_restores != _session.RestoreCount) { _restores = _session.RestoreCount; _last = null; }
        var previous = _last;
        var expired = Math.Max(0, _lastMax - maxHealth);
        _last = health;
        _lastMax = maxHealth;
        if (previous is { } before && maxHealth > 0 && before - health - expired > 0)
        {
            var last = before - expired;
            if (_session.DamageSpreadAbsolute((last - health) * _session.Settings.PartDamageMultiplier, maxHealth)) return;
            _session.DamageSpread((last - health) / maxHealth * _session.Settings.PartDamageMultiplier);
        }
    }
}
}
