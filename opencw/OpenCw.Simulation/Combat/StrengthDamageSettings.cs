namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed class StrengthDamageSettings
{
    public const string MeleeSetting = "fAVDMeleeDamageMult";
    public const string UnarmedSetting = "fAVDUnarmedDamageMult";

    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);

    public double? MeleeMult { get; init; }

    public double? UnarmedMult { get; init; }

    public Action<string> Warn { get; init; } = GardenLog.Warn;

    public static bool TryRead(IRecordReader reader, out StrengthDamageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var failures = reader.FailureCount;
        var complete = true;
        settings = new StrengthDamageSettings
        {
            MeleeMult = Setting(reader, MeleeSetting, ref complete),
            UnarmedMult = Setting(reader, UnarmedSetting, ref complete),
        };
        return complete && reader.FailureCount == failures;
    }

    private static double? Setting(IRecordReader reader, string editorId, ref bool complete)
    {
        try
        {
            return (float?)GmstSettings.FloatValue(reader, editorId) is { } value && float.IsFinite(value) ? value : null;
        }
        catch (Exception)
        {
            complete = false;
            return null;
        }
    }

    public DerivedStrengthDamage Derive(double? strength, double meleeModifier = 0, double unarmedModifier = 0) =>
        new(Value(MeleeSetting, MeleeMult, strength) is { } melee ? melee + meleeModifier : 0,
            (Value(UnarmedSetting, UnarmedMult, strength) ?? 0) + unarmedModifier);

    private double? Value(string setting, double? mult, double? strength)
    {
        if (mult is { } factor && strength is { } points) return points * factor;
        if (_warned.Add(setting)) Warn($"[Combat] {setting} or Strength is unread; the damage it derives from Strength is not applied.");
        return null;
    }
}
}
