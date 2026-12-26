using System;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Trade;

public static class CrimeReactions
{
    public static Action<CrimeEvent>? Witnessed { get; set; }

    public static Action<CrimeEvent>? Overlooked { get; set; }

    public const string TrespassWarningLine = "TITG";
    public const string ForgivenTheftLine = "STFN";

    public static string Line(CrimeKind kind) => kind switch
    {
        CrimeKind.Theft => "STEA",
        CrimeKind.Pickpocket => "PICC",
        CrimeKind.Trespass => "TRES",
        CrimeKind.Murder => "MURD",
        _ => "ASSA",
    };

    public static bool IsLine(string code) =>
        code is TrespassWarningLine or ForgivenTheftLine or CrimeYield.AcceptYieldSubtype
        || Enum.GetValues<CrimeKind>().Any(kind => Line(kind) == code);

    public static void Raise(CrimeEvent? crime)
    {
        if (crime is { Witnessed: true }) Witnessed?.Invoke(crime);
        else if (crime is not null) Overlooked?.Invoke(crime);
    }
}
