using System.Linq;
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
    public void Only_the_thunder_sound_type_is_a_one_shot()
    {
        Assert.Equal([false, false, false, true], new uint[] { 0, 1, 2, 3 }.Select(WeaponWeatherSfxRules.IsThunder));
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

    private static readonly WeatherLoopEntry[] Rain = [new("rain", true), new("wind", false)];
    private static readonly WeatherLoopEntry[] Storm = [new("downpour", true), new("wind", false), new("howl", false)];

    [Fact]
    public void A_steady_weather_plays_every_loop_at_full_gain()
    {
        var gains = WeatherLoopMix.Gains(Rain, null, new WeatherCrossfade("a", null, 0.3f, 0.5f, 0.5f));
        Assert.Equal(1f, gains["rain"]);
        Assert.Equal(1f, gains["wind"]);
    }

    [Fact]
    public void Precipitation_waits_for_its_fade_marks()
    {
        var early = WeatherLoopMix.Gains(Rain, Storm, new WeatherCrossfade("a", "b", 0.25f, 0.5f, 0.5f));
        Assert.Equal(0.5f, early["rain"], 3);
        Assert.False(early.ContainsKey("downpour"));
        Assert.Equal(0.25f, early["howl"], 3);

        var late = WeatherLoopMix.Gains(Rain, Storm, new WeatherCrossfade("a", "b", 0.75f, 0.5f, 0.5f));
        Assert.False(late.ContainsKey("rain"));
        Assert.Equal(0.5f, late["downpour"], 3);
    }

    [Fact]
    public void A_loop_in_both_weathers_keeps_the_louder_gain()
    {
        var gains = WeatherLoopMix.Gains(Rain, Storm, new WeatherCrossfade("a", "b", 0.25f, 0.5f, 0.5f));
        Assert.Equal(0.75f, gains["wind"], 3);
    }
}
