namespace OpenCommonwealth.Services.Ui.Swf
{
using System;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Hud;

public static class PowerArmorHudArt
{
    public const string HealthDialParent = HudArt.PowerArmorHealthDial;
    public const string ActionPointsDialParent = HudArt.PowerArmorActionPointsDial;
    public const string RadiationDialParent = HudArt.PowerArmorRadMeter;
    public const string CoreDialParent = HudArt.PowerArmorCoreDial;
    public const string CoreCountField = HudArt.PowerArmorCoreDial + "/CoreCount_tf";
    public const string HeadlampWidget = "RightMeters_mc/FlashLightWidget_mc";
    public const double NeedleLength = 26;
    public const double NeedleThickness = 3;
    public const double LowConditionAlpha = 0.65;
    public const double BrokenPartAlpha = 0.35;

    private static readonly string[] PartPaths = BuildPartPaths();

    private static string[] BuildPartPaths()
    {
        var values = Enum.GetValues<PowerArmorPartId>();
        int max = 0;
        for (int i = 0; i < values.Length; i++)
            if ((int)values[i] > max) max = (int)values[i];
        var paths = new string[max + 1];
        for (int i = 0; i < values.Length; i++)
        {
            int idx = (int)values[i];
            if (idx >= 0) paths[idx] = HudArt.PowerArmorPartPrefix + values[i];
        }
        return paths;
    }

    public static string PartPath(PowerArmorPartId partId)
    {
        int idx = (int)partId;
        return (uint)idx < (uint)PartPaths.Length && PartPaths[idx] is { } path
            ? path
            : HudArt.PowerArmorPartPrefix + partId;
    }

    public static bool IsActive(HudState s) =>
        !s.CharGenLimited && s.Instruments.IsGroupVisible(HudGroup.PowerArmor) && s.PowerArmorDialMode;

    public static HudColor ActiveTint(HudState s) =>
        IsActive(s) ? HudColor.PowerArmorAmber : s.Settings.Tint;

    public static double DialAngle(double fraction) => PowerArmorHudModel.DialAngle(fraction);

    public static double DialRadians(double fraction) => (DialAngle(fraction) - 90.0) * (Math.PI / 180.0);

    public static double HealthDialAngle(HudState s) => DialAngle(s.PowerArmorHealthFill);

    public static double ActionPointsDialAngle(HudState s) => DialAngle(s.PowerArmorActionPointsFill);

    public static double RadiationDialAngle(HudState s) => DialAngle(RadiationFill(s));

    public static double CoreDialAngle(HudState s) => DialAngle(s.PowerArmor.CoreFill);

    public static double PartAlpha(PowerArmorHudModel pa, PowerArmorPartView part) =>
        pa.Alpha * (part.Broken ? BrokenPartAlpha : part.Warn ? LowConditionAlpha : 1.0);

    public static void Apply(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var pa = s.PowerArmor;
        if (!IsActive(s))
        {
            HideAll(b, pa);
            return;
        }
        if (s.PowerArmorDashReady && s.PowerArmorDash.Active && s.PowerArmorDash.VisorFrameVisible)
        {
            HideAll(b, pa);
            BindHeadlamp(b, pa);
            BindParts(b, pa);
            BindWarning(b, s, pa, areaWidth, areaHeight);
            return;
        }
        BindDials(b, s, pa, areaWidth, areaHeight);
        BindHeadlamp(b, pa);
        BindParts(b, pa);
        BindWarning(b, s, pa, areaWidth, areaHeight);
    }

    private static double RadiationFill(HudState s) =>
        s.PowerArmor.RadiationFill ?? s.Instruments.Radiation;

    private static void HideAll(SwfBindings b, PowerArmorHudModel pa)
    {
        b.Hide.Add(HudArt.PowerArmorWarning);
        b.Hide.Add(HudArt.PowerArmorCoreDial);
        b.Hide.Add(HeadlampWidget);
        for (int i = 0; i < pa.Parts.Count; i++)
            b.Hide.Add(PartPath(pa.Parts[i].Id));
    }

    private static void BindDials(SwfBindings b, HudState s, PowerArmorHudModel pa, double areaWidth, double areaHeight)
    {
        var rads = RadiationFill(s);
        if (s.IsShown(HudElement.Health) && rads > 0)
        {
            b.Hide.Remove(RadiationDialParent);
            b.Show.Add(RadiationDialParent);
            if (s.Instruments.RadiationRate <= 0)
                b.Text[RadiationDialParent + "/RadsNumber_tf"] = "";
            if (HudStagePlacement.Compute(HudElement.Health, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } radPlace)
                b.Place[RadiationDialParent] = radPlace;
        }
        b.Show.Add(CoreDialParent);
        b.Alpha[CoreDialParent] = pa.Alpha;
        b.FillX[CoreDialParent + "/MeterBarInternal_mc"] = pa.CoreFill;
        b.Text[CoreDialParent + "/CorePercent_tf"] = pa.CorePercent.ToString(CultureInfo.InvariantCulture);
        b.Text[CoreCountField] = SwfBindings.Number(pa.CoreCount);
        AddNeedle(b, HealthDialParent, s.PowerArmorHealthFill, pa.Alpha);
        AddNeedle(b, ActionPointsDialParent, s.PowerArmorActionPointsFill, pa.Alpha);
        AddNeedle(b, RadiationDialParent, rads, pa.Alpha);
        AddNeedle(b, CoreDialParent, pa.CoreFill, pa.Alpha);
    }

    private static void AddNeedle(SwfBindings b, string parent, double fraction, double alpha) =>
        b.Sprites.Add(new SwfSprite("", parent, 0, 0, alpha, null,
            new SwfSpriteBar(0, -NeedleThickness / 2, NeedleLength, NeedleThickness, 1, 0),
            Rotation: DialRadians(fraction)));

    private static void BindHeadlamp(SwfBindings b, PowerArmorHudModel pa)
    {
        if (pa.HeadlampOn)
        {
            b.Hide.Remove(HeadlampWidget);
            b.Show.Add(HeadlampWidget);
            b.Alpha[HeadlampWidget] = pa.Alpha;
        }
        else
            b.Hide.Add(HeadlampWidget);
    }

    private static void BindParts(SwfBindings b, PowerArmorHudModel pa)
    {
        for (int i = 0; i < pa.Parts.Count; i++)
        {
            var part = pa.Parts[i];
            var path = PartPath(part.Id);
            if (part.Present)
            {
                b.Hide.Remove(path);
                b.Show.Add(path);
                b.Alpha[path] = PartAlpha(pa, part);
                b.FillX[path + "/MeterBarInternal_mc"] = part.Fill;
            }
            else
                b.Hide.Add(path);
        }
    }

    private static void BindWarning(SwfBindings b, HudState s, PowerArmorHudModel pa, double areaWidth, double areaHeight)
    {
        if (!pa.WarningVisible)
        {
            b.Hide.Add(HudArt.PowerArmorWarning);
            return;
        }
        var holder = HudArt.PowerArmorWarning + "/WarningTextHolder_mc";
        b.Hide.Remove(HudArt.PowerArmorWarning);
        b.Show.Add(HudArt.PowerArmorWarning);
        b.Show.Add(holder);
        b.Alpha[HudArt.PowerArmorWarning] = pa.WarningAlpha;
        b.Text[holder + "/PowerArmorLowBatteryWarning_tf"] = pa.WarningText;
        if (HudStagePlacement.Compute(HudElement.Ammo, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } place)
            b.Place[HudArt.PowerArmorWarning] = place;
    }
}
}
