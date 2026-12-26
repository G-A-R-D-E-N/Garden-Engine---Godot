using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public static class PipBoyAccess
{
    public const string OverrideArg = "--pipboy";

    public const string ItemDefaultObject = "PipboyCleanObject_DO";

    public static string? ItemId(IRecordReader? records) =>
        records?.FindEditorId(ItemDefaultObject, "DFOB") is { } dfob ? RecordRows.Link(records, dfob, "DFOB\\Object") : null;

    public static bool CanOpen(IRecordReader? records, Func<string, int> countOf, bool overridden) =>
        overridden || (ItemId(records) is { } item && countOf(item) > 0);

    public static bool Overridden(IEnumerable<string> userArgs) => userArgs.Contains(OverrideArg, StringComparer.OrdinalIgnoreCase);
}
