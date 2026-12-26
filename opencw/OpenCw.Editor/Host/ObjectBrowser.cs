#if TOOLS
using System.Runtime.Loader;
using Godot;

namespace OpenCommonwealth.Editor;

public partial class ObjectBrowser : VBoxContainer
{
    private const string NotLoaded = "No data loaded. Use Data... here or the active-plugin button in the editor toolbar.";
    private const string AllPlugins = "All plugins";

    private readonly ObjectBrowserModel _model = new();
    private bool _madeHistory;
    private ItemList _types = null!;
    private OptionButton _plugins = null!;
    private VirtualRecordList _list = null!;
    private Label _status = null!;
    private Godot.Timer _filterDelay = null!;

    private static GodotObject HistoryContext => EditorInterface.Singleton;

    private static EditorRadicleGateway? Gateway => EditorGatewayHost.Gateway;

    private static RecordProxy? Shown => EditorInterface.Singleton.GetInspector().GetEditedObject() as RecordProxy;

    public override void _EnterTree()
    {
        if (Gateway is { } gateway) gateway.Changed += OnGatewayChanged;
    }

    public override void _ExitTree()
    {
        if (Gateway is { } gateway) gateway.Changed -= OnGatewayChanged;
    }

    private void OnGatewayChanged()
    {
        Defer(null);
        Shown?.NotifyPropertyListChanged();
    }

    public override void _Ready()
    {
        Name = "Object Browser";
        SizeFlagsVertical = SizeFlags.ExpandFill;
        if (AssemblyLoadContext.GetLoadContext(typeof(ObjectBrowser).Assembly) is { IsCollectible: true } context)
            context.Unloading += _ => OnUnloading();

        var actions = new HBoxContainer();
        AddChild(actions);
        var data = EditorUx.SecondaryButton("Data...");
        data.Pressed += () => DataDialog.ShowDialog();
        actions.AddChild(data);
        _plugins = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true, TooltipText = "Show only records whose winning version comes from this plugin." };
        _plugins.ItemSelected += _ => Defer(null);
        actions.AddChild(_plugins);
        var save = EditorUx.PrimaryButton("Save");
        save.Pressed += Save;
        actions.AddChild(save);

        var filter = EditorUx.Field("Filter by EditorID or FormID");
        _filterDelay = new Godot.Timer { OneShot = true, WaitTime = 0.25 };
        _filterDelay.Timeout += () => Defer(null);
        AddChild(_filterDelay);
        filter.TextChanged += text =>
        {
            _model.Filter = text.Trim();
            _filterDelay.Start();
        };
        AddChild(filter);

