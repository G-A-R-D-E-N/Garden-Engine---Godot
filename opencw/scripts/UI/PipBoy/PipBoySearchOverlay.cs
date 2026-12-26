using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public partial class PipBoySearchOverlay : Control
{
    private delegate void SearchCommand(PipBoySearchOverlay overlay);

    private static readonly IReadOnlyDictionary<MenuInputAction, SearchCommand> Commands =
        new Dictionary<MenuInputAction, SearchCommand>
        {
            [MenuInputAction.Up] = overlay => overlay._view.Handle(MenuInputAction.Up),
            [MenuInputAction.Down] = overlay => overlay._view.Handle(MenuInputAction.Down),
            [MenuInputAction.PageUp] = overlay => overlay._view.Handle(MenuInputAction.PageUp),
            [MenuInputAction.PageDown] = overlay => overlay._view.Handle(MenuInputAction.PageDown),
            [MenuInputAction.Accept] = overlay => overlay.Submitted?.Invoke(),
            [MenuInputAction.Back] = overlay => overlay.Cancelled?.Invoke(),
        };

    private static readonly IReadOnlyDictionary<Key, MenuInputAction> EditRoutes =
        new Dictionary<Key, MenuInputAction>
        {
            [Key.Escape] = MenuInputAction.Back,
            [Key.Up] = MenuInputAction.Up,
            [Key.Down] = MenuInputAction.Down,
            [Key.Pageup] = MenuInputAction.PageUp,
            [Key.Pagedown] = MenuInputAction.PageDown,
        };

    private readonly LineEdit _edit;
    private readonly ListRowsView _rows;
    private readonly Label _summary;
    private readonly PipBoySearchView _view = PipBoySearchView.Create();

    public PipBoySearchOverlay()
    {
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        var center = new CenterContainer { Name = "Center", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new PanelContainer { Name = "Panel", MouseFilter = MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", PipBoyStyle.Flat(PipBoyStyle.PanelFill, PipBoyStyle.PanelBorder));
        center.AddChild(panel);
        var column = new VBoxContainer { Name = "Column", MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 6);
        panel.AddChild(column);
        _edit = new LineEdit
        {
            Name = "Query",
            PlaceholderText = "Search items, quests, notes, markers, stations and stats",
            ClearButtonEnabled = true,
            FocusMode = FocusModeEnum.Click,
            CustomMinimumSize = new Vector2(600, 0),
        };
        _rows = new ListRowsView { Name = "Hits", CustomMinimumSize = new Vector2(600, 280) };
        _summary = PipBoyStyle.Line(string.Empty, PipBoyStyle.Muted, 14);
        column.AddChild(_edit);
        column.AddChild(_rows);
        column.AddChild(_summary);
        _rows.Model = _view;
        _view.Changed += OnViewChanged;
        _view.Chosen += index => Chosen?.Invoke(index);
        _edit.TextChanged += text => QueryChanged?.Invoke(text);
        _edit.TextSubmitted += _ => Submitted?.Invoke();
        _edit.GuiInput += OnEditGuiInput;
    }

    public event Action<string>? QueryChanged;

    public event Action? Submitted;

    public event Action? Cancelled;

    public event Action<int>? Chosen;

    public int SelectedIndex => _view.SelectedIndex;

    public override void _ExitTree()
    {
        if (IsInstanceValid(_edit) && _edit.HasFocus())
            _edit.ReleaseFocus();
    }

    public void Open(string query)
    {
        Visible = true;
        if (IsInstanceValid(_edit))
        {
            _edit.Text = query;
            _edit.CaretColumn = query.Length;
        }
        if (IsInstanceValid(_rows))
            _rows.SyncRows();
        if (IsInstanceValid(_edit))
            _edit.GrabFocus();
    }

    public void Close()
    {
        if (IsInstanceValid(_edit) && _edit.HasFocus())
            _edit.ReleaseFocus();
        Visible = false;
    }

    public void SetHits(IReadOnlyList<PipBoySearchHit> hits) => _view.SetHits(hits);

    public bool HandleAction(MenuInputAction action)
    {
        if (Commands.TryGetValue(action, out var command))
            command(this);
        return true;
    }

    private void OnViewChanged()
    {
        if (IsInstanceValid(_summary))
            _summary.Text = _view.Summary;
        if (IsInstanceValid(_rows))
            _rows.QueueRedraw();
    }

    private void OnEditGuiInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true } key)
            return;
        if (!EditRoutes.TryGetValue(key.Keycode, out var action))
            return;
        HandleAction(action);
        if (IsInstanceValid(_edit))
            _edit.AcceptEvent();
    }
}
