namespace OpenCommonwealth.Services.Ui.Dialogs
{
using OpenCommonwealth.Services.Ui.Records;

public static class OwnedBedRule
{
    public const string MessageSetting = "sNoSleepInOwnedBed";

    public static string? Refusal(IRecordReader? reader, string? owner, bool playerAllowed)
    {
        if (string.IsNullOrWhiteSpace(owner) || playerAllowed) return null;
        return (reader is null ? null : GmstSettings.Text(reader, MessageSetting)) ?? string.Empty;
    }
}
}
