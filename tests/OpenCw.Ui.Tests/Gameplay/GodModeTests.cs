using OpenCommonwealth.Services.Combat;
using Xunit;

namespace OpenCw.Ui.Tests;

[CollectionDefinition("PlayerHealth", DisableParallelization = true)]
public sealed class PlayerHealthCollection;

[Collection("PlayerHealth")]
public sealed class GodModeTests
{
    [Fact]
    public void GodModeBlocksDamageUntilALoadOrNewGame()
    {
        var vitals = PlayerHealth.Attach(100, 100, 50, 50)!;
        PlayerHealth.GodMode = true;
        vitals.AddHealth(-30);
        Assert.Equal(100, vitals.Health);
        PlayerHealth.ApplySnapshot(vitals.Capture());
        Assert.False(PlayerHealth.GodMode);
        PlayerHealth.GodMode = true;
        PlayerHealth.Detach();
        Assert.False(PlayerHealth.GodMode);
        vitals.AddHealth(-30);
        Assert.Equal(70, vitals.Health);
    }

    [Fact]
    public void ImmortalModeTakesDamageButStaysAliveUntilALoad()
    {
        var vitals = PlayerHealth.Attach(100, 100, 50, 50)!;
        PlayerHealth.Immortal = true;
        vitals.AddHealth(-30);
        Assert.Equal(70, vitals.Health);
        vitals.AddHealth(-500);
        Assert.Equal(1, vitals.Health);
        PlayerHealth.Immortal = false;
        vitals.AddHealth(-0.75);
        PlayerHealth.Immortal = true;
        vitals.AddHealth(0.25);
        Assert.Equal(0.5, vitals.Health);
        PlayerHealth.Detach();
        Assert.False(PlayerHealth.Immortal);
    }

    [Fact]
    public void VatsScalesTheDamageThePlayerTakesUntilItCloses()
    {
        var before = PlayerHealth.IncomingDamage(50, DamageSource.Other).Damage;
        PlayerHealth.VatsDamageTaken = 0.1;
        try
        {
            Assert.Equal(before * 0.1, PlayerHealth.IncomingDamage(50, DamageSource.Other).Damage, 6);
        }
        finally { PlayerHealth.Detach(); }
        Assert.Equal(before, PlayerHealth.IncomingDamage(50, DamageSource.Other).Damage, 6);
    }

    [Fact]
    public void GodModeRefusesATimedHealthDoseButNotARadiationDose()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        var target = new PlayerVitalsTarget(vitals);
        var wasGodMode = PlayerHealth.GodMode;
        try
        {
            PlayerHealth.GodMode = true;
            Assert.False(target.QueueDose(TrackedActorValue.Health, 30, 10, "source", "effect"));
            Assert.True(target.QueueDose(TrackedActorValue.Rads, 30, 10, "source", "effect"));
        }
        finally { PlayerHealth.GodMode = wasGodMode; }
        Assert.Equal(0, vitals.PendingDamage);
        vitals.Tick(10);
        Assert.Equal(30, vitals.Rads, 6);
    }
}
