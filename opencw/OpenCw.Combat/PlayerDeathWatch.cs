namespace OpenCommonwealth.Services.Combat
{
using global::System;

public sealed class PlayerDeathWatch
{
    private bool _shown;

    public bool Step(PlayerVitals? vitals, Func<bool> show)
    {
        if (vitals is null || vitals.Health > 0)
        {
            _shown = false;
            return false;
        }
        if (_shown) return false;
        return _shown = show();
    }

    public void Rearm() => _shown = false;
}
}
