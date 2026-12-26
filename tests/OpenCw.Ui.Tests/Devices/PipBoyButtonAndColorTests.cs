using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyButtonAndColorTests
{
    private const ulong Start = 1000;
    private const ulong Threshold = Start + PipBoyButton.HoldMilliseconds;

    [Fact]
    public void ShortPressTapsOnRelease()
    {
        var button = new PipBoyButton();
        button.Press(Start, holdable: true);
        Assert.Equal(PipBoyButtonResult.None, button.Poll(Threshold - 1));
        Assert.Equal(PipBoyButtonResult.Tap, button.Release(Threshold - 1));
        Assert.Equal(PipBoyButtonResult.None, button.Release(Threshold));
    }

    [Fact]
    public void HoldFiresOnceAndReleaseDoesNotTap()
    {
        var button = new PipBoyButton();
        button.Press(Start, holdable: true);
        Assert.Equal(PipBoyButtonResult.Hold, button.Poll(Threshold));
        Assert.Equal(PipBoyButtonResult.None, button.Poll(Threshold + 1));
        Assert.Equal(PipBoyButtonResult.None, button.Release(Threshold + 2));
    }

    [Fact]
    public void LongPressReleasedBeforeAPollIsAHold()
    {
        var button = new PipBoyButton();
        button.Press(Start, holdable: true);
        Assert.Equal(PipBoyButtonResult.Hold, button.Release(Threshold));
    }

    [Fact]
    public void PressThatCannotHoldAlwaysTaps()
    {
        var button = new PipBoyButton();
        button.Press(Start, holdable: false);
        Assert.Equal(PipBoyButtonResult.None, button.Poll(Threshold));
        Assert.Equal(PipBoyButtonResult.Tap, button.Release(Threshold));
    }

    [Fact]
    public void CancelledPressDoesNothing()
    {
        var button = new PipBoyButton();
        button.Press(Start, holdable: true);
        button.Cancel();
        Assert.False(button.IsDown);
        Assert.Equal(PipBoyButtonResult.None, button.Poll(Threshold));
        Assert.Equal(PipBoyButtonResult.None, button.Release(Threshold));
    }

    [Fact]
    public void ChangedSlidersOverrideScreenColourAndDefaultsDoNot()
    {
        try
        {
            PipboyPrefs.ApplyUserSetting(1, 0.5, 0.25);
            Assert.Equal(new HudColor(1, 0.5, 0.25), PipboyPrefs.Load());
            PipboyPrefs.ApplyUserSetting(PipboyPrefs.Default.R, PipboyPrefs.Default.G, PipboyPrefs.Default.B);
            Assert.Null(PipboyPrefs.UserColor);
        }
        finally
        {
            PipboyPrefs.ApplyUserSetting(double.NaN, double.NaN, double.NaN);
        }
    }

    [Fact]
    public void UserColourReplacesThePipBoyLightColourOnly()
    {
        var profile = new PlayerLightProfile(LightRows.Read(_ => null, _ => false), true, null);
        var settings = new PlayerLightSettings(1f, 0f, 0f, 1f);
        var user = (0f, 0f, 1f);
        Assert.Equal((0f, 0f, 1f), PlayerLightProfiles.EffectiveColor(profile, settings, PlayerLightKind.Omni, user));
        Assert.Equal((1f, 0f, 0f), PlayerLightProfiles.EffectiveColor(profile, settings, PlayerLightKind.Omni));
        Assert.Equal(
            PlayerLightProfiles.EffectiveColor(profile, settings, PlayerLightKind.Spot),
            PlayerLightProfiles.EffectiveColor(profile, settings, PlayerLightKind.Spot, user));
    }

    [Fact]
    public void Damage_and_resistance_come_from_the_providers()
    {
        var model = new PlayerStatusModel(new LivePlayerStatus(damage: () => 18, resistances: () => new DamageResistanceProfile(Ballistic: 12, Energy: 7)));

        Assert.Equal("PHYSICAL 18", model.DamageLine);
        Assert.Equal("PHYSICAL 12  ENERGY 7", model.ResistLine);
        Assert.Null(new PlayerStatusModel(new LivePlayerStatus()).DamageLine);
        Assert.Null(new PlayerStatusModel(new LivePlayerStatus()).ResistLine);
    }

    [Fact]
    public void Listed_damage_follows_the_equipped_weapon()
    {
        var weapons = new WeaponController(new PlayerItems());
        Assert.Null(weapons.ListedDamage);

        Assert.True(weapons.Equip("W1", new WeaponInfo(new WeaponCore(9, "AMMO1", 6, 20, 0, 3000, 3),
            new WeaponTiming(new WeaponAnimationTiming(0.5, 2, 0), new WeaponPerformance(5, 0, 0)), new WeaponLinks(null, null, null))));

        Assert.Equal(25.0, weapons.ListedDamage);
    }

    [Fact]
    public void Footer_reports_the_carry_capacity()
    {
        var status = new LivePipBoyStatus(null, () => null, () => null, () => null, new PipBoyStatusProviders(CarryCapacity: () => 250));

        Assert.Equal(250.0, status.CarryCapacity);
    }
}
