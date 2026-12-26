using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.UI.MainMenu;

public partial class LoadGameMenu : MenuView
{
    private sealed record RowEntry(PanelContainer Card, Button Hit);

    private readonly GameUI _ui;
    private readonly ISaveSource _source;
    private readonly SaveSlotListView _view;
    private readonly List<RowEntry> _rows = new();
    private Font? _uiFont;
    private Font? _boldFont;
    private HBoxContainer _tabsBox = null!;
    private HBoxContainer _sortBox = null!;
    private LineEdit _searchEdit = null!;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _rowsBox = null!;
    private Label _summaryLabel = null!;
    private TextureRect _previewRect = null!;
    private Label _previewFallback = null!;
    private Label _detailTitle = null!;
    private Label _detailMeta = null!;
    private Label _detailTime = null!;
    private Label _detailKind = null!;
    private Button _loadBtn = null!;
    private Button _favBtn = null!;
    private Button _deleteBtn = null!;
    private string _loadedThumbPath = string.Empty;
    private bool _syncingSearch;
    private bool _asking;

    public LoadGameMenu(GameUI ui, ISaveSource source, IFavouriteStore? favourites = null)
    {
        _ui = ui;
        _source = source;
        _view = new SaveSlotListView(new SaveSlotListModel(source, favourites));
        Name = "LoadGameMenu";
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        ProcessMode = ProcessModeEnum.Always;

        _view.Changed += Sync;
        _view.Accepted += OnAccepted;
        _view.DeleteRequested += OnDeleteRequested;
    }

    public string MenuId { get; set; } = "load_game";

    public override string Id => MenuId;

    public override bool IsModal => false;

    public override bool RouteMouseToGui => true;

    public override bool HintsInArt => true;

    public override void SyncArtHints()
    {
    }

    public override IReadOnlyList<MenuHint> Hints => _view.Hints;

    public event Action<SaveSlotInfo>? SaveChosen;

    public SaveSlotListView View => _view;

    private Label? _brandLabel;
    private readonly List<(Button Button, bool Emphasized, bool Danger)> _actionButtons = new();

    public override void _EnterTree() => GardenMenuTheme.ThemeChanged += OnThemeChanged;

    public override void _Ready()
    {
        _boldFont = SwfStageView.FontFor("$MAIN_Font_Bold", true);
        _uiFont = SwfStageView.FontFor("$MAIN_Font", true) ?? _boldFont;
        BuildLayout();
        Sync();
    }

    public override void _ExitTree()
    {
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        _view.Changed -= Sync;
        _view.Accepted -= OnAccepted;
        _view.DeleteRequested -= OnDeleteRequested;
    }

    private void OnThemeChanged()
    {
        if (!IsInstanceValid(this)) return;
        _brandLabel?.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        _detailKind?.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        if (_searchEdit is not null && IsInstanceValid(_searchEdit))
            GardenMenuTheme.StyleTextInput(_searchEdit);
        foreach (var (btn, emphasized, danger) in _actionButtons)
        {
            if (IsInstanceValid(btn))
                GardenMenuTheme.StyleActionButton(btn, emphasized: emphasized, danger: danger);
        }
        Sync();
    }

