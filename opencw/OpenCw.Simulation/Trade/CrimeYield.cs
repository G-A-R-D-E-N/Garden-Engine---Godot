using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.Trade;

public static class CrimeYield
{
    public const string AcceptYieldSubtype = "ACYI";

    public static IReadOnlyList<string> StandingDown(
        IEnumerable<string> fighters, Func<string, IEnumerable<string>> groupOf, Func<string, bool> hostileAnyway) =>
        fighters.Where(fighter => !groupOf(fighter).Append(fighter).Any(hostileAnyway)).ToList();
}
