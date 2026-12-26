#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth.Studio;

[Tool]
public partial class StudioCommandPalette : PopupPanel
{
    private LineEdit? _search;
    private Tree? _list;
    private Label? _emptyHint;
    private Label? _footerHint;
    private Func<IReadOnlyList<StudioCommandEntry>> _commandProvider = static () => [];
    private List<StudioCommandEntry> _filtered = [];

    public StudioCommandPalette()
    {
        Name = "StudioCommandPalette";
        Exclusive = false;
        Borderless = true;
        Size = new Vector2I(StudioTheme.Px(620), StudioTheme.Px(420));
        BuildUi();
    }

    public void SetCommandProvider(Func<IReadOnlyList<StudioCommandEntry>> provider)
    {
        _commandProvider = provider;
    }

    public void Open()
    {
        if (_search == null) return;
        _search.Text = string.Empty;
        RefreshList(string.Empty);
        PopupCentered(new Vector2I(StudioTheme.Px(620), StudioTheme.Px(420)));
        _search.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void BuildUi()
    {
        AddThemeStyleboxOverride("panel", StudioTheme.Padded(StudioTheme.Surface, StudioTheme.BorderStrong, 1, 8, 12, 10));

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        AddChild(root);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        var icon = new TextureRect
        {
            Texture = StudioTheme.Icon("search", "Search"),
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            CustomMinimumSize = new Vector2(StudioTheme.Px(16), StudioTheme.Px(16)),
        };
        header.AddChild(icon);

        _search = StudioTheme.Field("Search commands, workspaces, panels, or tools...");
        _search.TextChanged += RefreshList;
        _search.GuiInput += OnSearchGuiInput;
        header.AddChild(_search);

        header.AddChild(StudioTheme.BadgeTag("ESC", StudioTheme.TextMuted));
        root.AddChild(header);

        root.AddChild(StudioTheme.Divider());

        _list = new Tree
        {
            Columns = 3,
            ColumnTitlesVisible = false,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        _list.SetColumnExpand(0, false);
        _list.SetColumnCustomMinimumWidth(0, StudioTheme.Px(110));
        _list.SetColumnExpand(1, true);
        _list.SetColumnExpand(2, false);
        _list.SetColumnCustomMinimumWidth(2, StudioTheme.Px(84));
        StudioTheme.StyleGrid(_list);
        _list.AddThemeStyleboxOverride("panel", StudioTheme.Fill(StudioTheme.Base, StudioTheme.BorderSoft, 1, 4));
        _list.ItemActivated += ExecuteSelected;
        _list.GuiInput += OnListGuiInput;
        root.AddChild(_list);

        _emptyHint = new Label
        {
            Text = "No matching commands.",
            HorizontalAlignment = HorizontalAlignment.Center,
            Visible = false,
        };
        _emptyHint.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
        _emptyHint.AddThemeFontSizeOverride("font_size", StudioTheme.Px(12));
        root.AddChild(_emptyHint);

        _footerHint = new Label { Text = "↑/↓ navigate   •   Enter execute   •   Esc close" };
        _footerHint.AddThemeColorOverride("font_color", StudioTheme.TextMuted);
        _footerHint.AddThemeFontSizeOverride("font_size", StudioTheme.Px(10));
        root.AddChild(_footerHint);
    }

    private void RefreshList(string query)
    {
        if (_list == null || _emptyHint == null) return;
        _filtered = StudioWorkspacePresets.FilterCommands(_commandProvider(), query);
        _list.Clear();
        var root = _list.CreateItem();

        foreach (var cmd in _filtered)
        {
            var item = _list.CreateItem(root);
            Color catColor = StudioTheme.CategoryAccent(cmd.Category);
            item.SetText(0, StudioTheme.CategoryLabel(cmd.Category));
            item.SetCustomColor(0, catColor);
            item.SetText(1, string.IsNullOrEmpty(cmd.Description) ? cmd.Label : $"{cmd.Label}  —  {cmd.Description}");
            item.SetCustomColor(1, StudioTheme.TextTitle);
            item.SetText(2, cmd.Shortcut);
            item.SetTextAlignment(2, HorizontalAlignment.Right);
            item.SetCustomColor(2, StudioTheme.TextMuted);
        }

        _emptyHint.Visible = _filtered.Count == 0;
        _list.Visible = _filtered.Count > 0;

        if (_filtered.Count > 0)
        {
            var first = root.GetFirstChild();
            if (first != null)
            {
                _list.SetSelected(first, 1);
                _list.ScrollToItem(first);
            }
        }
    }

    private void MoveSelection(int delta)
    {
        if (_list == null || _filtered.Count == 0) return;
        var current = _list.GetSelected();
        var next = current == null
            ? _list.GetRoot()?.GetFirstChild()
            : delta > 0 ? current.GetNext() : current.GetPrev();
        if (next == null) return;
        _list.SetSelected(next, 1);
        _list.ScrollToItem(next);
    }

    private void ExecuteSelected()
    {
        if (_list == null) return;
        var selected = _list.GetSelected();
        if (selected == null) return;
        int index = selected.GetIndex();
        if (index < 0 || index >= _filtered.Count) return;

        var command = _filtered[index];
        Hide();
        command.Execute.Invoke();
    }

    private void OnSearchGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey key || !key.Pressed) return;
        if (key.Keycode == Key.Down)
        {
            MoveSelection(1);
            _search?.AcceptEvent();
        }
        else if (key.Keycode == Key.Up)
        {
            MoveSelection(-1);
            _search?.AcceptEvent();
        }
        else if (key.Keycode is Key.Enter or Key.KpEnter)
        {
            ExecuteSelected();
            _search?.AcceptEvent();
        }
        else if (key.Keycode == Key.Escape)
        {
            Hide();
            _search?.AcceptEvent();
        }
    }

    private void OnListGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey key || !key.Pressed) return;
        if (key.Keycode == Key.Escape)
        {
            Hide();
            _list?.AcceptEvent();
        }
        else if (key.Keycode is Key.Enter or Key.KpEnter)
        {
            ExecuteSelected();
            _list?.AcceptEvent();
        }
    }
}
#endif
