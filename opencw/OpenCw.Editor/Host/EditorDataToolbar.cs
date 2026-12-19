#if TOOLS
using Godot;

namespace OpenCommonwealth.Editor;

public partial class EditorDataToolbar : MenuButton, ISerializationListener
{
    private const int NewPluginId = 100000;
    private const int DataId = 100001;
    private readonly List<string> _choices = new();

    public override void _EnterTree() => Subscribe();

    public override void _ExitTree()
    {
        if (EditorGatewayHost.Gateway is { } gateway) gateway.Changed -= QueueRefresh;
    }

    public override void _Ready()
    {
        Flat = true;
        ClipText = true;
        TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        CustomMinimumSize = new Vector2(EditorUx.Px(170), 0);
        AboutToPopup += BuildMenu;
        GetPopup().IdPressed += OnMenu;
        Refresh();
    }

    public void OnBeforeSerialize()
    {
    }

    public void OnAfterDeserialize()
    {
        Subscribe();
        QueueRefresh();
    }

    private void Subscribe()
    {
        if (EditorGatewayHost.Gateway is { } gateway) gateway.Changed += QueueRefresh;
    }

    private void QueueRefresh() => Callable.From(Refresh).CallDeferred();

    private void Refresh()
    {
        if (!IsInstanceValid(this)) return;
        var gateway = EditorGatewayHost.Gateway;
        Text = gateway switch
        {
            null => "",
            { IsLoading: true } => "Loading...",
            { IsLoaded: false } => "No data",
            { ActivePlugin: null } => "No plugin",
            { IsSaving: true } => gateway.ActivePlugin + " (saving...)",
            _ => gateway.ActivePlugin + (gateway.IsDirty ? " (*)" : ""),
        };
        var lines = new List<string> { "Active plugin: " + (gateway?.ActivePlugin ?? "none"), gateway?.Summary(EditorGatewayHost.Problems.Count) ?? "" };
        lines.AddRange(EditorGatewayHost.Problems);
        lines.Add("Click to switch the active plugin, create one or load data.");
        lines.Add(EditorGatewayHost.ReloadHint);
        TooltipText = string.Join("\n", lines);
    }

    private void BuildMenu()
    {
        var popup = GetPopup();
        popup.Clear();
        _choices.Clear();
        var active = EditorGatewayHost.Gateway?.ActivePlugin;
        foreach (var (name, unlisted) in EditorGatewayHost.PluginChoices())
        {
            popup.AddRadioCheckItem(unlisted ? $"{name} (not in the load order)" : name, _choices.Count);
            popup.SetItemChecked(popup.ItemCount - 1, name.Equals(active, StringComparison.OrdinalIgnoreCase));
            _choices.Add(name);
        }
        if (_choices.Count > 0) popup.AddSeparator();
        popup.AddItem("New plugin...", NewPluginId);
        popup.SetItemDisabled(popup.ItemCount - 1, EditorGatewayHost.Gateway is not { IsLoaded: true, IsLoading: false, IsSaving: false });
        popup.AddItem("Data...", DataId);
    }

    private async void OnMenu(long id)
    {
        if (id == NewPluginId || id == DataId)
        {
            DataDialog.ShowDialog(focusNewPlugin: id == NewPluginId);
            return;
        }
        if (id < 0 || id >= _choices.Count) return;
        var name = _choices[(int)id];
        if (name.Equals(EditorGatewayHost.Gateway?.ActivePlugin, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            await EditorGatewayHost.UseActivePlugin(name);
        }
        catch (Exception ex)
        {
            EditorGatewayHost.ShowError(ex.Message);
        }
    }
}
#endif
