namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;

public static class DamageResistanceRecords
{
    public const string BallisticPath = "ARMO\\BallisticDamageResist";
    public const string EnergyPath = "ARMO\\EnergyDamageResist";
    public const string RadiationPath = "ARMO\\RadiationDamageResist";
    public const string PoisonPath = "ARMO\\PoisonDamageResist";
    public const string RatingPath = "ARMO\\ArmorRating";
    public const string DamageResistPath = "ARMO\\DamageResist";
    public const string EnergyResistPath = "ARMO\\EnergyResist";
    public const string RadResistPath = "ARMO\\RadResist";
    public const string PoisonResistPath = "ARMO\\PoisonResist";

    public static DamageResistanceProfile OfArmor(IRecordReader reader, string armorKey, IEnumerable<string>? modKeys = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(armorKey) || reader.Signature(armorKey) != "ARMO") return DamageResistanceProfile.Zero;
        var total = new DamageResistanceProfile(
            First(reader, armorKey, BallisticPath, DamageResistPath, RatingPath),
            First(reader, armorKey, EnergyPath, EnergyResistPath),
            First(reader, armorKey, RadiationPath, RadResistPath),
            First(reader, armorKey, PoisonPath, PoisonResistPath));
        if (modKeys is null) return total;
        foreach (var modKey in modKeys) total = total.Plus(OfMod(reader, modKey));
        return total;
    }

    private static DamageResistanceProfile OfMod(IRecordReader reader, string modKey)
    {
        if (string.IsNullOrWhiteSpace(modKey) || reader.Signature(modKey) != "OMOD") return DamageResistanceProfile.Zero;
        return new DamageResistanceProfile(
            First(reader, modKey, BallisticPath, DamageResistPath, RatingPath),
            First(reader, modKey, EnergyPath, EnergyResistPath),
            First(reader, modKey, RadiationPath, RadResistPath),
            First(reader, modKey, PoisonPath, PoisonResistPath));
    }

    public static DamageResistanceProfile OfArmors(IRecordReader reader, IEnumerable<string>? armorKeys)
    {
        var total = DamageResistanceProfile.Zero;
        if (armorKeys is null) return total;
        foreach (var key in armorKeys) total = total.Plus(OfArmor(reader, key));
        return total;
    }

    public static DamageMitigationSettings Settings(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return DamageMitigationSettings.Read(editorId => reader.FindEditorId(editorId, GmstSettings.Signature) is { } id ? SafeScalar(reader, id) : null);
    }

    private static double First(IRecordReader reader, string id, params string[] paths)
    {
        foreach (var path in paths)
        {
            if (Number(reader.Scalar(id, path), out var value)) return value;
        }
        return 0;
    }

    private static bool Number(string? text, out double value)
    {
        value = 0;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= 0;
    }

    private static string? SafeScalar(IRecordReader reader, string id)
    {
        try { return reader.Scalar(id, GmstSettings.FloatPath); }
        catch (Exception) { return null; }
    }
}
}
