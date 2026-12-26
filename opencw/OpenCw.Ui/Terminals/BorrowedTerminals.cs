using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Terminals;

public static class BorrowedTerminals
{
    private const string Links = "XLKR";

    public static IReadOnlyList<string> Of(IRecordReader records, string refKey, Func<string, string?> baseOf, Func<string, bool> enabled)
    {
        var linking = (records.ReferencedBy(refKey) ?? [])
            .Where(hit => hit.Subrecord == Links)
            .Select(hit => hit.Record)
            .Where(other => records.FormLinks(other, Links).Contains(refKey, StringComparer.OrdinalIgnoreCase));
        var terminals = new List<string>();
        foreach (var other in records.FormLinks(refKey, Links).Concat(linking))
        {
            if (!records.IsPlaced(other) || baseOf(other) is not { } baseKey || !enabled(other)
                || records.Signature(baseKey) is not { } signature || signature is not ("ACTI" or "CONT" or "DOOR" or "FURN" or "NPC_")) continue;
            if (RecordRows.Link(records, baseKey, signature + "\\NativeTerminal") is { } terminal && !terminals.Contains(terminal, StringComparer.OrdinalIgnoreCase))
                terminals.Add(terminal);
        }
        return terminals;
    }
}
