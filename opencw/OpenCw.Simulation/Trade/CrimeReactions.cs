using System;

namespace OpenCommonwealth.Services.Ui.Trade;

public static class CrimeReactions
{
    public static Action<CrimeEvent>? Witnessed { get; set; }

    public static void Raise(CrimeEvent? crime)
    {
        if (crime is { Witnessed: true }) Witnessed?.Invoke(crime);
    }
}
