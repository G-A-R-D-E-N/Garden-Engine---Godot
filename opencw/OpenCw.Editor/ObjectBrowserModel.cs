using System.Globalization;

namespace OpenCommonwealth.Editor;

public sealed class ObjectBrowserModel
{
    public const string GlobalSignature = "GLOB";
    public const int Limit = 200_000;
    public const int ValueColumn = 3;

    private static readonly string[] GlobalColumns = ["EditorID", "FormID", "Type", "Value", "Plugin"];
    private static readonly string[] RecordColumns = ["EditorID", "FormID", "Plugin", "Overridden by"];

    private IReadOnlyList<GlobalRow> _globals = [];
    private IReadOnlyList<BrowserRow> _records = [];
    private bool _truncated;

    public string Signature { get; set; } = GlobalSignature;

    public string? Plugin { get; set; }

    public string Filter { get => Globals.Filter; set => Globals.Filter = value; }

    public GlobalsEditorModel Globals { get; } = new();

    public bool IsGlobals => Signature == GlobalSignature;

    public IReadOnlyList<string> Columns => IsGlobals ? GlobalColumns : RecordColumns;

    public int Count => IsGlobals ? _globals.Count : _records.Count;

    public void Clear()
    {
        Globals.SetRows([]);
        _globals = [];
        _records = [];
        _truncated = false;
    }

    public void Load(EditorRadicleGateway gateway)
    {
        Globals.ActivePlugin = gateway.ActivePlugin;
        Globals.LoadOrderCount = gateway.LoadOrderCount;
        Globals.ActivePluginIsAppended = gateway.ActivePluginIsAppended;
        Globals.Saving = gateway.IsSaving;
        if (IsGlobals)
        {
            Globals.SetRows(Plugin is null ? gateway.Globals() : gateway.Globals().Where(r => r.Plugin.Equals(Plugin, StringComparison.OrdinalIgnoreCase)).ToList());
            _globals = Globals.Visible();
            _records = [];
            _truncated = false;
            return;
        }
        var page = gateway.Browse(Signature, Filter, Plugin, Limit);
        var rows = page.Rows.ToList();
        rows.Sort(static (a, b) =>
        {
            var cmp = StringComparer.OrdinalIgnoreCase.Compare(a.EditorId, b.EditorId);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Key.ToString(), b.Key.ToString());
        });
        _records = rows;
        _globals = [];
        _truncated = page.Truncated;
    }

    public GlobalRow? GlobalAt(int row) => IsGlobals && row >= 0 && row < _globals.Count ? _globals[row] : null;

    public BrowserRow? RecordAt(int row) => !IsGlobals && row >= 0 && row < _records.Count ? _records[row] : null;

    public string Cell(int row, int column)
    {
        if (IsGlobals)
        {
            var g = _globals[row];
            return column switch { 0 => g.EditorId, 1 => g.Key.ToString(), 2 => g.Type.ToString(), 3 => g.Value, _ => g.Plugin };
        }
        var r = _records[row];
        return column switch { 0 => r.EditorId, 1 => r.Key.ToString(), 2 => r.Plugin, _ => string.Join(", ", r.OverriddenBy) };
    }

    public string Status(bool dirty)
    {
        if (IsGlobals) return Globals.Status(dirty);
        var shown = string.Format(CultureInfo.InvariantCulture, "{0:N0} {1} records", _records.Count, Signature);
        if (_truncated) return $"{shown} shown; Radicle stopped after {Limit:N0} versions. Type in the filter to narrow the list.";
        return Globals.ActivePlugin is null ? shown + ". No active plugin." : $"{shown}. Editing {Globals.ActivePlugin}{(dirty ? " (unsaved changes)" : "")}.";
    }
}