        var split = new HSplitContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SplitOffsets = [EditorUx.Px(90)] };
        AddChild(split);
        _types = new ItemList { CustomMinimumSize = new Vector2(EditorUx.Px(70), 0) };
        foreach (var type in EditorRadicleGateway.RecordTypes()) _types.AddItem(type);
        _types.ItemSelected += index =>
        {
            _model.Signature = _types.GetItemText((int)index);
            // The reload is deferred; until then the list must not draw the old type's row count with the new type's cells.
            _list.SetRows(_model.Columns, _model.Count, _model.Cell);
            Defer(null);
        };
        split.AddChild(_types);
        _list = new VirtualRecordList();
        _list.RowSelected += Inspect;
        split.AddChild(_list);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill, Text = NotLoaded };
        AddChild(_status);
        SelectType(ObjectBrowserModel.GlobalSignature);
        Defer(null);
    }

    private void SelectType(string signature)
    {
        for (var i = 0; i < _types.ItemCount; i++)
            if (_types.GetItemText(i) == signature)
            {
                _types.Select(i);
                _types.EnsureCurrentIsVisible();
            }
    }

    public override void _ShortcutInput(InputEvent input)
    {
        var redo = input.IsActionPressed("ui_redo", exactMatch: true);
        if (!redo && !input.IsActionPressed("ui_undo", exactMatch: true)) return;
        // Only while the browser has focus; elsewhere Ctrl+Z belongs to the scene being edited.
        if (GetViewport().GuiGetFocusOwner() is not { } focus || !IsAncestorOf(focus)) return;
        if (Gateway is { IsSaving: true } saving)
        {
            // The editor's history would move while the gateway refuses, so the two would drift apart.
            Defer(SavingText(saving));
            GetViewport().SetInputAsHandled();
            return;
        }
        var manager = EditorInterface.Singleton.GetEditorUndoRedo();
        var history = manager.GetHistoryUndoRedo(manager.GetObjectHistoryId(HistoryContext));
        if (redo) history.Redo();
        else history.Undo();
        GetViewport().SetInputAsHandled();
    }

    public void UndoEdit() => Step(gateway => gateway.Undo());

    public void RedoEdit() => Step(gateway => gateway.Redo());

    private void Inspect(int row)
    {
        Radicle.Interop.FormKey key;
        string? title = null;
        if (_model.GlobalAt(row) is { } global) key = global.Key;
        else if (_model.RecordAt(row) is { } record) (key, title) = (record.Key, $"{_model.Signature} {record.EditorId}".TrimEnd());
        else return;
        if (Shown?.Key == key) return;
        EditorInterface.Singleton.InspectObject(new RecordProxy(this, key, title));
    }

    public string? WhyNotEditable(GlobalRow row) => _model.Globals.WhyNotEditable(row);

    public async void Commit(GlobalRow row, string text)
    {
        if (WhyNotEditable(row) is { } refusal)
        {
            Defer(refusal);
            Shown?.NotifyPropertyListChanged();
            return;
        }
        if (!GlobalsEditorModel.TryParse(row.Type, text, out var value, out var error))
        {
            Defer(error);
            Shown?.NotifyPropertyListChanged();
            return;
        }
        if (value == row.Value) return;
        if (Gateway?.ActivePlugin is { } active && !row.Plugin.Equals(active, StringComparison.OrdinalIgnoreCase))
        {
            _status.Text = $"Copying {row.EditorId} from {row.Plugin} into {active}. The first edit of a global from another plugin can take several seconds; the editor waits until Radicle is done.";
            Input.SetDefaultCursorShape(Input.CursorShape.Busy);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        Run(() =>
        {
            Gateway!.SetGlobal(row.Key, value);
            AddHistory($"Set {row.EditorId} to {value}");
        });
        Input.SetDefaultCursorShape(Input.CursorShape.Arrow);
    }

    public void CommitField(Radicle.Interop.FormKey key, string label, RecordField field, string text)
    {
        var refusal = Gateway?.ActivePlugin is null ? "Pick or create an active plugin first." : field.WhyReadOnly ?? field.Refusal(text);
        if (refusal is not null)
        {
            Defer(refusal);
            Shown?.NotifyPropertyListChanged();
            return;
        }
        if (text == field.Text) return;
        Run(() =>
        {
            Gateway!.SetField(key, field.Path, text);
            AddHistory($"Set {label} to {text}");
        });
    }

    private void AddHistory(string name)
    {
        var history = EditorInterface.Singleton.GetEditorUndoRedo();
        history.CreateAction(name, UndoRedo.MergeMode.Disable, HistoryContext, markUnsaved: false);
        history.AddDoMethod(this, nameof(RedoEdit));
        history.AddUndoMethod(this, nameof(UndoEdit));
        history.CommitAction(false);
        _madeHistory = true;
    }

    private async void Save()
    {
        if (Gateway is not { } gateway) return;
        var name = gateway.ActivePlugin;
        try
        {
            var warnings = await EditorGatewayHost.Save();
            Defer(warnings == 0 ? $"Saved {name}." : $"Saved {name}; Radicle reported {warnings} warning(s).");
        }
        catch (Exception ex)
        {
            GD.PushError($"Garden Engine Tools: {ex.Message}");
            Defer(ex.Message);
        }
    }

    private void Step(Action<EditorRadicleGateway> step)
    {
        if (Gateway is not { } gateway)
        {
            GD.PushWarning("Garden Engine Tools: this global edit can't be undone or redone, because C# was rebuilt since.");
            return;
        }
        // The History dock moves the editor's history without the shortcut guard; a refused step would split the two histories.
        if (gateway.IsSaving) EditorGatewayHost.WaitForSave();
        Run(() => step(gateway));
    }

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Defer(ex.Message);
            Shown?.NotifyPropertyListChanged();
        }
    }

    private void Defer(string? message) => Callable.From(() => Refresh(message)).CallDeferred();

    private void Refresh(string? message)
    {
        if (!IsInsideTree()) return;
        if (Gateway is not { IsLoading: false } gateway)
        {
            if (message != null) _status.Text = message;
            return;
        }
        if (!gateway.IsLoaded)
        {
            _model.Clear();
            Show(message ?? NotLoaded);
            return;
        }
        SyncPlugins(gateway);
        try
        {
            _model.Load(gateway);
        }
        catch (Exception ex)
        {
            _model.Clear();
            message ??= ex.Message;
        }
        Show(message ?? (gateway.IsSaving ? SavingText(gateway) : _model.Status(gateway.IsDirty)));
    }

    private void Show(string status)
    {
        _list.SetRows(_model.Columns, _model.Count, _model.Cell);
        _status.Text = status;
    }

    private void SyncPlugins(EditorRadicleGateway gateway)
    {
        var plugins = gateway.LoadedPlugins();
        var current = _plugins.Selected > 0 ? _plugins.GetItemText(_plugins.Selected) : null;
        if (_plugins.ItemCount != plugins.Count + 1 || (plugins.Count > 0 && _plugins.GetItemText(plugins.Count) != plugins[^1]))
        {
            _plugins.Clear();
            _plugins.AddItem(AllPlugins);
            foreach (var plugin in plugins) _plugins.AddItem(plugin);
            _plugins.Select(0);
            for (var i = 1; i < _plugins.ItemCount; i++)
                if (_plugins.GetItemText(i) == current) _plugins.Select(i);
        }
        _model.Plugin = _plugins.Selected > 0 ? _plugins.GetItemText(_plugins.Selected) : null;
    }

    private static string SavingText(EditorRadicleGateway gateway) =>
        $"Saving {gateway.ActivePlugin}: Radicle is checking it against the load order, which can take half a minute. Edits wait until it is done.";

    private void OnUnloading()
    {
        var inspector = EditorInterface.Singleton.GetInspector();
        if (Shown is not null) inspector.Edit(null);
        if (!_madeHistory) return;
        var history = EditorInterface.Singleton.GetEditorUndoRedo();
        history.ClearHistory(history.GetObjectHistoryId(HistoryContext));
    }
}
#endif
