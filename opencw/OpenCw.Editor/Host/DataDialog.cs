#if TOOLS
using Godot;

namespace OpenCommonwealth.Editor;

public partial class DataDialog : AcceptDialog, ISerializationListener
{
    private static DataDialog? _instance;
    private static Vector2 WrapWidth => new(EditorUx.Px(680), 0);
    private LineEdit _dataFolder = null!;
    private LineEdit _mo2 = null!;
    private LineEdit _profile = null!;
    private OptionButton _plugins = null!;
    private LineEdit _newName = null!;
    private Button _create = null!;
    private Label _status = null!;
    private ItemList _problems = null!;

    public static void ShowDialog(bool focusNewPlugin = false)
    {
        if (_instance == null || !IsInstanceValid(_instance))
        {
            _instance = new DataDialog();
            EditorInterface.Singleton.GetBaseControl().AddChild(_instance);
        }
        _instance.PopupCentered(new Vector2I(EditorUx.Px(720), EditorUx.Px(480)));
        if (focusNewPlugin) _instance._newName.GrabFocus();
    }

    public override void _EnterTree() => Subscribe();

    public override void _ExitTree()
    {
        if (EditorGatewayHost.Gateway is { } gateway) gateway.Changed -= OnChanged;
    }

    public override void _Ready()
    {
        Title = "Data";
        OkButtonText = "Load";
        DialogHideOnOk = false;
        AddCancelButton("Close");
        Confirmed += Load;
        AboutToPopup += () => ShowState(null);

        var column = new VBoxContainer();
        AddChild(column);
        var (dataFolder, mo2, profile) = EditorGatewayHost.RememberedSource();
        _dataFolder = Field(Row(column, "Fallout 4 Data folder"), "Used when no MO2 instance is set", dataFolder);
        _mo2 = Field(Row(column, "MO2 instance folder"), "Optional", mo2);
        _profile = Field(Row(column, "MO2 profile"), "Empty: the instance's selected profile", profile);
        column.AddChild(new HSeparator());

        _plugins = new OptionButton
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TooltipText = "Edits are saved to the active plugin. Master files (.esm) and .esp files with the master flag can't be the active plugin.",
        };
        _plugins.ItemSelected += index => Pick(_plugins.GetItemMetadata((int)index).AsString());
        Row(column, "Active plugin").AddChild(_plugins);
        column.AddChild(new Label { Text = EditorGatewayHost.ReloadHint, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = WrapWidth, Modulate = new Color(1, 1, 1, 0.7f) });
        var newRow = Row(column, "New plugin");
        _newName = Field(newRow, "MyMod.esp or MyMod.esl", "");
        _newName.TextSubmitted += _ => Create();
        _create = new Button { Text = "Create" };
        _create.Pressed += Create;
        newRow.AddChild(_create);

        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = WrapWidth };
        column.AddChild(_status);
        column.AddChild(new Label { Text = "Load-order problems" });
        _problems = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, EditorUx.Px(120)) };
        column.AddChild(_problems);
    }

    public void OnBeforeSerialize()
    {
    }

    public void OnAfterDeserialize()
    {
        Subscribe();
        Defer(null);
    }

    private void Subscribe()
    {
        if (EditorGatewayHost.Gateway is { } gateway) gateway.Changed += OnChanged;
    }

    private void OnChanged() => Defer(null);

    private void Fail(string message)
    {
        EditorGatewayHost.ShowError(message);
        Defer(message);
    }

    private void Defer(string? message) => Callable.From(() => ShowState(message)).CallDeferred();

    private async void Load()
    {
        try
        {
            await EditorGatewayHost.Load(_dataFolder.Text.Trim(), _mo2.Text.Trim(), _profile.Text.Trim());
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private async void Pick(string name)
    {
        if (name.Equals(EditorGatewayHost.Gateway?.ActivePlugin, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            await EditorGatewayHost.UseActivePlugin(name);
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private async void Create()
    {
        try
        {
            await EditorGatewayHost.CreatePlugin(_newName.Text.Trim());
            _newName.Text = "";
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void ShowState(string? message)
    {
        if (!IsInstanceValid(this)) return;
        var gateway = EditorGatewayHost.Gateway;
        var idle = gateway is { IsLoaded: true, IsLoading: false, IsSaving: false };
        _status.Text = message ?? gateway?.Summary(EditorGatewayHost.Problems.Count) ?? "";
        GetOkButton().Disabled = gateway is null or { IsLoading: true } or { IsSaving: true };
        _create.Disabled = !idle;
        _plugins.Disabled = !idle;
        _plugins.Clear();
        foreach (var (name, unlisted) in EditorGatewayHost.PluginChoices())
        {
            _plugins.AddItem(unlisted ? $"{name} (not in the load order)" : name);
            _plugins.SetItemMetadata(_plugins.ItemCount - 1, name);
        }
        _plugins.Selected = -1;
        for (var i = 0; i < _plugins.ItemCount; i++)
            if (_plugins.GetItemMetadata(i).AsString().Equals(gateway?.ActivePlugin, StringComparison.OrdinalIgnoreCase)) _plugins.Selected = i;
        _problems.Clear();
        foreach (var problem in EditorGatewayHost.Problems) _problems.AddItem(problem);
        if (_problems.ItemCount == 0) _problems.AddItem("None");
    }

    private static HBoxContainer Row(Container column, string label)
    {
        var row = new HBoxContainer();
        row.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(EditorUx.Px(170), 0) });
        column.AddChild(row);
        return row;
    }

    private static LineEdit Field(HBoxContainer row, string placeholder, string text)
    {
        var field = new LineEdit { PlaceholderText = placeholder, Text = text, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        row.AddChild(field);
        return field;
    }
}
#endif
