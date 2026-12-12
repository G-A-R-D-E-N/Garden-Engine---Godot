using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests;

public class WeaponWeatherSfxTests
{
    [Fact]
    public void Reload_resolves_from_schema_when_present()
    {
        var paths = new string?[] { @"WEAP\SoundAttack", @"WEAP\SoundReload", @"WTHR\SoundReload" };
        Assert.Equal(@"WEAP\SoundReload", WeaponWeatherSfxRules.PickReloadField(paths));
        Assert.Equal(new[] { @"WEAP\SoundReload" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Reload, paths));
    }

    [Fact]
    public void Reload_is_absent_without_matching_schema_field()
    {
        Assert.Null(WeaponWeatherSfxRules.PickReloadField([@"WEAP\SoundAttack", @"WEAP\ReloadSeconds"]));
        Assert.Empty(WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Reload, null));
        Assert.Empty(WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Reload, []));
    }

    [Fact]
    public void Fire_cues_keep_existing_radicle_paths()
    {
        Assert.Equal(new[] { @"WEAP\SoundAttack2D" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Fire2D, null));
        Assert.Equal(new[] { @"WEAP\SoundAttack" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Fire3D, null));
        Assert.Equal(new[] { @"WEAP\SoundAttackFail" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.FireFail, null));
        Assert.Equal(new[] { @"WEAP\SoundAttackLoop" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.FireLoop, null));
        Assert.Equal(new[] { @"WEAP\SoundEquip" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.Equip, null));
        Assert.Equal(new[] { @"WEAP\SoundFastEquip" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.FastEquip, null));
        Assert.Equal(new[] { @"WEAP\SoundUnEquip" }, WeaponWeatherSfxRules.WeaponCuePaths(WeaponSfxCue.UnEquip, null));
    }

    [Fact]
    public void Reload_ignores_malformed_schema_paths()
    {
        var paths = new string?[] { null, "", "  ", "SoundReload", @"WEAP\", @"\SoundReload", @"WEAP\SoundReload2D", @"WEAP\SoundReload" };
        Assert.Equal(@"WEAP\SoundReload", WeaponWeatherSfxRules.PickReloadField(paths));
    }

    [Fact]
    public void Weather_specific_cues_resolve_from_schema()
    {
        var paths = new string?[]
        {
            @"WTHR\AmbientLight", @"WTHR\WindSpeed", @"WTHR\ThunderSound", @"WTHR\RainSound",
            @"WTHR\SnowSound", @"WTHR\WindSound", @"WEAP\SoundThunder",
        };
        Assert.Equal(@"WTHR\ThunderSound", WeaponWeatherSfxRules.PickWeatherField(paths, WeatherSfxCue.Thunder));
        Assert.Equal(@"WTHR\RainSound", WeaponWeatherSfxRules.PickWeatherField(paths, WeatherSfxCue.Rain));
        Assert.Equal(@"WTHR\SnowSound", WeaponWeatherSfxRules.PickWeatherField(paths, WeatherSfxCue.Snow));
        Assert.Equal(@"WTHR\WindSound", WeaponWeatherSfxRules.PickWeatherField(paths, WeatherSfxCue.Wind));
    }

    [Fact]
    public void Weather_ambient_prefers_generic_over_specific()
    {
        var paths = new string?[] { @"WTHR\RainSound", @"WTHR\SoundAmbient", @"WTHR\ThunderSound" };
        Assert.Equal(@"WTHR\SoundAmbient", WeaponWeatherSfxRules.PickWeatherField(paths, WeatherSfxCue.Ambient));
    }

    [Fact]
    public void Weather_missing_or_malformed_fields_resolve_to_nothing()
    {
        Assert.Null(WeaponWeatherSfxRules.PickWeatherField(null, WeatherSfxCue.Thunder));
        Assert.Null(WeaponWeatherSfxRules.PickWeatherField([], WeatherSfxCue.Ambient));
        Assert.Null(WeaponWeatherSfxRules.PickWeatherField([null, "", "WTHR\\", @"WTHR\ThunderFrequency"], WeatherSfxCue.Thunder));
        Assert.Null(WeaponWeatherSfxRules.PickWeatherField([@"WEAP\SoundThunder"], WeatherSfxCue.Thunder));
    }

    [Fact]
    public void Shortest_matching_sound_field_wins()
    {
        var paths = new string?[] { @"WTHR\SoundThunderDistant", @"WTHR\ThunderSound" };
        Assert.Equal(@"WTHR\ThunderSound", WeaponWeatherSfxRules.PickWeatherField(paths, WeatherSfxCue.Thunder));
    }

    [Fact]
    public void Footstep_surface_pick_keeps_existing_fallback()
    {
        var pairs = new (int? Material, int? Impact)[] { (1, 10), (2, 20) };
        Assert.Equal(20, FootstepPick(pairs, 2, new Dictionary<int, int>()));
        Assert.Equal(10, FootstepPick(pairs, 5, new Dictionary<int, int> { [5] = 1 }));
        Assert.Equal(10, FootstepPick(pairs, 9, new Dictionary<int, int>()));
        Assert.Equal(10, FootstepPick(pairs, null, new Dictionary<int, int>()));
        Assert.Null(FootstepPick([], 2, new Dictionary<int, int>()));
    }

    private static int? FootstepPick(IReadOnlyList<(int? Material, int? Impact)> pairs, int? material, Dictionary<int, int> parents) =>
        OpenCommonwealth.Services.Combat.FootstepRules.PickStepImpact(pairs, material, m => parents.TryGetValue(m, out var p) ? p : null);
}
