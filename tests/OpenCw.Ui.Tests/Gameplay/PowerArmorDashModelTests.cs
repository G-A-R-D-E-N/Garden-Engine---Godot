using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Hud;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PowerArmorDashModelTests
{
    [Fact]
    public void Inactive_when_not_in_power_armor()
    {
        var state = PowerArmorDashModel.Compute(new PowerArmorDashInput
        {
            InPowerArmor = false,
            FirstPerson = true,
            HeadingDegrees = 90,
            Health = 100,
            MaxHealth = 100,
            ActionPoints = 50,
            MaxActionPoints = 100,
            CoreCharge = 10,
            PipBoyLightOn = true,
            CoreCount = 5,
        });

        Assert.Equal(PowerArmorDashState.Inactive, state);
        Assert.False(state.Active);
        Assert.False(state.VisorFrameVisible);
        Assert.False(state.EmergencyLightOn);
        Assert.False(state.SpotLightVisible);
    }

    [Fact]
    public void Computes_exact_dial_formulas_and_graph_variables()
    {
        var state = PowerArmorDashModel.Compute(new PowerArmorDashInput
        {
            InPowerArmor = true,
            FirstPerson = true,
            HeadingDegrees = 90,
            Health = 75,
            MaxHealth = 100,
            ActionPoints = 40,
            MaxActionPoints = 80,
            Rads = 250,
            MaxRads = 1000,
            Fatigue = 300,
            MaxFatigue = 1000,
            CoreCharge = 60,
            PipBoyLightOn = true,
            CoreCount = 42,
        });

        Assert.True(state.Active);
        Assert.True(state.VisorFrameVisible);
        Assert.False(state.EmergencyLightOn);
        Assert.True(state.SpotLightVisible);
        Assert.Equal(0.75, state.CompassDial, 6);
        Assert.Equal(0.75, state.HealthDial, 6);
        Assert.Equal(0.5, state.ActionPointsDial, 6);
        Assert.Equal(0.75, state.RadsDial, 6);
        Assert.Equal(0.7, state.FatigueDial, 6);
        Assert.Equal(0.6, state.BatteryDial, 6);
        Assert.Equal(0.2, state.CoreCountOnes, 6);
        Assert.Equal(0.4, state.CoreCountTens, 6);

        var vars = new Dictionary<string, double>();
        state.WriteGraphVariables(vars);
        Assert.Equal(state.CompassDial, vars[PowerArmorDashModel.CompassVar], 6);
        Assert.Equal(state.HealthDial, vars[PowerArmorDashModel.HealthVar], 6);
        Assert.Equal(state.ActionPointsDial, vars[PowerArmorDashModel.ActionPointsVar], 6);
        Assert.Equal(state.RadsDial, vars[PowerArmorDashModel.RadsVar], 6);
        Assert.Equal(state.FatigueDial, vars[PowerArmorDashModel.FatigueVar], 6);
        Assert.Equal(state.BatteryDial, vars[PowerArmorDashModel.BatteryVar], 6);
        Assert.Equal(state.CoreCountOnes, vars[PowerArmorDashModel.CoreCountOnesVar], 6);
        Assert.Equal(state.CoreCountTens, vars[PowerArmorDashModel.CoreCountTensVar], 6);
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(10.0, true)]
    [InlineData(15.0, true)]
    [InlineData(15.1, false)]
    [InlineData(100.0, false)]
    public void Emergency_light_triggers_at_or_below_threshold(double coreCharge, bool expectedEmergency)
    {
        var state = PowerArmorDashModel.Compute(new PowerArmorDashInput
        {
            InPowerArmor = true,
            FirstPerson = true,
            CoreCharge = coreCharge,
        });

        Assert.Equal(expectedEmergency, state.EmergencyLightOn);
    }

    [Fact]
    public void Third_person_culls_visor_frame_while_keeping_dials_active()
    {
        var first = PowerArmorDashModel.Compute(new PowerArmorDashInput
        {
            InPowerArmor = true,
            FirstPerson = true,
            Health = 80,
            MaxHealth = 100,
            CoreCharge = 50,
        });
        var third = PowerArmorDashModel.Compute(new PowerArmorDashInput
        {
            InPowerArmor = true,
            FirstPerson = false,
            Health = 80,
            MaxHealth = 100,
            CoreCharge = 50,
        });

        Assert.True(first.Active);
        Assert.True(first.VisorFrameVisible);
        Assert.True(third.Active);
        Assert.False(third.VisorFrameVisible);
        Assert.Equal(first.HealthDial, third.HealthDial, 6);
        Assert.Equal(first.BatteryDial, third.BatteryDial, 6);
    }

    [Fact]
    public void Heading_wraps_negative_and_overflow_and_hud_projection_binds_state()
    {
        Assert.Equal(0.0, PowerArmorDashModel.NormalizeHeading(360.0), 6);
        Assert.Equal(270.0, PowerArmorDashModel.NormalizeHeading(-90.0), 6);
        Assert.Equal(90.0, PowerArmorDashModel.NormalizeHeading(450.0), 6);
        Assert.Equal((0.0, 0.0), PowerArmorDashModel.CoreCountDigits(0));
        Assert.Equal((0.9, 0.9), PowerArmorDashModel.CoreCountDigits(150));
        Assert.Equal((0f, 385f, -6.5f), PowerArmorDashModel.TranslateOffsetForAspect(1920, 1200));
        Assert.Equal((0f, 350f, -6.5f), PowerArmorDashModel.TranslateOffsetForAspect(1920, 1080));
        Assert.Equal("meshes/Interface/Objects/PADashDials01.nif", PowerArmorDashModel.ResolveMeshPath(PowerArmorDashModel.GeometryNif));

        var hud = new HudState();
        hud.SetHeading(180);
        hud.SetHealth(60, 100);
        hud.SetActionPoints(25, 100);
        hud.Instruments.SetRadiation(0.2);
        hud.PowerArmor.Apply(new PowerArmorState(null, CoreCharge: 0.12, HasCore: true));
        hud.UpdatePowerArmorDash(firstPerson: false, pipBoyLightOn: true, fatigue: 100, coreCount: 7);

        Assert.True(hud.PowerArmorDash.Active);
        Assert.False(hud.PowerArmorDash.VisorFrameVisible);
        Assert.True(hud.PowerArmorDash.EmergencyLightOn);
        Assert.True(hud.PowerArmorDash.SpotLightVisible);
        Assert.Equal(0.5, hud.PowerArmorDash.CompassDial, 6);
        Assert.Equal(0.6, hud.PowerArmorDash.HealthDial, 6);
        Assert.Equal(0.25, hud.PowerArmorDash.ActionPointsDial, 6);
        Assert.Equal(0.8, hud.PowerArmorDash.RadsDial, 6);
        Assert.Equal(0.9, hud.PowerArmorDash.FatigueDial, 6);
        Assert.Equal(0.12, hud.PowerArmorDash.BatteryDial, 6);
        Assert.Equal(0.7, hud.PowerArmorDash.CoreCountOnes, 6);
        Assert.Equal(0.0, hud.PowerArmorDash.CoreCountTens, 6);

        hud.PowerArmor.Apply(new PowerArmorState(null, CoreCharge: 0.5, HasCore: true) { RadiationFraction = 0.5 });
        hud.UpdatePowerArmorDash(firstPerson: true);
        Assert.Equal(0.5, hud.PowerArmorDash.RadsDial, 6);

        hud.PowerArmor.Apply(new PowerArmorState(null, CoreCharge: 0.5, HasCore: true) { RadiationFraction = 0.25 });
        hud.UpdatePowerArmorDash(firstPerson: true);
        Assert.Equal(0.75, hud.PowerArmorDash.RadsDial, 6);

        hud.UpdatePowerArmorDash(firstPerson: true, fatigue: 1000, maxFatigue: 2000);
        Assert.Equal(0.5, hud.PowerArmorDash.FatigueDial, 6);

        hud.UpdatePowerArmorDash(firstPerson: true, fatigue: 1000, maxFatigue: 1000);
        Assert.Equal(0.0, hud.PowerArmorDash.FatigueDial, 6);
    }
}
