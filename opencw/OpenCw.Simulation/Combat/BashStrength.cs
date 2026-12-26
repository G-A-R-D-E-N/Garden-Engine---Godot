namespace OpenCommonwealth.Services.Combat
{
using global::OpenCommonwealth.Services.Ui.Records;

public static class BashStrength
{
    public static double? PlayerFactor(IRecordReader reader, double strength) =>
        GmstSettings.FloatOrNull(reader, "fWeaponBashPCMin") is { } min
        && GmstSettings.FloatOrNull(reader, "fWeaponBashPCMax") is { } max
        && min + strength * (max - min) / 100 is var factor && factor > 0 && double.IsFinite(factor)
            ? factor : null;
}
}
