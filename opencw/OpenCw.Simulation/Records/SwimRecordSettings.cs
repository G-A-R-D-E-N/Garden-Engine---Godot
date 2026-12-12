using System;
using System.Globalization;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth.Services.Ui.Records;

public static class SwimRecordSettings
{
    public const string DamagePath = "WATR\\Damage";
    public const string RadiationPath = "WATR\\Radiation";
    public const string FlagsPath = "WATR\\Flags";

    public static SwimSettings ReadSwim(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return SwimSettings.Read(editorId => GmstFloat(reader, editorId));
    }

    public static WaterTypeInfo Read(IRecordReader reader, string? waterTypeKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return WaterTypeInfo.Empty;
        if (reader.Signature(waterTypeKey) != "WATR") waterTypeKey = WatrKey(reader, waterTypeKey);
        if (string.IsNullOrWhiteSpace(waterTypeKey)) return WaterTypeInfo.Empty;
        var damage = Number(reader.Scalar(waterTypeKey, DamagePath));
        var radiation = Number(reader.Scalar(waterTypeKey, RadiationPath));
        var flags = Unsigned(reader.Scalar(waterTypeKey, FlagsPath));
        if (damage is null && radiation is null && flags is null) return WaterTypeInfo.Empty;
        return new WaterTypeInfo(damage ?? 0, radiation ?? 0, flags ?? 0);
    }

    private static string? WatrKey(IRecordReader reader, string waterTypeKey) =>
        reader.FindEditorId(waterTypeKey, "WATR");

    private static double? GmstFloat(IRecordReader reader, string editorId)
    {
        if (reader.FindEditorId(editorId, GmstSettings.Signature) is not { } id) return null;
        return Number(reader.Scalar(id, GmstSettings.FloatPath));
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static uint? Unsigned(string? text) =>
        uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
