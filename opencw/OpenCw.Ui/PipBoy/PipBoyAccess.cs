using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public static class PipBoyAccess
{
    public const string OverrideArg = "--pipboy";

    public static readonly string ItemId = RecordKey.Format("Fallout4.esm", 0x21B3B);

    public static bool CanOpen(Func<string, int> countOf, bool overridden) => overridden || countOf(ItemId) > 0;

    public static bool Overridden(IEnumerable<string> userArgs) => userArgs.Contains(OverrideArg, StringComparer.OrdinalIgnoreCase);
}
