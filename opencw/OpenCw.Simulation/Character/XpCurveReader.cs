using System;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Character;

internal static class XpCurveReader
{
    internal static XpCurve Read(IRecordReader reader, out bool invalidDeclared)
    {
        invalidDeclared = false;
        try
        {
            return ReadCore(reader, out invalidDeclared);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            invalidDeclared = true;
            return XpCurve.Default;
        }
    }

    private static XpCurve ReadCore(IRecordReader reader, out bool invalidDeclared)
    {
        invalidDeclared = false;
        var baseValue = GmstSettings.Int(reader, XpCurve.BaseSetting);
        var bumpValue = GmstSettings.Int(reader, XpCurve.BumpSetting);
        var exponent = GmstSettings.Float(reader, XpCurve.ExponentSetting, float.NaN);
        var reminder = GmstSettings.Int(reader, XpCurve.ReminderSetting);
        var validReminder = reminder is > 0 ? reminder.Value / 1000.0 : XpCurve.Default.ReminderSeconds;
        if (baseValue is null && bumpValue is null && float.IsNaN(exponent))
            return XpCurve.Default with { ReminderSeconds = validReminder };
        if (baseValue is not > 0 || bumpValue is not >= 0)
        {
            invalidDeclared = true;
            return XpCurve.Default with { ReminderSeconds = validReminder };
        }
        var validExponent = float.IsFinite(exponent) && exponent > 0 ? exponent : XpCurve.Default.Exponent;
        return new XpCurve(baseValue.Value, bumpValue.Value, validExponent, validReminder);
    }
}
