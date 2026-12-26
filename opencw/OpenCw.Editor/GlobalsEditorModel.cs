using System.Globalization;
using Radicle.Interop;

namespace OpenCommonwealth.Editor;

public enum GlobalType { Unknown, Short, Long, Float, Boolean }

public sealed record GlobalRow(FormKey Key, string EditorId, GlobalType Type, string Value, string Plugin);

public sealed class GlobalsEditorModel
{
    private IReadOnlyList<GlobalRow> _rows = Array.Empty<GlobalRow>();

    public string Filter { get; set; } = "";

    public string? ActivePlugin { get; set; }

    public int LoadOrderCount { get; set; }

    public bool ActivePluginIsAppended { get; set; }

    public bool Saving { get; set; }

    public void SetRows(IReadOnlyList<GlobalRow> rows) => _rows = rows;

    public IReadOnlyList<GlobalRow> Visible()
    {
        var result = new List<GlobalRow>();
        for (var i = 0; i < _rows.Count; i++)
            if (Matches(_rows[i])) result.Add(_rows[i]);
        result.Sort(static (a, b) =>
        {
            var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.EditorId, b.EditorId);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Key.ToString(), b.Key.ToString());
        });
        return result;
    }

    private int CountVisible()
    {
        var count = 0;
        for (var i = 0; i < _rows.Count; i++)
            if (Matches(_rows[i])) count++;
        return count;
    }

    public string? WhyNotEditable(GlobalRow row) =>
        ActivePlugin is null ? "Pick or create an active plugin first."
        : Saving ? $"{ActivePlugin} is saving. Wait until the save is done."
        : row.Type == GlobalType.Unknown ? $"{row.EditorId} has no valid type, so its value can't be checked."
        : null;

    public string Status(bool dirty)
    {
        var appended = ActivePlugin is not null && ActivePluginIsAppended;
        var shown = string.Format(CultureInfo.InvariantCulture, "{0:N0} of {1:N0} globals shown from {2} plugins.", CountVisible(), _rows.Count, LoadOrderCount + (appended ? 1 : 0));
        if (ActivePlugin is null) return shown + " No active plugin.";
        var unsaved = dirty ? " (unsaved changes)" : "";
        return appended
            ? $"{shown} Editing {ActivePlugin}{unsaved}, added after the {LoadOrderCount} plugins of the load order."
            : $"{shown} Editing {ActivePlugin}{unsaved}.";
    }

    public static bool TryParse(GlobalType type, string text, out string value, out string? error)
    {
        text = text.Trim();
        var invariant = CultureInfo.InvariantCulture;
        value = type switch
        {
            GlobalType.Short when short.TryParse(text, NumberStyles.Integer, invariant, out var s) => s.ToString(invariant),
            GlobalType.Long when int.TryParse(text, NumberStyles.Integer, invariant, out var l) => l.ToString(invariant),
            GlobalType.Float when float.TryParse(text, NumberStyles.Float, invariant, out var f) && float.IsFinite(f) => f.ToString(invariant),
            GlobalType.Boolean when text is "0" or "1" => text,
            GlobalType.Boolean when bool.TryParse(text, out var b) => b ? "1" : "0",
            _ => "",
        };
        error = value.Length > 0 ? null : type switch
        {
            GlobalType.Short => "A Short global takes a whole number from -32768 to 32767.",
            GlobalType.Long => "A Long global takes a whole number from -2147483648 to 2147483647.",
            GlobalType.Float => "A Float global takes a finite number, such as 1.5.",
            GlobalType.Boolean => "A Boolean global takes 0, 1, true or false.",
            _ => "This global has no valid type, so its value can't be checked.",
        };
        return error is null;
    }

    private bool Matches(GlobalRow row) =>
        Filter.Length == 0
        || row.EditorId.Contains(Filter, StringComparison.OrdinalIgnoreCase)
        || row.Key.ToString().Contains(Filter, StringComparison.OrdinalIgnoreCase);
}
