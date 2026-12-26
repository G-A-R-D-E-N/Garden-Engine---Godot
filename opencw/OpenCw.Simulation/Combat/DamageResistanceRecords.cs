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
    public const string ResistanceTypePath = "ARMO\\ResistanceType";
    public const string ResistanceAmountPath = "ARMO\\ResistanceAmount";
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
        total = AddDamageTypeValues(reader, total, armorKey);
        if (modKeys is null) return total;
        var ordered = ObjectModMath.SortByPriority(modKeys, modKey => ReadOmodPriority(reader, modKey));
        var rows = new List<OmodPropertyEntry>();
        foreach (var modKey in ordered)
        {
            if (string.IsNullOrWhiteSpace(modKey) || reader.Signature(modKey) != "OMOD") continue;
            if (reader.OmodProperties(modKey) is { Count: > 0 } modRows && ModTargets(reader, modKey, ObjectModMath.ArmorFormType))
                rows.AddRange(modRows);
        }
        return rows.Count > 0 ? WithModRows(reader, total, rows) : total;
    }

    public static byte ReadOmodPriority(IRecordReader reader, string modKey) =>
        byte.TryParse(reader.Scalar(modKey, "OMOD\\Priority"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)
            ? priority
            : (byte)0;

    private static DamageResistanceProfile AddDamageTypeValues(IRecordReader reader, DamageResistanceProfile profile, string armorKey)
    {
        if (reader.List(armorKey, ResistanceTypePath) is not { } types || reader.List(armorKey, ResistanceAmountPath) is not { } amounts) return profile;
        for (var i = 0; i < Math.Min(types.Count, amounts.Count); i++)
        {
            if (RecordRows.Format(types[i]) is { } dmgt && Number(amounts[i], out var amount))
                profile = Adjusted(profile, WeaponDamageChannels.TypeOf(reader, dmgt), current => current + amount);
        }
        return profile;
    }

    private static DamageResistanceProfile ApplyMod(IRecordReader reader, DamageResistanceProfile current, string modKey)
    {
        if (string.IsNullOrWhiteSpace(modKey) || reader.Signature(modKey) != "OMOD") return current;
        return reader.OmodProperties(modKey) is { Count: > 0 } rows && ModTargets(reader, modKey, ObjectModMath.ArmorFormType)
            ? WithModRows(reader, current, rows)
            : current;
    }

    // The game skips a mod's rows only when its target form type is set and differs from the item's.
    public static bool ModTargets(IRecordReader reader, string modKey, string? formType) =>
        formType is null || ObjectModMath.Targets(reader.Scalar(modKey, "OMOD\\FormType"), formType);

    public static DamageResistanceProfile WithModRows(
        IRecordReader reader, DamageResistanceProfile profile, IReadOnlyList<OmodPropertyEntry> rows, int rank = 1)
    {
        var baseProfile = profile;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Property == ArmorRatingProperty)
                profile = profile with { Ballistic = ObjectModMath.ApplyNumeric(profile.Ballistic, baseProfile.Ballistic, row, rank) };
            else if (row.Property == ArmorDamageTypeValuesProperty && row.Value1Form is { } dmgt)
                profile = ApplyDamageTypeRow(reader, profile, baseProfile, dmgt.ToString(), row, rank);
        }
        return profile;
    }

    private static DamageResistanceProfile ApplyDamageTypeRow(
        IRecordReader reader, DamageResistanceProfile profile, DamageResistanceProfile baseProfile,
        string dmgtKey, OmodPropertyEntry row, int rank)
    {
        if (WeaponDamageChannels.TypeOf(reader, dmgtKey) is not { } type) return profile;
        return Adjusted(profile, type, current => ObjectModMath.ApplyNumeric(current, baseProfile.ResistanceOf(type), row, rank));
    }

    private static DamageResistanceProfile Adjusted(DamageResistanceProfile profile, DamageType? type, Func<double, double> change) =>
        type switch
        {
            DamageType.Ballistic => profile with { Ballistic = change(profile.Ballistic) },
            DamageType.Energy => profile with { Energy = change(profile.Energy) },
            DamageType.Radiation => profile with { Radiation = change(profile.Radiation) },
            DamageType.Poison => profile with { Poison = change(profile.Poison) },
            DamageType.Fire => profile with { Fire = change(profile.Fire) },
            DamageType.Frost => profile with { Frost = change(profile.Frost) },
            DamageType.Electric => profile with { Electric = change(profile.Electric) },
            _ => profile,
        };

    private static double FoldNumeric(double current, double baseValue, OmodPropertyEntry row, int rank = 1) =>
        ObjectModMath.ApplyNumeric(current, baseValue, row, rank);

    public static DamageResistanceProfile OfArmors(IRecordReader reader, IEnumerable<string>? armorKeys)
    {
        var total = DamageResistanceProfile.Zero;
        if (armorKeys is null) return total;
        foreach (var key in armorKeys) total = total.Plus(OfArmor(reader, key));
        return total;
    }

    public static DamageMitigationSettings Settings(IRecordReader reader) => Settings(reader, null);

    public static DamageMitigationSettings Settings(IRecordReader reader, ICollection<string>? missing)
    {
        TrySettings(reader, missing, out var settings);
        return settings;
    }

    public static bool TrySettings(IRecordReader reader, ICollection<string>? missing, out DamageMitigationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var failures = reader.FailureCount;
        var threw = false;
        settings = DamageMitigationSettings.Read(editorId =>
        {
            try { return (float?)GmstSettings.FloatValue(reader, editorId) is { } value && float.IsFinite(value) ? value : null; }
            catch (Exception) { threw = true; return null; }
        }, missing);
        return !threw && reader.FailureCount == failures;
    }

    private static double First(IRecordReader reader, string id, params string[] paths)
    {
        foreach (var path in paths)
        {
            if (!reader.HasFieldPath("ARMO", path)) continue;
            if (Number(reader.Scalar(id, path), out var value)) return value;
        }
        return 0;
    }

    private static bool Number(string? text, out double value)
    {
        value = 0;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && value >= 0;
    }
}
}
