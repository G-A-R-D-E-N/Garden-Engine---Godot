namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;

public readonly record struct Rumble(double Strong, double Weak, double Seconds)
{
    public static Rumble? From(double? left, double? right, double? seconds)
    {
        if (left is not { } strong || right is not { } weak || seconds is not { } time || !(time > 0)) return null;
        var rumble = new Rumble(Math.Clamp(strong, 0, 1), Math.Clamp(weak, 0, 1), time);
        return rumble.Strong > 0 || rumble.Weak > 0 ? rumble : null;
    }

    public static Rumble? OfWeapon(IRecordReader reader, string weapon) => From(
        Number(reader, weapon, "WEAP\\RumbleLeftStrength"),
        Number(reader, weapon, "WEAP\\RumbleRightStrength"),
        Number(reader, weapon, "WEAP\\RumbleDuration"));

    public static Rumble? OfSettings(IRecordReader reader, string strengthSetting, string timeSetting)
    {
        var strength = GmstSettings.FloatValue(reader, strengthSetting);
        return From(strength, strength, GmstSettings.FloatValue(reader, timeSetting));
    }

    private static double? Number(IRecordReader reader, string id, string path) =>
        double.TryParse(reader.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
}
