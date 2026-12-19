using System;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public static class OverEncumbrance
{
    public const string NoticeSetting = "sOverEncumbered";

    public static string? Notice(IRecordReader records) =>
        GmstSettings.Text(records, NoticeSetting) is { Length: > 0 } text ? text : null;

    public static bool Overloaded(double? weight, double? capacity) =>
        weight is { } carried && capacity is { } limit && limit >= 0 && carried > limit;

    public static bool BlocksRunning(double? weight, double? capacity, Func<IBarterPerkSource?> perks) =>
        Overloaded(weight, capacity)
        && PlayerPerkValues.Apply(perks(), PlayerPerkValues.RunWhileOverEncumbered, 0) < 1;
}
