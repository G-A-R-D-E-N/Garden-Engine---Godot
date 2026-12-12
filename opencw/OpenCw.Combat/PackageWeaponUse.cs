namespace OpenCommonwealth;

public sealed record PackageWeaponUse(bool AimOnly = false, bool InVolleys = false, float WaitMin = 0f, float WaitMax = 0f,
    int Volleys = 0, int ShotsMin = 1, int ShotsMax = 1);

/* Constraint: a volley count of 0 or less must be read as no limit (UNVERIFIED). Every gap must be above zero, or the actor fires every frame. */
public sealed class WeaponVolleys(PackageWeaponUse use, float shotSeconds, Random random)
{
    private const float MinShotSeconds = 0.05f;
    private readonly float _shot = float.IsFinite(shotSeconds) ? MathF.Max(shotSeconds, MinShotSeconds) : 1f;
    private int _shotsLeft;
    private int _fired;

    public float? AfterShot()
    {
        if (!use.InVolleys) return _shot;
        if (_shotsLeft == 0)
        {
            var fewest = Math.Max(1, use.ShotsMin);
            _shotsLeft = random.Next(fewest, Math.Max(fewest, use.ShotsMax) + 1);
        }
        if (--_shotsLeft > 0) return _shot;
        if (use.Volleys > 0 && ++_fired >= use.Volleys) return null;
        var least = Seconds(use.WaitMin);
        return MathF.Max(_shot, least + (float)random.NextDouble() * MathF.Max(0f, Seconds(use.WaitMax) - least));
    }

    private static float Seconds(float value) => float.IsFinite(value) ? MathF.Max(0f, value) : 0f;
}
