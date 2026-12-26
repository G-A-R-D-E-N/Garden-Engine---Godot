using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Workshop;

public static class CompanionDismissFlow
{
    public const string PickerHeader = "Dismiss Companion";
    public const string PromptTemplate = "Send companion to {name}?";

    public static IReadOnlyList<DestinationEntry> BuildEntries(IReadOnlyList<SettlementInfo> settlements)
    {
        if (settlements is null || settlements.Count == 0) return [];
        return settlements
            .Where(s => !string.IsNullOrWhiteSpace(s.Id))
            .Select(s => new DestinationEntry(s.Id, string.IsNullOrWhiteSpace(s.Name) ? s.Id : s.Name))
            .ToArray();
    }

    public static DestinationPickerController? TryCreatePicker(
        IReadOnlyList<SettlementInfo> settlements,
        string? defaultHomeId,
        Func<string, ActionResult> commit,
        Func<bool>? isValid = null)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var entries = BuildEntries(settlements);
        if (entries.Count == 0) return null;
        var highlighted = !string.IsNullOrWhiteSpace(defaultHomeId) && entries.Any(e => e.Id == defaultHomeId)
            ? defaultHomeId
            : entries[0].Id;
        return DestinationPickerController.TryCreate(
            PickerHeader,
            PromptTemplate,
            entries,
            highlighted,
            isValid ?? (() => true),
            commit);
    }

    public static string? FallbackHomeId(IReadOnlyList<SettlementInfo> settlements, string? defaultHomeId)
    {
        if (!string.IsNullOrWhiteSpace(defaultHomeId)) return defaultHomeId;
        return settlements is { Count: > 0 } ? settlements[0].Id : null;
    }
}
