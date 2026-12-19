using Godot;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public partial class PipBoyMenu : MenuView
{
    private readonly PipBoyModel _model;
    private readonly Dictionary<PipBoyTab, PipBoyTabView> _tabs = new();
    private readonly Dictionary<PipBoyTab, Button> _buttons = new();
    private readonly Control _content;
    private readonly PipBoySearchOverlay _search;
    private readonly Label _footer;
    private readonly Panel _background;
    private readonly VBoxContainer _column;
    private Func<InputEvent, bool>? _artPointer;
    private Func<bool>? _artLive;
    private Func<Vector2?>? _artStage;
    private PipBoyScreenProjection? _projection;
    private bool? _onScreen;
    private PipBoyTabView? _shown;
    private bool _searching;
    private bool _finishing;

    public PipBoyMenu(PipBoyModel model)
    {
        _model = model;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;

        var background = _background = new Panel { Name = "Background", MouseFilter = MouseFilterEnum.Ignore };
        background.AddThemeStyleboxOverride("panel", PipBoyStyle.Screen());
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 24);

        var column = _column = new VBoxContainer { Name = "Column", MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 6);
        AddChild(column);
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 36);

        var header = new HBoxContainer { Name = "Header", MouseFilter = MouseFilterEnum.Ignore };
        column.AddChild(header);
        foreach (var tab in Enum.GetValues<PipBoyTab>())
        {
            var captured = tab;
            var button = new Button
            {
                Text = PipBoyTabNames.Label(tab),
                Flat = true,
                Visible = false,
                FocusMode = FocusModeEnum.None,
                MouseFilter = MouseFilterEnum.Stop,
            };
            button.AddThemeFontSizeOverride("font_size", 22);
            button.Pressed += () => OnTabButton(captured);
            header.AddChild(button);
            _buttons[tab] = button;
        }
        header.AddChild(new Control { Name = "Spacer", SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        header.AddChild(MakeButton("Search", OpenSearch));
        header.AddChild(MakeButton("Close", RequestClose));

        _content = new Control
        {
            Name = "Content",
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        column.AddChild(_content);

        _footer = PipBoyStyle.Line(string.Empty, PipBoyStyle.Muted, 16);
        _footer.Name = "Footer";
        column.AddChild(_footer);

        _search = new PipBoySearchOverlay { Name = "Search" };
        AddChild(_search);
        _search.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _search.QueryChanged += OnQuery;
        _search.Submitted += JumpToSelected;
        _search.Cancelled += CloseSearch;
        _search.Chosen += JumpTo;
    }

    public PipBoyMenu()
        : this(new PipBoyModel())
    {
    }

    public PipBoyTab? StartTab { get; set; }

    public PipBoyModel Model => _model;

    public IPipBoyStatusSource? Status { get; set; }

    public Action<PipBoyMenu>? ArtAttach { get; set; }

    public Func<MeshInstance3D?>? ScreenMesh { get; set; }

    internal Control Content => _content;

    internal IReadOnlyDictionary<PipBoyTab, PipBoyTabView> Views => _tabs;

    public override void _Ready()
    {
        ArtAttach?.Invoke(this);
        RaiseHintsChanged();
    }

    public override void _GuiInput(InputEvent input)
    {
        var pointer = _searching ? null : _artPointer;
        var handled = _projection is null
            ? pointer?.Invoke(input) == true
            : input is InputEventMouse mouse && _projection.ForwardMouse(mouse, pointer);
        if (handled)
            AcceptEvent();
    }

    public override void _Input(InputEvent input)
    {
        if (_projection?.Forward(input) == true)
            GetViewport().SetInputAsHandled();
    }

    public override void _ExitTree()
    {
        _projection?.Release();
        base._ExitTree();
    }

    internal void UseArt(Func<InputEvent, bool> pointer, Func<bool> live, Func<Vector2?> stage)
    {
        _artPointer = pointer;
        _artLive = live;
        _artStage = stage;
    }

    internal void SetArtChrome(bool on)
    {
        if (on)
            MoveChild(_background, 0);
        _column.Visible = !on;
        var inside = _content.GetParent() == _column;
        if (on == inside)
        {
            (_content.GetParent() as Node)?.RemoveChild(_content);
            if (on)
            {
                var host = _column.GetParent();
                host.AddChild(_content);
                host.MoveChild(_content, _search.GetIndex());
                _content.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
            }
            else
            {
                _column.AddChild(_content);
                _column.MoveChild(_content, 1);
            }
        }
        RaiseHintsChanged();
    }

    public override string Id => "pipboy";

    public override bool CloseOnBack => false;

    public override bool HintsInArt => _artLive?.Invoke() ?? false;

    private PipBoyTabView? ActiveTabView => _tabs.GetValueOrDefault(_model.Tab);

    public override IReadOnlyList<MenuHint> Hints
    {
        get
        {
            if (_searching)
                return [new MenuHint(MenuInputAction.Accept, "Jump"), new MenuHint(MenuInputAction.Back, "Close search")];
            var capturesBack = ActiveTabView?.CapturesBack ?? false;
            var hints = (ActiveTabView?.Hints ?? Array.Empty<MenuHint>())
                .Where(hint => hint.Action is not (MenuInputAction.Search or MenuInputAction.TabPrev or MenuInputAction.TabNext)
                               && (capturesBack || hint.Action != MenuInputAction.Back))
                .ToList();
            if (!capturesBack)
                hints.Add(new MenuHint(MenuInputAction.Back, "Close"));
            hints.Add(new MenuHint(MenuInputAction.Search, "Search all"));
            if (ActiveTabView is { Modal: true })
                return hints;
            var tabs = PipBoyTabPlan.Header(_tabs.Keys);
            if (tabs.Count == 0)
                return hints;
            var index = tabs.ToList().IndexOf(_model.Tab);
            hints.Add(new MenuHint(MenuInputAction.TabPrev, "Previous: " + PipBoyTabNames.Label(tabs[(index + tabs.Count - 1) % tabs.Count])));
            hints.Add(new MenuHint(MenuInputAction.TabNext, "Next: " + PipBoyTabNames.Label(tabs[(index + 1) % tabs.Count])));
            return hints;
        }
    }

    public void AddTab(PipBoyTabView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _tabs[view.Tab] = view;
        view.Visible = view.Tab == _model.Tab;
        _content.AddChild(view);
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        view.HintsChanged += RaiseHintsChanged;
        view.JumpHandler = JumpFromTab;
        if (view.Source is { } source)
            _model.Register(source);
        foreach (var tab in PipBoyTabPlan.Header(_tabs.Keys))
            _buttons[tab].Visible = true;
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (_model.Phase != PipBoyPhase.Open)
            return true;
        if (_searching)
            return _search.HandleAction(action);
        switch (action)
        {
            case MenuInputAction.TabPrev or MenuInputAction.TabNext when ActiveTabView is { Modal: true } modal:
                modal.HandleAction(action);
                return true;
            case MenuInputAction.TabPrev: Cycle(-1); return true;
            case MenuInputAction.TabNext: Cycle(1); return true;
            case MenuInputAction.Search: OpenSearch(); return true;
            case MenuInputAction.Favourite when _model.Tab == PipBoyTab.Inventory:
                return OpenCommonwealth.UI.Bootstrap.UiBootstrap.Instance?.TryOpenAssignCross() == true
                    || (ActiveTabView?.HandleAction(action) ?? false);
            case MenuInputAction.Back:
                if (!(ActiveTabView?.HandleAction(action) ?? false))
                    RequestClose();
                return true;
            default: return ActiveTabView?.HandleAction(action) ?? false;
        }
    }

    public override void OnOpened()
    {
        _finishing = false;
        _reportedPage = null;
        _model.Raised += OnModelEvent;
        _model.Open(StartTab);
        ShowTab();
    }

    public override void OnUncovered() => ActiveTabView?.Refresh();

    public override void OnClosed()
    {
        _model.Raised -= OnModelEvent;
        if (_searching)
            CloseSearch();
        EndProjection();
        _model.Close();
        _model.CompleteTransition();
        base.OnClosed();
    }

    public override void _Process(double delta)
    {
        SyncScreen();
        RefreshFooter();
        ReportPage();
    }

    private void SyncScreen()
    {
        if (ScreenMesh is null)
            return;
        var mesh = ScreenMesh();
        if (_projection is not null && !_projection.Shows(mesh))
            EndProjection();
        if (_projection is null && PipBoyScreenProjection.Visible(mesh))
        {
            _projection = PipBoyScreenProjection.Begin(this, mesh!, ScreenSize());
            GD.Print($"[UI] Pip-Boy screen projected onto {mesh!.GetPath()}.");
        }
        else if (_projection is null && _onScreen != false)
        {
            GD.Print("[UI] Pip-Boy screen shown fullscreen: the worn Pip-Boy screen is not visible.");
        }
        _onScreen = _projection is not null;
        _projection?.Resize(ScreenSize());
    }

    private Vector2I ScreenSize()
    {
        var stage = _artStage?.Invoke();
        var window = GetViewportRect().Size;
        var (width, height) = PipBoyScreen.TextureSize(stage?.X ?? 0, stage?.Y ?? 0, (int)window.X, (int)window.Y, _projection?.TexelAspect ?? 1, _projection?.Inset ?? default);
        return new Vector2I(width, height);
    }

    private void EndProjection()
    {
        _projection?.End();
        _projection = null;
    }

    private string? _reportedPage;

    private void ReportPage()
    {
        if (_model.Phase != PipBoyPhase.Open)
            return;
        var page = _model.Tab switch
        {
            PipBoyTab.Map => TutorialEvents.OnEnterPipBoyMapPage,
            PipBoyTab.Radio => TutorialEvents.OnEnterPipBoyRadioPage,
            PipBoyTab.Inventory => (ActiveTabView as InventoryTab)?.Inventory.Category switch
            {
                "Weapons" => TutorialEvents.OnEnterPipBoyInvWeaponsPage,
                "Apparel" => TutorialEvents.OnEnterPipBoyInvApparelPage,
                "Aid" => TutorialEvents.OnEnterPipBoyInvAidPage,
                _ => null,
            },
            _ => null,
        };
        if (page == _reportedPage)
            return;
        _reportedPage = page;
        if (page is not null)
            PapyrusRuntime.Find(this)?.PlayerSession.Raise(page);
    }

    public void RefreshFooter()
    {
        var text = PipBoyFooter.Text(_model.Tab, Status);
        if (_footer.Text != text)
            _footer.Text = text;
    }

    private static Button MakeButton(string text, Action press)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
        button.Pressed += () => press();
        return button;
    }

    internal void PickTab(PipBoyTab tab) => OnTabButton(tab);

    private void OnTabButton(PipBoyTab tab)
    {
        if (!_searching && _tabs.ContainsKey(tab) && ActiveTabView is not { Modal: true })
            _model.SelectTab(tab);
    }

    private bool JumpFromTab(PipBoyTab tab, string key)
    {
        if (_searching || !_model.JumpTo(new PipBoySearchHit(tab, key, string.Empty, string.Empty)))
            return false;
        ActiveTabView?.Refresh();
        ShowTab();
        return true;
    }

    private void Cycle(int delta)
    {
        for (var i = 0; i < _model.Tabs.Count; i++)
        {
            if (!_model.CycleTab(delta) || _tabs.ContainsKey(_model.Tab))
                return;
        }
    }

    private void OnModelEvent(PipBoyEvent raised)
    {
        switch (raised)
        {
            case PipBoyTabChanged:
                ShowTab();
                break;
            case PipBoyPhaseChanged { Phase: PipBoyPhase.Closed }:
                Finish();
                break;
            case PipBoyPhaseChanged { Phase: PipBoyPhase.Open }:
                RaiseHintsChanged();
                break;
        }
    }

    private void ShowTab()
    {
        if (_shown is not null && _shown != ActiveTabView)
            _shown.OnHidden();
        _shown = ActiveTabView;
        foreach (var (tab, view) in _tabs)
            view.Visible = tab == _model.Tab;
        foreach (var (tab, button) in _buttons)
        {
            if (tab == _model.Tab)
                button.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
            else
                button.RemoveThemeColorOverride("font_color");
        }
        ActiveTabView?.OnShown();
        RefreshFooter();
        RaiseHintsChanged();
    }

    internal void RequestClose()
    {
        if (_model.Phase == PipBoyPhase.Open)
            _model.Close();
    }

    private void Finish()
    {
        if (_finishing)
            return;
        _finishing = true;
        if (GetParent() is MenuHost host)
            host.Stack.Remove(this);
    }

    internal void OpenSearch()
    {
        if (_model.Phase != PipBoyPhase.Open || _searching)
            return;
        _searching = true;
        _search.SetHits(_model.SearchHits);
        _search.Open(_model.SearchQuery);
        RaiseHintsChanged();
    }

    private void CloseSearch()
    {
        if (!_searching)
            return;
        _searching = false;
        _search.Close();
        RaiseHintsChanged();
    }

    private void OnQuery(string text)
    {
        _model.Search(text);
        _search.SetHits(_model.SearchHits);
    }

    private void JumpToSelected()
    {
        if (_search.SelectedIndex < 0)
            CloseSearch();
        else
            JumpTo(_search.SelectedIndex);
    }

    private void JumpTo(int index)
    {
        if (!_model.JumpToHit(index))
            return;
        CloseSearch();
        ActiveTabView?.Refresh();
        ShowTab();
    }
}