    public override void _Input(InputEvent @event)
    {
        if (_asking || !IsVisibleInTree() || (_searchEdit is not null && _searchEdit.HasFocus()))
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false } key
            && (key.Keycode == Key.Delete || key.PhysicalKeycode == Key.Delete))
        {
            if (_view.Handle(MenuInputAction.Compare))
                GetViewport().SetInputAsHandled();
        }
    }

    public override void OnOpened()
    {
        _view.Reload();
        Sync();
    }

    public override void OnUncovered() => Sync();

    public override bool HandleAction(MenuInputAction action)
    {
        if (_asking) return true;
        if (action == MenuInputAction.Back && !_view.IsSearching && string.IsNullOrEmpty(_view.SearchText))
        {
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            return false;
        }
        return _view.Handle(action);
    }

    private void BuildLayout()
    {
        var root = GardenMenuTheme.BuildOverlayRoot(this);

        var topBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        topBar.AddThemeConstantOverride("separation", 16);
        root.AddChild(topBar);

        var headingStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        headingStack.AddThemeConstantOverride("separation", 4);
        topBar.AddChild(headingStack);

        _brandLabel = MakeLabel("GARDEN ENGINE", 12, GardenMenuTheme.Accent);
        var brand = _brandLabel;
        headingStack.AddChild(brand);

        var title = MakeLabel("LOAD GAME", 32, GardenMenuTheme.Ivory, bold: true);
        headingStack.AddChild(title);

        _searchEdit = new LineEdit
        {
            PlaceholderText = "Search saves...",
            ClearButtonEnabled = true,
            CustomMinimumSize = new Vector2(280f, 38f),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        if (_uiFont is not null)
            _searchEdit.AddThemeFontOverride("font", _uiFont);
        _searchEdit.AddThemeFontSizeOverride("font_size", 15);
        GardenMenuTheme.StyleTextInput(_searchEdit);
        _searchEdit.TextChanged += text =>
        {
            if (!_syncingSearch) _view.SetSearch(text);
        };
        _searchEdit.FocusEntered += () => _view.BeginSearch();
        _searchEdit.FocusExited += () => _view.EndSearch(false);
        topBar.AddChild(_searchEdit);

        var filterBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        filterBar.AddThemeConstantOverride("separation", 16);
        root.AddChild(filterBar);

        _tabsBox = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        _tabsBox.AddThemeConstantOverride("separation", 6);
        filterBar.AddChild(_tabsBox);

        _sortBox = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _sortBox.AddThemeConstantOverride("separation", 6);
        filterBar.AddChild(_sortBox);

        root.AddChild(new ColorRect
        {
            Color = GardenMenuTheme.HairlineStrong,
            CustomMinimumSize = new Vector2(0f, 1f),
            MouseFilter = MouseFilterEnum.Ignore,
        });

        var split = new HBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        split.AddThemeConstantOverride("separation", 24);
        root.AddChild(split);

        BuildListPanel(split);
        BuildDetailPanel(split);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 12);
        root.AddChild(footer);

        var hintLabel = MakeLabel("ENTER  LOAD     F  FAVOURITE     DEL  DELETE     ESC  BACK", 12, GardenMenuTheme.Stone);
        hintLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footer.AddChild(hintLabel);

        var backBtn = MakeActionButton("BACK", () =>
        {
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            _ui.CloseMenu();
        });
        footer.AddChild(backBtn);
    }

    private void BuildListPanel(HBoxContainer split)
    {
        var listPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.45f,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        listPanel.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            GardenMenuTheme.SurfaceBase,
            GardenMenuTheme.Hairline,
            borderSize: 1,
            topAccentWidth: 2,
            marginH: 18,
            marginV: 16,
            radius: 3));
        split.AddChild(listPanel);

        var listStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        listStack.AddThemeConstantOverride("separation", 10);
        listPanel.AddChild(listStack);

        _scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        listStack.AddChild(_scroll);

        _rowsBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _rowsBox.AddThemeConstantOverride("separation", 6);
        _scroll.AddChild(_rowsBox);

        _summaryLabel = MakeLabel(string.Empty, 13, GardenMenuTheme.Stone);
        listStack.AddChild(_summaryLabel);
    }

    private void BuildDetailPanel(HBoxContainer split)
    {
        var detailPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        detailPanel.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            GardenMenuTheme.SurfaceElevated,
            GardenMenuTheme.HairlineStrong,
            borderSize: 1,
            topAccentWidth: 3,
            marginH: 24,
            marginV: 22,
            radius: 3));
        split.AddChild(detailPanel);

        var detailStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        detailStack.AddThemeConstantOverride("separation", 14);
        detailPanel.AddChild(detailStack);

        var previewFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0f, 220f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        previewFrame.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            new Color(0.04f, 0.045f, 0.055f, 1f),
            GardenMenuTheme.Hairline,
            borderSize: 1,
            marginH: 4,
            marginV: 4,
            radius: 2));
        detailStack.AddChild(previewFrame);

        _previewRect = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            Visible = false,
        };
        previewFrame.AddChild(_previewRect);

        _previewFallback = MakeLabel("NO SCREENSHOT", 14, GardenMenuTheme.DisabledStone);
        _previewFallback.HorizontalAlignment = HorizontalAlignment.Center;
        _previewFallback.VerticalAlignment = VerticalAlignment.Center;
        _previewFallback.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _previewFallback.SizeFlagsVertical = SizeFlags.ExpandFill;
        previewFrame.AddChild(_previewFallback);

        _detailTitle = MakeLabel("NO SAVE SELECTED", 22, GardenMenuTheme.Ivory, bold: true);
        _detailTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailStack.AddChild(_detailTitle);

        _detailKind = MakeLabel(string.Empty, 12, GardenMenuTheme.Brass);
        detailStack.AddChild(_detailKind);

        _detailMeta = MakeLabel(string.Empty, 15, GardenMenuTheme.Stone);
        _detailMeta.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailStack.AddChild(_detailMeta);

        _detailTime = MakeLabel(string.Empty, 14, GardenMenuTheme.Stone);
        detailStack.AddChild(_detailTime);

        detailStack.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 10);
        detailStack.AddChild(actionRow);

        _loadBtn = MakeActionButton("LOAD", () => _view.Handle(MenuInputAction.Accept), emphasized: true);
        _loadBtn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actionRow.AddChild(_loadBtn);

        _favBtn = MakeActionButton("FAVOURITE", () => _view.Handle(MenuInputAction.Favourite));
        actionRow.AddChild(_favBtn);

        _deleteBtn = MakeActionButton("DELETE", () => _view.Handle(MenuInputAction.Compare), danger: true);
        actionRow.AddChild(_deleteBtn);
    }

    private void Sync()
    {
        if (!IsInsideTree() || _rowsBox is null)
            return;

        _syncingSearch = true;
        if (_searchEdit.Text != _view.SearchText)
        {
            _searchEdit.Text = _view.SearchText;
            _searchEdit.CaretColumn = _view.SearchText.Length;
        }
        _syncingSearch = false;

        RebuildStrip(_tabsBox, _view.Tabs, _view.TabIndex, idx =>
        {
            MenuSounds.Play(this, MainMenuArt.FocusSound);
            _view.SelectTab(idx);
        });
        var sortLabels = _view.SortNames
            .Select((n, idx) => idx == _view.SortIndex ? $"{n.ToUpperInvariant()} {(_view.SortDescending ? "DESC" : "ASC")}" : n.ToUpperInvariant())
            .ToList();
        RebuildStrip(_sortBox, sortLabels, _view.SortIndex, idx =>
        {
            MenuSounds.Play(this, MainMenuArt.FocusSound);
            _view.SortBy(idx);
        });

        SyncRows();
        SyncDetail();
        _summaryLabel.Text = _view.Summary;
        RaiseHintsChanged();
    }

    private void RebuildStrip(HBoxContainer box, IReadOnlyList<string> labels, int activeIndex, Action<int> onPick)
    {
        foreach (Node child in box.GetChildren())
        {
            box.RemoveChild(child);
            child.QueueFree();
        }
        for (int i = 0; i < labels.Count; i++)
        {
            int captured = i;
            bool active = i == activeIndex;
            var btn = MakeActionButton(labels[i].ToUpperInvariant(), () => onPick(captured), emphasized: active);
            btn.CustomMinimumSize = new Vector2(0f, 32f);
            box.AddChild(btn);
        }
    }

    private void SyncRows()
    {
        foreach (Node child in _rowsBox.GetChildren())
        {
            _rowsBox.RemoveChild(child);
            child.QueueFree();
        }
        _rows.Clear();

        var slots = _view.Slots;
        if (slots.Count == 0)
        {
            var empty = MakeLabel("No matching saved games found.", 16, GardenMenuTheme.Stone);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            _rowsBox.AddChild(empty);
            return;
        }

        for (int i = 0; i < slots.Count; i++)
        {
            int idx = i;
            var slot = slots[i];
            bool selected = i == _view.SelectedIndex;
            bool fav = _view.RowIsFavourite(i);
            string badge = slot.Kind switch
            {
                SaveKind.Quick => "QUICKSAVE",
                SaveKind.Auto => "AUTOSAVE",
                _ => "MANUAL",
            };

            var card = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakeRowStyle(
                selected ? GardenMenuTheme.SurfaceRowSelected : GardenMenuTheme.SurfaceRow,
                selected ? GardenMenuTheme.Brass : GardenMenuTheme.Hairline,
                leftAccent: selected ? 4 : 0,
                bottomBorder: 1,
                marginH: 14,
                marginV: 10));

            var hbox = new HBoxContainer();
            hbox.AddThemeConstantOverride("separation", 12);
            card.AddChild(hbox);

            var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
            left.AddThemeConstantOverride("separation", 3);
            hbox.AddChild(left);

            var slotTitle = FormatSlotTitle(slot);
            var nameText = fav ? $"*  {slotTitle}" : slotTitle;
            left.AddChild(MakeLabel(nameText, 16, selected ? Colors.White : GardenMenuTheme.Ivory, bold: selected));
            var charName = SaveSlotText.CharacterName(slot);
            var rowMeta = string.IsNullOrEmpty(charName)
                ? SaveSlotText.Summary(slot)
                : $"{charName}  |  {SaveSlotText.Summary(slot)}";
            left.AddChild(MakeLabel(rowMeta, 13, GardenMenuTheme.Stone));

            var right = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            right.AddThemeConstantOverride("separation", 3);
            hbox.AddChild(right);

            var kindLbl = MakeLabel(badge, 11, selected ? GardenMenuTheme.Brass : GardenMenuTheme.Stone);
            kindLbl.HorizontalAlignment = HorizontalAlignment.Right;
            right.AddChild(kindLbl);

            var timeLbl = MakeLabel(SaveSlotText.Timestamp(slot.Timestamp), 12, GardenMenuTheme.Stone);
            timeLbl.HorizontalAlignment = HorizontalAlignment.Right;
            right.AddChild(timeLbl);

            var hit = new Button
            {
                Flat = true,
                FocusMode = FocusModeEnum.None,
                MouseFilter = MouseFilterEnum.Pass,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
            };
            hit.Pressed += () =>
            {
                if (_view.SelectedIndex == idx)
                    _view.Activate(idx);
                else
                {
                    MenuSounds.Play(this, MainMenuArt.FocusSound);
                    _view.Select(idx);
                }
            };
            card.GuiInput += ev =>
            {
                if (ev is InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left })
                    _view.Activate(idx);
            };
            var layer = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            layer.AddChild(card);
            layer.AddChild(hit);
            _rowsBox.AddChild(layer);
            _rows.Add(new RowEntry(card, hit));
        }

        if (_view.SelectedIndex >= 0 && _view.SelectedIndex < _rows.Count)
            _scroll.EnsureControlVisible(_rows[_view.SelectedIndex].Card);
    }

    private void SyncDetail()
    {
        var slot = _view.Selected;
        bool has = slot is not null;
        _loadBtn.Disabled = !has;
        _favBtn.Disabled = !has;
        _deleteBtn.Disabled = !has;
        GardenMenuTheme.ApplyButtonColors(_loadBtn, !has, emphasized: true);
        GardenMenuTheme.ApplyButtonColors(_favBtn, !has);
        GardenMenuTheme.ApplyButtonColors(_deleteBtn, !has);

        if (slot is null)
        {
            _detailTitle.Text = "NO SAVE SELECTED";
            _detailKind.Text = string.Empty;
            _detailMeta.Text = "Select a saved game from the list on the left to inspect or load it.";
            _detailTime.Text = string.Empty;
            UpdatePreview(string.Empty);
            return;
        }

        _detailTitle.Text = FormatSlotTitle(slot);
        var detailCharacter = SaveSlotText.CharacterName(slot);
        _detailKind.Text = string.IsNullOrEmpty(detailCharacter)
            ? slot.Kind.ToString().ToUpperInvariant()
            : $"{slot.Kind.ToString().ToUpperInvariant()}  |  {detailCharacter.ToUpperInvariant()}";
        _detailMeta.Text = SaveSlotText.Summary(slot);
        _detailTime.Text = $"Saved {SaveSlotText.Timestamp(slot.Timestamp)}";
        _favBtn.Text = _view.RowIsFavourite(_view.SelectedIndex) ? "UNFAVOURITE" : "FAVOURITE";
        UpdatePreview(slot.ThumbnailPath);
    }

    private void UpdatePreview(string thumbnailPath)
    {
        if (string.Equals(_loadedThumbPath, thumbnailPath, StringComparison.Ordinal))
            return;
        _loadedThumbPath = thumbnailPath;

        Texture2D? tex = null;
        if (!string.IsNullOrWhiteSpace(thumbnailPath))
        {
            try
            {
                string abs = ProjectSettings.GlobalizePath(thumbnailPath);
                if (File.Exists(abs))
                {
                    using var img = Image.LoadFromFile(abs);
                    if (img is not null && !img.IsEmpty())
                        tex = ImageTexture.CreateFromImage(img);
                }
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[SaveMenu] thumbnail load failed for {thumbnailPath}: {ex.Message}");
                tex = null;
            }
        }

        _previewRect.Texture = tex;
        _previewRect.Visible = tex is not null;
        _previewFallback.Visible = tex is null;
    }

    private Label MakeLabel(string text, int size, Color color, bool bold = false)
    {
        var lbl = new Label
        {
            Text = text,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        var font = bold ? (_boldFont ?? _uiFont) : _uiFont;
        if (font is not null)
            lbl.AddThemeFontOverride("font", font);
        lbl.AddThemeFontSizeOverride("font_size", size);
        lbl.AddThemeColorOverride("font_color", color);
        return lbl;
    }

    private Button MakeActionButton(string text, Action onPressed, bool emphasized = false, bool danger = false)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0f, 38f),
        };
        if (_uiFont is not null)
            btn.AddThemeFontOverride("font", _uiFont);
        btn.AddThemeFontSizeOverride("font_size", 14);
        GardenMenuTheme.StyleActionButton(btn, emphasized: emphasized, danger: danger);
        _actionButtons.RemoveAll(entry => !IsInstanceValid(entry.Button));
        _actionButtons.Add((btn, emphasized, danger));
        btn.Pressed += onPressed;
        return btn;
    }

    private static string FormatSlotTitle(SaveSlotInfo slot)
    {
        var badges = SaveSlotText.Badges(slot);
        return badges.Length > 0 ? $"{slot.Name} {badges}" : slot.Name;
    }

    private void OnAccepted(SaveSlotInfo slot)
    {
        if (_asking) return;
        _asking = true;
        var queued = _ui.OpenConfirmation(
            "LOAD GAME",
            $"Load \"{slot.Name}\"? Any unsaved progress will be lost.",
            "LOAD",
            "CANCEL",
            confirmed =>
            {
                _asking = false;
                if (confirmed && IsInstanceValid(this))
                    SaveChosen?.Invoke(slot);
            });
        if (!queued)
            _asking = false;
    }

    private void OnDeleteRequested(SaveSlotInfo slot)
    {
        if (_asking) return;
        _asking = true;
        var queued = _ui.OpenConfirmation(
            "DELETE SAVE",
            $"Delete \"{slot.Name}\"? This action cannot be undone.",
            "DELETE",
            "CANCEL",
            confirmed =>
            {
                _asking = false;
                if (confirmed)
                    _view.ConfirmDelete();
                else
                    _view.CancelDelete();
            });
        if (!queued)
        {
            _asking = false;
            _view.CancelDelete();
        }
    }
}
