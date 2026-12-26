using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class CarryBurdenTests
{
    [Fact]
    public void Capacity_adds_the_carry_weight_bonus()
    {
        Assert.Equal(275, new CarryCapacitySettings(200, 10).Capacity(5, 25));
        Assert.Equal(0, new CarryCapacitySettings(200, 10).Capacity(5, -400));
    }

    [Fact]
    public void Live_status_reports_the_carry_capacity()
    {
        var status = new LivePipBoyStatus(null, () => 1, () => null, () => null, new PipBoyStatusProviders(CarryCapacity: () => 250.0));
        Assert.Equal(250, status.CarryCapacity);
    }

    [Fact]
    public void Environment_rads_respect_armor_and_exposure_resistance_at_any_frame_rate()
    {
        static double Rads(double exposure, int ticks)
        {
            var vitals = new PlayerVitals(100, 100, 50, 50);
            vitals.SetResistanceBase(TrackedActorValue.RadResistExposure, exposure);
            var target = new PlayerVitalsTarget(vitals, () => new DamageResistanceProfile(Radiation: 100), () => TestResistance.Every(TestResistance.Rule()));
            for (var i = 0; i < ticks; i++) target.Irradiate(10.0 / ticks, 1.0 / ticks);
            return vitals.Rads;
        }

        Assert.InRange(Rads(0, 1), 0.001, 9.999);
        Assert.Equal(Rads(0, 1) / 2, Rads(50, 1), 6);
        Assert.Equal(Rads(50, 1), Rads(50, 60), 6);
    }

    [Fact]
    public void Predicted_health_damage_matches_the_armored_delivery()
    {
        var vitals = new PlayerVitals(100, 100, 50, 50);
        var target = new PlayerVitalsTarget(vitals, () => new DamageResistanceProfile(Ballistic: 100), () => TestResistance.Every(TestResistance.Rule()));
        var predicted = target.HealthDamage(20);
        Assert.InRange(predicted, 0.001, 19.999);
        target.Change(TrackedActorValue.Health, -20);
        Assert.Equal(100 - predicted, vitals.Health, 6);
        TypedDamageChannel[] energy = [new(DamageType.Energy, 1)];
        Assert.Equal(20, target.HealthDamage(20, energy), 6);
        target.Hit(20, DamageSource.Other, energy);
        Assert.Equal(80 - predicted, vitals.Health, 6);
    }
}
