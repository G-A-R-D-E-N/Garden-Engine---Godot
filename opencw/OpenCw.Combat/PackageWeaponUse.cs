namespace OpenCommonwealth;

public sealed record PackageWeaponUse(bool AimOnly = false, bool InVolleys = false, float WaitMin = 0f, float WaitMax = 0f,
    int Volleys = 0, int ShotsMin = 1, int ShotsMax = 1);

/* Constraint: a volley count of 0 or less must be read as no limit (UNVERIFIED). Every gap must be above zero, or the actor fires every frame. */
public sealed class WeaponVolleys
{
    private const float MinShotSeconds = 0.05f;
    private readonly PackageWeaponUse _use;
    private readonly Random _random;
    private readonly float _shot;
    private int _shotsLeft;
    private int _fired;

    public WeaponVolleys(PackageWeaponUse use, float shotSeconds, Random random)
    {
        _use = use;
        _random = random;
        _shot = float.IsFinite(shotSeconds) ? MathF.Max(shotSeconds, MinShotSeconds) : 1f;
    }

    public float? AfterShot()
    {
        if (!_use.InVolleys) return _shot;
        if (_use.Volleys > 0 && _fired >= _use.Volleys) return null;
        if (_shotsLeft == 0)
        {
            var fewest = Math.Max(1, _use.ShotsMin);
            var most = Math.Max(fewest, _use.ShotsMax);
            _shotsLeft = most == int.MaxValue
                ? (int)_random.NextInt64(fewest, (long)most + 1)
                : _random.Next(fewest, most + 1);
        }
        if (--_shotsLeft > 0) return _shot;
        if (_use.Volleys > 0 && ++_fired >= _use.Volleys) return null;
        var least = Seconds(_use.WaitMin);
        return MathF.Max(_shot, least + (float)_random.NextDouble() * MathF.Max(0f, Seconds(_use.WaitMax) - least));
    }

    private static float Seconds(float value) => float.IsFinite(value) ? MathF.Max(0f, value) : 0f;
}
