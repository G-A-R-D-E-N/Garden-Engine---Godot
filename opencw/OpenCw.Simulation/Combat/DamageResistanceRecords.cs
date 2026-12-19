namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::OpenCommonwealth.Services.Ui.Records;
using OmodPropertyEntry = global::Radicle.Interop.OmodPropertyEntry;
using OmodValueType = global::Radicle.Interop.OmodValueType;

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
    public const ushort ArmorRatingProperty = 6;
    public const ushort ArmorDamageTypeValuesProperty = 9;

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
        foreach (var modKey in modKeys) total = ApplyMod(reader, total, modKey);
        return total;
    }

    private static DamageResistanceProfile ApplyMod(IRecordReader reader, DamageResistanceProfile current, string modKey)
    {
        if (string.IsNullOrWhiteSpace(modKey) || reader.Signature(modKey) != "OMOD") return current;
        if (reader.OmodProperties(modKey) is { Count: > 0 } rows)
            return ApplyOmodProperties(reader, current, rows);
        return current.Plus(new DamageResistanceProfile(
            First(reader, modKey, BallisticPath, DamageResistPath, RatingPath),
            First(reader, modKey, EnergyPath, EnergyResistPath),
            First(reader, modKey, RadiationPath, RadResistPath),
            First(reader, modKey, PoisonPath, PoisonResistPath)));
    }

    private static DamageResistanceProfile ApplyOmodProperties(
        IRecordReader reader, DamageResistanceProfile profile, IReadOnlyList<OmodPropertyEntry> rows)
    {
        double ballistic = profile.Ballistic;
        double energy = profile.Energy;
        double radiation = profile.Radiation;
        double poison = profile.Poison;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Property == ArmorRatingProperty)
                ballistic = FoldNumeric(ballistic, row);
            else if (row.Property == ArmorDamageTypeValuesProperty && row.Value1Form is { } dmgt)
                ApplyDamageTypeRow(reader, dmgt.ToString(), row, ref ballistic, ref energy, ref radiation, ref poison);
        }
        return new DamageResistanceProfile(ballistic, energy, radiation, poison);
    }

    private static void ApplyDamageTypeRow(
        IRecordReader reader, string dmgtKey, OmodPropertyEntry row,
        ref double ballistic, ref double energy, ref double radiation, ref double poison)
    {
        var label = reader.EditorId(dmgtKey) ?? dmgtKey;
        if (label.Contains("energy", StringComparison.OrdinalIgnoreCase)) energy = FoldNumeric(energy, row);
        else if (label.Contains("rad", StringComparison.OrdinalIgnoreCase)) radiation = FoldNumeric(radiation, row);
        else if (label.Contains("poison", StringComparison.OrdinalIgnoreCase)) poison = FoldNumeric(poison, row);
        else if (label.Contains("physical", StringComparison.OrdinalIgnoreCase) || label.Contains("ballistic", StringComparison.OrdinalIgnoreCase))
            ballistic = FoldNumeric(ballistic, row);
    }

    private static double FoldNumeric(double current, OmodPropertyEntry row)
    {
        double value;
        if (row.Kind is OmodValueType.Int or OmodValueType.FormInt && row.IntValue is { } iv)
        {
            value = iv;
            if (row.FunctionType == 1) return current;
        }
        else if (row.Kind is OmodValueType.Float or OmodValueType.FormFloat && row.FloatValue is { } fv && float.IsFinite(fv))
        {
            value = fv;
            if (row.FunctionType == 1) return Math.Max(0, current * (1 + value));
        }
        else return current;
        if (row.FunctionType == 0) return Math.Max(0, value);
        if (row.FunctionType == 2) return Math.Max(0, current + value);
        return current;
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
