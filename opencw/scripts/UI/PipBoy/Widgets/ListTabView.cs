using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public abstract partial class ListTabView : PipBoyTabView
{
    private PipBoyStrip _tabs = null!;
    private PipBoyStrip _sort = null!;
    private ListRowsView _rows = null!;
    private Label _status = null!;
    private VBoxContainer _detail = null!;
    private VBoxContainer _compare = null!;
    private IListMenuView? _view;
    private Control _left = null!;
    private bool _artShell;
    private bool _listArt;
    private bool _artDetail;
    private Control _panel = null!;
    private readonly Dictionary<Control, MouseFilterEnum> _quiet = new();

    protected ListTabView()
    {
        BuildTabList();
    }

    public override IReadOnlyList<MenuHint> Hints => _view?.Hints ?? base.Hints;

    public IListMenuView? Listing => _view;

    public void SetArt(bool shell, bool listArt, bool detailArt)
    {
        _artShell = shell;
        _listArt = listArt;
        _artDetail = detailArt;
        _status.Visible = !(shell && (listArt || detailArt));
        _tabs.Visible = !shell && (_view?.Tabs.Count ?? 0) > 1;
        foreach (var (node, filter) in _quiet)
            if (IsInstanceValid(node) && !listArt)
                node.MouseFilter = filter;
        if (!listArt)
            _quiet.Clear();
        _left.Modulate = listArt ? new Color(1f, 1f, 1f, 0f) : Colors.White;
        _left.SizeFlagsHorizontal = !listArt && detailArt ? SizeFlags.ShrinkBegin : SizeFlags.ExpandFill;
        _left.SizeFlagsStretchRatio = listArt ? 1.2f : 1.6f;
        _left.CustomMinimumSize = !listArt && detailArt ? new Vector2(235f, 0f) : Vector2.Zero;
        _panel.Visible = !detailArt || KeepDetail;
        DetailExtras.Visible = !detailArt || KeepDetail;
        _sort.Visible = (_view?.SortNames.Count ?? 0) > 0 && !listArt;
        _panel.SelfModulate = listArt ? new Color(1f, 1f, 1f, 0f) : Colors.White;
        if (listArt)
            Quiet();
    }

    protected bool ArtDetail => _artDetail;

    protected ListRowsView Rows => _rows;

    protected IListMenuView? View => _view;

    protected VBoxContainer DetailBody => _detail;

    public override bool HandleAction(MenuInputAction action) => _view?.Handle(action) ?? false;

    public override void OnShown()
    {
        _rows.SyncRows();
        Sync();
    }

    public override void Refresh()
    {
        RefreshModel();
        _rows.SyncRows();
        Sync();
    }

    public override void _EnterTree()
    {
        if (_view is null)
            return;
        _view.Changed -= Sync;
        _view.Changed += Sync;
        Sync();
    }

    public override void _ExitTree()
    {
        if (_view is not null)
            _view.Changed -= Sync;
    }

    protected void Bind(IListMenuView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (_view is not null)
            _view.Changed -= Sync;
        _view = view;
        _view.Changed += Sync;
        _rows.Model = view;
        _rows.SyncRows();
        Sync();
    }

    protected abstract void FillDetail(VBoxContainer box);

    protected virtual bool KeepDetail => false;

    protected virtual void RefreshModel()
    {
    }

    protected virtual void OnSynced()
    {
    }

    protected void Sync()
    {
        var view = _view;
        if (view is null || !IsInstanceValid(this))
            return;
        _tabs.Visible = !_artShell && view.Tabs.Count > 1;
        _tabs.Sync(view.Tabs, view.TabIndex, index => _view?.SelectTab(index));
        var sortLabels = view.SortNames
            .Select((name, index) => index == view.SortIndex ? name + (view.SortDescending ? " v" : " ^") : name)
            .ToList();
        _sort.Visible = sortLabels.Count > 0 && !_listArt;
        _panel.Visible = !_artDetail || KeepDetail;
        _sort.Sync(sortLabels, view.SortIndex, index => _view?.SortBy(index));
        _status.Text = view.Summary;
        SyncCompare(view);
        PipBoyStyle.Clear(_detail);
        FillDetail(_detail);
        _rows.QueueRedraw();
        if (_listArt)
            Quiet();
        OnSynced();
        RaiseHintsChanged();
    }

    private void BuildTabList()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        FocusMode = FocusModeEnum.None;
        var root = new HBoxContainer { Name = "Root", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(root);
        root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 8);
        root.AddThemeConstantOverride("separation", 12);

        var left = new VBoxContainer
        {
            Name = "List",
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.6,
        };
        left.AddThemeConstantOverride("separation", 4);
        root.AddChild(left);
        _left = left;
        _tabs = new PipBoyStrip { Name = "SubTabs" };
        _sort = new PipBoyStrip { Name = "SortHeader", Visible = false };
        _rows = new ListRowsView { Name = "Rows" };
        _status = PipBoyStyle.Line(string.Empty, PipBoyStyle.Muted, 14);
        _status.Name = "Status";
        left.AddChild(_tabs);
        left.AddChild(_sort);
        left.AddChild(_rows);
        left.AddChild(_status);

        var panel = new Panel
        {
            Name = "DetailPanel",
            MouseFilter = MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(300, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        panel.AddThemeStyleboxOverride("panel", PipBoyStyle.Flat(PipBoyStyle.PanelFill, PipBoyStyle.PanelBorder));
        root.AddChild(panel);
        _panel = panel;
        var body = new VBoxContainer { Name = "DetailBody", MouseFilter = MouseFilterEnum.Ignore };
        body.AddThemeConstantOverride("separation", 6);
        panel.AddChild(body);
        body.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 12);
        _detail = new VBoxContainer { Name = "Detail", MouseFilter = MouseFilterEnum.Ignore };
        _compare = new VBoxContainer { Name = "Compare", MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        body.AddChild(_detail);
        body.AddChild(_compare);
        DetailExtras = body;
    }

    protected Control DetailExtras { get; private set; } = null!;

    private void Quiet()
    {
        foreach (var gone in _quiet.Keys.Where(key => !IsInstanceValid(key)).ToList())
            _quiet.Remove(gone);
        Quiet(_left);
    }

    private void Quiet(Control node)
    {
        _quiet.TryAdd(node, node.MouseFilter);
        node.MouseFilter = MouseFilterEnum.Ignore;
        foreach (var child in node.GetChildren())
            if (child is Control control)
                Quiet(control);
    }

    private void SyncCompare(IListMenuView view)
    {
        PipBoyStyle.Clear(_compare);
        _compare.Visible = view.IsComparing;
        if (!view.IsComparing)
            return;
        _compare.AddChild(PipBoyStyle.Line(view.CompareHeading, PipBoyStyle.Accent, 15, true));
        foreach (var row in view.CompareRows)
        {
            var color = row.RightIsBetter ? PipBoyStyle.Good : row.RightIsWorse ? PipBoyStyle.Bad : PipBoyStyle.Muted;
            _compare.AddChild(PipBoyStyle.Line(
                FormattableString.Invariant($"{row.Name}: {row.Left:0.##}  >  {row.Right:0.##}   ({row.Delta:+0.##;-0.##;0})"), color));
        }
    }
}
