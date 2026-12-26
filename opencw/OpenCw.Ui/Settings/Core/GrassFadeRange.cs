namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System;
using global::System.Linq;

public sealed record GrassFadeRange(double MinStart, double MaxStart, double Fade)
{
    public const string SettingId = "display.grass_fade";
    public const string MinStartSetting = "fGrassMinStartFadeDistance:Grass";
    public const string MaxStartSetting = "fGrassMaxStartFadeDistance:Grass";
    public const string FadeSetting = "fGrassFadeRange:Grass";

    private static readonly SettingValue Untouched = DefaultSettingDefs.All.Single(def => def.Id == SettingId).Default;

    public static double? UserPosition(SettingValue applied) => applied == Untouched ? null : applied.Number;

    public static GrassFadeRange? Read(Func<string, double?> setting) =>
        setting(MinStartSetting) is { } min && setting(MaxStartSetting) is { } max && setting(FadeSetting) is { } fade && max > min && fade >= 0
            ? new GrassFadeRange(min, max, fade)
            : null;

    public (double Start, double End) Metres(double position, double unitsPerMetre, double reach)
    {
        if (!(position > 0)) return (0, 0);
        var start = MinStart + Math.Min(position, 1) * (MaxStart - MinStart);
        var end = Math.Min((start + Fade) / unitsPerMetre, reach);
        return (Math.Min(start / unitsPerMetre, end), end);
    }
}
}
