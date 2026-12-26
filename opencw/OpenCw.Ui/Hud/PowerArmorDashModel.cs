using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Hud;

public readonly record struct PowerArmorDashInput
{
    public bool InPowerArmor { get; init; }
    public bool FirstPerson { get; init; }
    public double HeadingDegrees { get; init; }
    public double Health { get; init; }
    public double MaxHealth { get; init; }
    public double ActionPoints { get; init; }
    public double MaxActionPoints { get; init; }
    public double Rads { get; init; }
    public double MaxRads { get; init; }
    public double Fatigue { get; init; }
    public double MaxFatigue { get; init; }
    public double CoreCharge { get; init; }
    public bool PipBoyLightOn { get; init; }
    public int CoreCount { get; init; }
}

public readonly record struct PowerArmorDashState
{
    public static PowerArmorDashState Inactive => default;

    public bool Active { get; init; }
    public bool VisorFrameVisible { get; init; }
    public bool EmergencyLightOn { get; init; }
    public bool SpotLightVisible { get; init; }
    public double CompassDial { get; init; }
    public double HealthDial { get; init; }
    public double ActionPointsDial { get; init; }
    public double RadsDial { get; init; }
    public double FatigueDial { get; init; }
    public double BatteryDial { get; init; }
    public double CoreCountOnes { get; init; }
    public double CoreCountTens { get; init; }

    public void WriteGraphVariables(IDictionary<string, double> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target[PowerArmorDashModel.CompassVar] = CompassDial;
        target[PowerArmorDashModel.HealthVar] = HealthDial;
        target[PowerArmorDashModel.ActionPointsVar] = ActionPointsDial;
        target[PowerArmorDashModel.RadsVar] = RadsDial;
        target[PowerArmorDashModel.FatigueVar] = FatigueDial;
        target[PowerArmorDashModel.BatteryVar] = BatteryDial;
        target[PowerArmorDashModel.CoreCountOnesVar] = CoreCountOnes;
        target[PowerArmorDashModel.CoreCountTensVar] = CoreCountTens;
    }
}

public readonly record struct PowerArmorDialBinding(
    string NodeName,
    string Variable,
    double MinDegrees,
    double MaxDegrees);

public static class PowerArmorDashModel
{
    public const string GeometryNif = "Interface/Objects/PADashDials01.nif";
    public const string VisorFrameNode = "PADash01:0";
    public const string VisorPlaneNode = "Plane001";
    public const string CompassNode = "Compass";
    public const string SpotLightNode = "DashLightSpot:0";
    public const string ScopeLightNode = "DashLightAux:0";
    public const string AuxLightNode = "DashLightScope:0";
    public const string EmergencyLightEvent = "PADashLightOn";

    public const string CompassVar = "fHUD_CompassDial";
    public const string HealthVar = "fHUD_HPDial";
    public const string ActionPointsVar = "fHUD_PowerDial";
    public const string RadsVar = "fHUD_MaxPowerDial";
    public const string FatigueVar = "fHUD_FatigueDial";
    public const string BatteryVar = "fHUD_RadioDial";
    public const string CoreCountOnesVar = "fHUD_RadsCounterOnes";
    public const string CoreCountTensVar = "fHUD_RadsCounterTens";

    public const double DefaultBatteryCapacity = 100.0;
    public const double DefaultMaxRads = 1000.0;
    public const double DefaultMaxFatigue = 1000.0;
    public const double EmergencyBatteryThreshold = 0.15;

    private const double Aspect16x10 = 1.6;
    private const double AspectTolerance = 0.05;

    public static readonly IReadOnlyList<string> HiddenMarkerNodes =
    [
        "LocMarker",
        "LocMarkerDiscovered",
        "QuestMarker",
        "EnemyMarker",
    ];

    public static readonly IReadOnlyList<PowerArmorDialBinding> DialBindings =
    [
        new(CompassNode, CompassVar, 0.0, 360.0),
    ];

