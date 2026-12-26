using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Mods;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class VehicleHudTests
{
    private sealed class FakeVehicleSource : IVehicleSource
    {
        public VehicleTelemetry? Current { get; set; }
        public Dictionary<string, string> Bindings { get; } = new();
        public string? ResolveBinding(string role) => Bindings.GetValueOrDefault(role);
    }

    private static VehicleTelemetry Healthy(
        string name = "CORVEGA ATOMIC",
        double speed = 42,
        double maxSpeed = 120,
        double reactor = 0.65,
        VehicleGear gear = VehicleGear.Drive,
        bool hasCore = true,
        double coreCharge = 0.8,
        int coreMinutes = 14,
        double hull = 0.9,
        bool headlights = true,
        bool handbrake = false,
        string radio = "Diamond City Radio",
        string warningText = "") =>
        new(name, speed, maxSpeed, reactor, gear, hasCore, coreCharge, coreMinutes, hull, headlights, handbrake, radio, warningText);

    [Fact]
    public void FadeInAndOutFollowConfiguredDurations()
    {
        var model = new VehicleHudModel();
        Assert.False(model.Visible);
        Assert.Equal(0, model.Alpha);

        model.Apply(Healthy());
        Assert.True(model.Visible);
        Assert.Equal(0, model.Alpha);

        model.Tick(VehicleHudModel.FadeInSeconds / 2);
        Assert.InRange(model.Alpha, 0.49, 0.51);

        model.Tick(VehicleHudModel.FadeInSeconds);
        Assert.Equal(1, model.Alpha);

        model.Apply(null);
        Assert.False(model.Visible);
        model.Tick(VehicleHudModel.FadeOutSeconds / 2);
        Assert.InRange(model.Alpha, 0.49, 0.51);

        model.Tick(VehicleHudModel.FadeOutSeconds);
        Assert.Equal(0, model.Alpha);
    }

    [Fact]
    public void NeedleDampingSmoothlyApproachesTargetSpeedAndReactorOutput()
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy(speed: 100, maxSpeed: 120, reactor: 0.8));

        Assert.Equal(100, model.TargetMph);
        Assert.Equal(0, model.DisplayedMph);
        Assert.Equal(0.8, model.ReactorOutput);
        Assert.Equal(0, model.DisplayedReactorOutput);

        model.Tick(0.05);
        Assert.True(model.DisplayedMph > 0 && model.DisplayedMph < 100);
        Assert.True(model.DisplayedReactorOutput > 0 && model.DisplayedReactorOutput < 0.8);

        for (int i = 0; i < 40; i++)
            model.Tick(0.05);

        Assert.InRange(model.DisplayedMph, 99.9, 100.0);
        Assert.InRange(model.DisplayedReactorOutput, 0.799, 0.801);
    }

    [Fact]
    public void GearAndTelemetryFieldsMapAndClampCorrectly()
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy(
            name: "FLEA SEDAN",
            speed: 150,
            maxSpeed: 120,
            reactor: 1.5,
            gear: VehicleGear.Reverse,
            hasCore: true,
            coreCharge: 0.456,
            coreMinutes: 9,
            hull: -0.2,
            headlights: false,
            handbrake: true,
            radio: "Classical Radio"));

        Assert.Equal("FLEA SEDAN", model.DisplayName);
        Assert.Equal(120, model.MaxSpeedMph);
        Assert.Equal(120, model.TargetMph);
        Assert.Equal(1.0, model.ReactorOutput);
        Assert.Equal(VehicleGear.Reverse, model.Gear);
        Assert.True(model.HasCore);
        Assert.False(model.NoCore);
        Assert.Equal(0.456, model.CoreFill, 6);
        Assert.Equal(46, model.CorePercent);
        Assert.Equal("9 min", model.CoreMinutesText);
        Assert.Equal(0, model.HullIntegrity);
        Assert.True(model.ReactorCritical);
        Assert.False(model.HeadlightsOn);
        Assert.True(model.HandbrakeOn);
        Assert.Equal("Classical Radio", model.RadioStation);
    }

    [Fact]
    public void NoCoreAndLowCoreTriggerWarningsAndSound()
    {
        var model = new VehicleHudModel();
        var cues = new List<string>();
        model.SoundRequested += cues.Add;

        model.Apply(Healthy(hasCore: false, coreCharge: 0.9, coreMinutes: 5));
        Assert.True(model.NoCore);
        Assert.False(model.HasCore);
        Assert.Equal(0, model.CoreFill);
        Assert.Equal(0, model.CorePercent);
        Assert.Equal("", model.CoreMinutesText);
        Assert.True(model.WarningActive);
        Assert.True(model.WarningVisible);
        Assert.Equal(VehicleHudModel.NoCoreWarning, model.WarningText);
        Assert.Equal(new[] { VehicleHudModel.WarnCue }, cues);

        // Clear warning by installing a healthy core.
        model.Apply(Healthy(hasCore: true, coreCharge: 0.8));
        Assert.False(model.WarningActive);
        Assert.Equal("", model.WarningText);
        model.Tick(VehicleHudModel.WarningFadeOutSeconds);
        Assert.False(model.WarningVisible);
        Assert.Equal(0, model.WarningAlpha);

        // Drop to low core threshold.
        model.Apply(Healthy(hasCore: true, coreCharge: VehicleHudModel.LowCoreFraction));
        Assert.True(model.WarningActive);
        Assert.Equal(VehicleHudModel.LowCoreWarning, model.WarningText);
        Assert.Equal(2, cues.Count);
    }

    [Fact]
    public void ReactorCriticalPulsesWarningAlphaAndRepeatsCue()
    {
        var model = new VehicleHudModel();
        var cues = new List<string>();
        model.SoundRequested += cues.Add;

        model.Apply(Healthy(hull: VehicleHudModel.CriticalHullFraction));
        Assert.True(model.ReactorCritical);
        Assert.True(model.WarningActive);
        Assert.Equal(VehicleHudModel.CriticalHullWarning, model.WarningText);
        Assert.Single(cues);

        model.Tick(VehicleHudModel.FadeInSeconds);
        Assert.Equal(1, model.Alpha);

        // Pulse stays bounded between PulseLowAlpha and 1.0 when fully faded in.
        double minAlpha = 1;
        double maxAlpha = 0;
        for (int i = 0; i < 40; i++)
        {
            model.Tick(0.025);
            minAlpha = System.Math.Min(minAlpha, model.WarningAlpha);
            maxAlpha = System.Math.Max(maxAlpha, model.WarningAlpha);
        }
        Assert.InRange(minAlpha, VehicleHudModel.PulseLowAlpha - 0.02, VehicleHudModel.PulseLowAlpha + 0.05);
        Assert.InRange(maxAlpha, 0.95, 1.0);

        // Advance past repeat interval to trigger another cue.
        model.Tick(VehicleHudModel.WarnRepeatSeconds);
        Assert.Equal(2, cues.Count);
        Assert.All(cues, c => Assert.Equal(VehicleHudModel.WarnCue, c));
    }

    [Fact]
    public void SyncAndBindingResolverWorkAsExpected()
    {
        var source = new FakeVehicleSource
        {
            Current = Healthy(warningText: "CUSTOM WARN"),
        };
        source.Bindings["exit"] = "E";

        var model = new VehicleHudModel();
        model.Sync(source);

        Assert.True(model.Visible);
        Assert.Equal("CUSTOM WARN", model.WarningText);
        Assert.Equal("E", model.ResolveBinding("exit"));

        model.SetBindingResolver(role => role == "exit" ? "F" : null);
        Assert.Equal("F", model.ResolveBinding("exit"));
    }

    [Fact]
    public void HudStateTracksVehicleActiveAndIsVehicleDrawn()
    {
        var hud = new HudState();
        Assert.False(hud.VehicleActive);
        Assert.False(hud.IsVehicleDrawn);

        hud.Vehicle.Apply(Healthy());
        Assert.True(hud.VehicleActive);
        Assert.False(hud.IsVehicleDrawn);

        hud.Tick(VehicleHudModel.FadeInSeconds);
        Assert.True(hud.VehicleActive);
        Assert.True(hud.IsVehicleDrawn);

        int token = hud.PushHidden();
        Assert.False(hud.VehicleActive);
        Assert.False(hud.IsVehicleDrawn);

        hud.PopHidden(token);
        Assert.True(hud.VehicleActive);
        Assert.True(hud.IsVehicleDrawn);

        hud.Vehicle.Apply(null);
        Assert.False(hud.VehicleActive);
        Assert.True(hud.IsVehicleDrawn);

        hud.Tick(VehicleHudModel.FadeOutSeconds);
        Assert.False(hud.IsVehicleDrawn);
    }

    [Fact]
    public void NonPositiveOrNonFiniteTickIsIgnored()
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy(speed: 50));

        model.Tick(0);
        model.Tick(-1);
        model.Tick(double.NaN);
        model.Tick(double.PositiveInfinity);

        Assert.Equal(0, model.Alpha);
        Assert.Equal(0, model.DisplayedMph);
    }

    private sealed class StubConsoleHost : IConsoleHost
    {
        public ConsoleResult Execute(string line, ConsoleTarget? target) => ConsoleResult.Error($"Unknown: {line}");
        public IReadOnlyList<string> Complete(string prefix) => [];
        public ConsoleTarget? Pick(double x, double y) => null;
    }

    [Theory]
    [InlineData(VehicleDomain.Car, false)]
    [InlineData(VehicleDomain.Bus, false)]
    [InlineData(VehicleDomain.Tank, false)]
    [InlineData(VehicleDomain.Train, false)]
    [InlineData(VehicleDomain.Boat, false)]
    [InlineData(VehicleDomain.Plane, true)]
    [InlineData(VehicleDomain.Vtol, true)]
    [InlineData(VehicleDomain.Airship, true)]
    public void VehicleDomainMapsIsAirborneCorrectly(VehicleDomain domain, bool expectedAirborne)
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy() with { Domain = domain });

        Assert.Equal(domain, model.Domain);
        Assert.Equal(expectedAirborne, model.IsAirborne);
    }

    [Fact]
    public void DisplayedAltitudeFeetDampsAndFlightTelemetrySanitizes()
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy(speed: 180, maxSpeed: 400) with
        {
            Domain = VehicleDomain.Vtol,
            AltitudeFeet = 1200,
            PitchDegrees = 120,
            RollDegrees = -220,
            HeadingDegrees = -45,
            VerticalSpeedFpm = 450,
            ThrottlePercent = 135,
        });

        Assert.Equal(1200, model.AltitudeFeet);
        Assert.Equal(0, model.DisplayedAltitudeFeet);
        Assert.Equal(90, model.PitchDegrees);
        Assert.Equal(-180, model.RollDegrees);
        Assert.Equal(315, model.HeadingDegrees);
        Assert.Equal(450, model.VerticalSpeedFpm);
        Assert.Equal(100, model.ThrottlePercent);

        model.Tick(0.05);
        Assert.True(model.DisplayedAltitudeFeet > 0 && model.DisplayedAltitudeFeet < 1200);

        for (int i = 0; i < 40; i++)
            model.Tick(0.05);

        Assert.InRange(model.DisplayedAltitudeFeet, 1199.0, 1200.0);

        model.Apply(Healthy() with
        {
            Domain = VehicleDomain.Airship,
            AltitudeFeet = double.NaN,
            PitchDegrees = double.PositiveInfinity,
            RollDegrees = double.NegativeInfinity,
            HeadingDegrees = double.NaN,
            VerticalSpeedFpm = double.PositiveInfinity,
            ThrottlePercent = double.NaN,
        });

        Assert.Equal(0, model.AltitudeFeet);
        Assert.Equal(0, model.PitchDegrees);
        Assert.Equal(0, model.RollDegrees);
        Assert.Equal(0, model.HeadingDegrees);
        Assert.Equal(0, model.VerticalSpeedFpm);
        Assert.Equal(0, model.ThrottlePercent);
    }

    [Fact]
    public void StallWarningTriggersCueAndRespectsReactorCriticalPrecedence()
    {
        var model = new VehicleHudModel();
        var cues = new List<string>();
        model.SoundRequested += cues.Add;

        // Low altitude or high speed should not stall.
        model.Apply(Healthy(speed: 20, maxSpeed: 300) with { Domain = VehicleDomain.Plane, AltitudeFeet = 25 });
        Assert.False(model.StallWarning);
        Assert.False(model.WarningActive);
        Assert.Empty(cues);

        // Plane above 25 ft and below 35 mph stalls.
        model.Apply(Healthy(speed: 34, maxSpeed: 300) with { Domain = VehicleDomain.Plane, AltitudeFeet = 150 });
        Assert.True(model.StallWarning);
        Assert.True(model.WarningActive);
        Assert.Equal("STALL — NOSE DOWN", model.WarningText);
        Assert.Equal(new[] { VehicleHudModel.WarnCue }, cues);

        // ReactorCritical takes precedence over StallWarning.
        model.Apply(Healthy(speed: 30, maxSpeed: 300, hull: VehicleHudModel.CriticalHullFraction) with
        {
            Domain = VehicleDomain.Plane,
            AltitudeFeet = 150,
        });
        Assert.True(model.StallWarning);
        Assert.True(model.ReactorCritical);
        Assert.Equal(VehicleHudModel.CriticalHullWarning, model.WarningText);

        // Non-plane domain does not trigger StallWarning.
        model.Apply(Healthy(speed: 10, maxSpeed: 120) with { Domain = VehicleDomain.Vtol, AltitudeFeet = 200 });
        Assert.False(model.StallWarning);
        Assert.False(model.WarningActive);
    }

    [Fact]
    public void RuntimeConsoleHostHandlesSpawnVehicleAndSpawnCar()
    {
        var calls = new List<string?>();
        var host = new RuntimeConsoleHost(
            new StubConsoleHost(),
            carSpawner: kind =>
            {
                calls.Add(kind);
                return (true, $"Spawned {kind ?? "default"}");
            });

        Assert.Contains("spawn_vehicle", host.Complete("spawn_"));
        Assert.Contains("spawn_car", host.Complete("spawn_"));

        var prydwen = host.Execute("spawn_vehicle prydwen", null);
        Assert.Equal(ConsoleSeverity.Info, prydwen.Lines[0].Severity);
        Assert.Equal("Spawned prydwen", prydwen.Lines[0].Text);

        var car = host.Execute("spawn_car", null);
        Assert.Equal(ConsoleSeverity.Info, car.Lines[0].Severity);
        Assert.Equal("Spawned default", car.Lines[0].Text);

        var usage = host.Execute("spawn_vehicle a b", null);
        Assert.Equal(ConsoleSeverity.Error, usage.Lines[0].Severity);
        Assert.Contains("prydwen", usage.Lines[0].Text);

        Assert.Equal(new string?[] { "prydwen", null }, calls);
    }

    [Fact]
    public void AmphibiousConstitutionSwitchesBetweenBoatAndAirshipHudAndConsoleAcceptsCommand()
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy(name: "U.S.S. CONSTITUTION", speed: 22, maxSpeed: 75) with
        {
            Domain = VehicleDomain.Boat,
            AltitudeFeet = 0,
        });
        Assert.Equal(VehicleDomain.Boat, model.Domain);
        Assert.False(model.IsAirborne);

        model.Apply(Healthy(name: "U.S.S. CONSTITUTION", speed: 58, maxSpeed: 75) with
        {
            Domain = VehicleDomain.Airship,
            AltitudeFeet = 180,
            VerticalSpeedFpm = 900,
        });
        Assert.Equal(VehicleDomain.Airship, model.Domain);
        Assert.True(model.IsAirborne);

        model.Apply(Healthy(name: "U.S.S. CONSTITUTION", speed: 12, maxSpeed: 75) with
        {
            Domain = VehicleDomain.Boat,
            AltitudeFeet = 0,
        });
        Assert.Equal(VehicleDomain.Boat, model.Domain);
        Assert.False(model.IsAirborne);

        var spawned = new List<string?>();
        var host = new RuntimeConsoleHost(
            new StubConsoleHost(),
            carSpawner: kind =>
            {
                spawned.Add(kind);
                return (true, $"Spawned {kind}");
            });

        var result = host.Execute("spawn_vehicle constitution", null);
        Assert.Equal(ConsoleSeverity.Info, result.Lines[0].Severity);
        Assert.Equal("Spawned constitution", result.Lines[0].Text);
        Assert.Equal(new string?[] { "constitution" }, spawned);

        var usage = host.Execute("spawn_vehicle a b", null);
        Assert.Equal(ConsoleSeverity.Error, usage.Lines[0].Severity);
        Assert.Contains("constitution", usage.Lines[0].Text);
    }

    [Fact]
    public void EngineModsBuiltinsRegistersAllSixVehicleSettingsAndSyncsLive()
    {
        try
        {
            VehicleModSettings.ResetDefaults();
            var registry = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
            {
                IncludeSharedExtensions = false,
            });

            var entry = Assert.Single(registry.Entries, e => e.Id == "garden.vehicles.drivables");
            Assert.Equal("BUILT-IN", entry.StatusBadge);
            Assert.Contains("cars", entry.Summary);
            Assert.Contains("buses", entry.Summary);
            Assert.Contains("tanks", entry.Summary);
            Assert.Contains("trains", entry.Summary);
            Assert.Contains("planes", entry.Summary);
            Assert.Contains("Vertibirds", entry.Summary);
            Assert.Contains("Prydwen", entry.Summary);
            Assert.Contains("boats", entry.Summary);

            Assert.Equal(6, entry.Settings.Count);
            Assert.Contains(entry.Settings, s => s.Id == "camera_mode");
            Assert.Contains(entry.Settings, s => s.Id == "hud_telemetry");
            Assert.Contains(entry.Settings, s => s.Id == "steering_sensitivity");
            Assert.Contains(entry.Settings, s => s.Id == "infinite_fuel");
            Assert.Contains(entry.Settings, s => s.Id == "reactor_damage");
            Assert.Contains(entry.Settings, s => s.Id == "classic_amber_hud");

            entry.SetEnabled(false);
            Assert.False(VehicleModSettings.Enabled);

            entry.Settings[0].SetValue(EngineModValue.FromChoice("orbit"));
            Assert.Equal("orbit", VehicleModSettings.DefaultCameraMode);

            entry.Settings[1].SetValue(EngineModValue.FromBool(false));
            Assert.False(VehicleModSettings.HudTelemetryEnabled);

            entry.Settings[2].SetValue(EngineModValue.FromNumber(1.65));
            Assert.Equal(1.65, VehicleModSettings.SteeringSensitivity, 6);

            entry.Settings[3].SetValue(EngineModValue.FromBool(false));
            Assert.False(VehicleModSettings.InfiniteFuel);

            entry.Settings[4].SetValue(EngineModValue.FromBool(false));
            Assert.False(VehicleModSettings.ReactorDamageEnabled);

            entry.Settings[5].SetValue(EngineModValue.FromBool(true));
            Assert.True(VehicleModSettings.ClassicAmberDashboard);
        }
        finally
        {
            VehicleModSettings.ResetDefaults();
        }
    }

    [Fact]
    public void HudStateIsVehicleDrawnRespectsHudTelemetryEnabled()
    {
        try
        {
            VehicleModSettings.ResetDefaults();
            var hud = new HudState();
            hud.Vehicle.Apply(Healthy());
            hud.Tick(VehicleHudModel.FadeInSeconds);

            Assert.True(hud.VehicleActive);
            Assert.True(hud.IsVehicleDrawn);

            VehicleModSettings.HudTelemetryEnabled = false;
            Assert.True(hud.VehicleActive);
            Assert.False(hud.IsVehicleDrawn);

            VehicleModSettings.HudTelemetryEnabled = true;
            Assert.True(hud.IsVehicleDrawn);
        }
        finally
        {
            VehicleModSettings.ResetDefaults();
        }
    }

    [Theory]
    [InlineData(VehicleDomain.Vtol, 12.5, -18.0, 270.0, 320.0, 74.0)]
    [InlineData(VehicleDomain.Plane, -8.0, 32.5, 45.0, -450.0, 88.0)]
    public void FlightHudTelemetryMapsVtolAndPlaneAttitudeCorrectly(
        VehicleDomain domain,
        double pitch,
        double roll,
        double heading,
        double vsi,
        double throttle)
    {
        var model = new VehicleHudModel();
        model.Apply(Healthy(speed: 145, maxSpeed: 280) with
        {
            Domain = domain,
            AltitudeFeet = 640,
            PitchDegrees = pitch,
            RollDegrees = roll,
            HeadingDegrees = heading,
            VerticalSpeedFpm = vsi,
            ThrottlePercent = throttle,
        });

        Assert.True(model.IsAirborne);
        Assert.Equal(domain, model.Domain);
        Assert.Equal(pitch, model.PitchDegrees, 3);
        Assert.Equal(roll, model.RollDegrees, 3);
        Assert.Equal(heading, model.HeadingDegrees, 3);
        Assert.Equal(vsi, model.VerticalSpeedFpm, 3);
        Assert.Equal(throttle, model.ThrottlePercent, 3);
    }
}
