#if TOOLS
using System.Runtime.Loader;
using Godot;

namespace OpenCommonwealth.Editor;

public sealed class GlobalsEditorTool : IGardenEngineTool
{
    public string Title => "Globals Editor";

    public string Description => "Edit global variables and save them to the active plugin after Radicle has checked it.";

    public string Icon => "tools";

    public string Category => "Scripting";

    public int Order => 50;

    public bool IsAvailable => true;

    public void Run() => GlobalsEditorWindow.ShowWindow();
}

public partial class GlobalsEditorWindow : Window, ISerializationListener
{
    private const string NotLoaded = "No data loaded. Use Data... here or the active-plugin button in the editor toolbar.";

    private static GlobalsEditorWindow? _instance;
    private readonly GlobalsEditorModel _model = new();
    private readonly Dictionary<TreeItem, GlobalRow> _items = new();
    private bool _madeHistory;
    private Tree _tree = null!;
    private Label _status = null!;

    public static void ShowWindow()
    {
        if (Live is null)
        {
            _instance = new GlobalsEditorWindow();
            EditorInterface.Singleton.GetBaseControl().AddChild(_instance);
        }
        _instance!.PopupCentered();
    }

    private static GodotObject HistoryContext => EditorInterface.Singleton;

    private static GlobalsEditorWindow? Live => _instance != null && IsInstanceValid(_instance) ? _instance : null;

    private static EditorRadicleGateway? Gateway => EditorGatewayHost.Gateway;

    public override void _EnterTree()
    {
        if (Gateway is { } gateway) gateway.Changed += OnGatewayChanged;
    }

    public void OnBeforeSerialize()
    {
    }

    public void OnAfterDeserialize()
    {
        if (Gateway is { } gateway) gateway.Changed += OnGatewayChanged;
        Defer(null);
    }

    public override void _ExitTree()
    {
        if (Gateway is { } gateway) gateway.Changed -= OnGatewayChanged;
    }

    private void OnGatewayChanged() => Defer(null);

    public override void _Ready()
    {
        Visible = false;
        Title = "Globals Editor";
        Size = new Vector2I(EditorUx.Px(1000), EditorUx.Px(680));
        CloseRequested += Hide;
        if (AssemblyLoadContext.GetLoadContext(typeof(GlobalsEditorWindow).Assembly) is { IsCollectible: true } context)
            context.Unloading += _ => OnUnloading();

        var column = new VBoxContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(column);

        var actions = new HBoxContainer();
        column.AddChild(actions);
        var data = EditorUx.SecondaryButton("Data...");
        data.Pressed += () => DataDialog.ShowDialog();
        actions.AddChild(data);
        actions.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var save = EditorUx.PrimaryButton("Save");
        save.Pressed += Save;
        actions.AddChild(save);

        var filter = EditorUx.Field("Filter by EditorID or FormID");
        filter.TextChanged += text =>
        {
            _model.Filter = text.Trim();
            Rebuild();
            _status.Text = _model.Status(Gateway?.IsDirty == true);
        };
        column.AddChild(filter);

        _tree = new Tree { Columns = 5, HideRoot = true, ColumnTitlesVisible = true, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        string[] titles = ["EditorID", "FormID", "Type", "Value", "Plugin"];
        for (var i = 0; i < titles.Length; i++) _tree.SetColumnTitle(i, titles[i]);
        EditorUx.StyleGrid(_tree);
        _tree.ItemEdited += OnEdited;
        column.AddChild(_tree);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _status.Text = NotLoaded;
        column.AddChild(_status);
        Defer(null);
    }

    public override void _ShortcutInput(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.S, ShiftPressed: false, AltPressed: false } key && key.IsCommandOrControlPressed())
        {
            Save();
            GetViewport().SetInputAsHandled();
            return;
        }
        var redo = input.IsActionPressed("ui_redo", exactMatch: true);
        if (!redo && !input.IsActionPressed("ui_undo", exactMatch: true)) return;
        var manager = EditorInterface.Singleton.GetEditorUndoRedo();
        var history = manager.GetHistoryUndoRedo(manager.GetObjectHistoryId(HistoryContext));
        if (redo) history.Redo();
        else history.Undo();
        GetViewport().SetInputAsHandled();
    }

    public void UndoEdit() => Step(gateway => gateway.Undo());

    public void RedoEdit() => Step(gateway => gateway.Redo());

    private async void OnEdited()
    {
        var item = _tree.GetEdited();
        if (item is null || !_items.TryGetValue(item, out var row)) return;
        if (!GlobalsEditorModel.TryParse(row.Type, item.GetText(3), out var value, out var error))
        {
            Defer(error);
            return;
        }
        if (value == row.Value)
        {
            Defer(null);
            return;
        }
        if (Gateway?.ActivePlugin is { } active && !row.Plugin.Equals(active, StringComparison.OrdinalIgnoreCase))
        {
            _status.Text = $"Copying {row.EditorId} from {row.Plugin} into {active}. The first edit of a global from another plugin can take several seconds; the editor waits until Radicle is done.";
            Input.SetDefaultCursorShape(Input.CursorShape.Busy);
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        Run(() =>
        {
            Gateway!.SetGlobal(row.Key, value);
            var history = EditorInterface.Singleton.GetEditorUndoRedo();
            history.CreateAction($"Set {row.EditorId} to {value}", UndoRedo.MergeMode.Disable, HistoryContext, markUnsaved: false);
            history.AddDoMethod(this, nameof(RedoEdit));
            history.AddUndoMethod(this, nameof(UndoEdit));
            history.CommitAction(false);
            _madeHistory = true;
        });
        Input.SetDefaultCursorShape(Input.CursorShape.Arrow);
    }

    private void Save()
    {
        if (Gateway is not { } gateway) return;
        try
        {
            var warnings = gateway.Save().Count;
            Defer(warnings == 0 ? $"Saved {gateway.ActivePlugin}." : $"Saved {gateway.ActivePlugin}; Radicle reported {warnings} warning(s).");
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
        }
    }

    private void Defer(string? message) => Callable.From(() => Refresh(message)).CallDeferred();

    private void Refresh(string? message)
    {
        if (Gateway is not { IsLoading: false } gateway)
        {
            if (message != null) _status.Text = message;
            return;
        }
        if (!gateway.IsLoaded)
        {
            _model.SetRows([]);
            Rebuild();
            _status.Text = message ?? NotLoaded;
            return;
        }
        _model.ActivePlugin = gateway.ActivePlugin;
        _model.LoadOrderCount = gateway.LoadOrderCount;
        _model.ActivePluginIsAppended = gateway.ActivePluginIsAppended;
        _model.SetRows(gateway.Globals());
        Rebuild();
        _status.Text = message ?? _model.Status(gateway.IsDirty);
    }

    private void Rebuild()
    {
        _tree.Clear();
        _items.Clear();
        var root = _tree.CreateItem();
        foreach (var row in _model.Visible())
        {
            var item = _tree.CreateItem(root);
            item.SetText(0, row.EditorId);
            item.SetText(1, row.Key.ToString());
            item.SetText(2, row.Type.ToString());
            item.SetText(3, row.Value);
            item.SetText(4, row.Plugin);
            var refusal = _model.WhyNotEditable(row);
            item.SetEditable(3, refusal is null);
            if (refusal != null) item.SetTooltipText(3, refusal);
            _items[item] = row;
        }
    }

    private void OnUnloading()
    {
        if (!_madeHistory) return;
        var history = EditorInterface.Singleton.GetEditorUndoRedo();
        history.ClearHistory(history.GetObjectHistoryId(HistoryContext));
    }
}
#endif