    public static PowerArmorDashState Compute(in PowerArmorDashInput input)
    {
        if (!input.InPowerArmor)
            return PowerArmorDashState.Inactive;

        double heading = NormalizeHeading(input.HeadingDegrees);
        double compass = Clamp01(1.0 - heading / 360.0);
        double health = SafeRatio(input.Health, input.MaxHealth);
        double ap = SafeRatio(input.ActionPoints, input.MaxActionPoints);
        double maxRads = input.MaxRads > 0 && double.IsFinite(input.MaxRads) ? input.MaxRads : DefaultMaxRads;
        double maxFatigue = input.MaxFatigue > 0 && double.IsFinite(input.MaxFatigue) ? input.MaxFatigue : DefaultMaxFatigue;
        double rads = 1.0 - SafeRatio(input.Rads, maxRads);
        double fatigue = 1.0 - SafeRatio(input.Fatigue, maxFatigue);
        double battery = SafeRatio(input.CoreCharge, DefaultBatteryCapacity);
        bool emergency = battery <= EmergencyBatteryThreshold;
        var (ones, tens) = CoreCountDigits(input.CoreCount);

        return new PowerArmorDashState
        {
            Active = true,
            VisorFrameVisible = input.FirstPerson,
            EmergencyLightOn = emergency,
            SpotLightVisible = input.PipBoyLightOn,
            CompassDial = compass,
            HealthDial = health,
            ActionPointsDial = ap,
            RadsDial = rads,
            FatigueDial = fatigue,
            BatteryDial = battery,
            CoreCountOnes = ones,
            CoreCountTens = tens,
        };
    }

    public static PowerArmorDashState FromHud(
        HudState state,
        bool firstPerson,
        bool pipBoyLightOn = false,
        double fatigue = 0.0,
        int coreCount = 0,
        double maxFatigue = DefaultMaxFatigue)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.PowerArmorActive)
            return PowerArmorDashState.Inactive;

        double hp = state.PowerArmor.HealthFill is { } hpFrac ? hpFrac : state.HealthCurrent;
        double maxHp = state.PowerArmor.HealthFill.HasValue ? 1.0 : state.HealthMax;
        double ap = state.PowerArmor.ActionPointsFill is { } apFrac ? apFrac : state.ActionPoints;
        double maxAp = state.PowerArmor.ActionPointsFill.HasValue ? 1.0 : state.ActionPointsMax;
        double radFrac = state.PowerArmor.RadiationFill ?? state.Instruments.Radiation;
        double rads = radFrac * DefaultMaxRads;
        double coreCharge = state.PowerArmor.CoreFill * DefaultBatteryCapacity;

        var input = new PowerArmorDashInput
        {
            InPowerArmor = true,
            FirstPerson = firstPerson,
            HeadingDegrees = state.CompassHeading,
            Health = hp,
            MaxHealth = maxHp,
            ActionPoints = ap,
            MaxActionPoints = maxAp,
            Rads = rads,
            MaxRads = DefaultMaxRads,
            Fatigue = fatigue,
            MaxFatigue = maxFatigue > 0 && double.IsFinite(maxFatigue) ? maxFatigue : DefaultMaxFatigue,
            CoreCharge = coreCharge,
            PipBoyLightOn = pipBoyLightOn,
            CoreCount = coreCount,
        };
        return Compute(input);
    }

    public static double NormalizeHeading(double degrees)
    {
        if (!double.IsFinite(degrees))
            return 0.0;
        double wrapped = degrees % 360.0;
        if (wrapped < 0.0)
            wrapped += 360.0;
        return wrapped >= 360.0 ? 0.0 : wrapped;
    }

    public static (double Ones, double Tens) CoreCountDigits(int count)
    {
        if (count <= 0)
            return (0.0, 0.0);
        if (count > 99)
            return (0.9, 0.9);
        return ((count % 10) * 0.1, ((count / 10) % 10) * 0.1);
    }

    public static (float X, float Y, float Z) TranslateOffsetForAspect(double width, double height)
    {
        if (width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height))
        {
            double aspect = width / height;
            if (Math.Abs(aspect - Aspect16x10) <= AspectTolerance)
                return (0f, 385f, -6.5f);
        }
        return (0f, 350f, -6.5f);
    }

    public static string ResolveMeshPath(string settingPath)
    {
        string path = string.IsNullOrWhiteSpace(settingPath) ? GeometryNif : settingPath.Trim();
        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase))
            return normalized;
        return "meshes/" + normalized.TrimStart('/');
    }

    private static double SafeRatio(double value, double max)
    {
        if (!double.IsFinite(value) || !double.IsFinite(max) || max <= 0.0)
            return 0.0;
        return Clamp01(value / max);
    }

    private static double Clamp01(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
}
