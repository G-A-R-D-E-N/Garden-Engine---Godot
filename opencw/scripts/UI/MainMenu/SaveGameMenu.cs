using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth.UI.MainMenu;

public partial class SaveGameMenu : MenuView
{
    private readonly GameUI _ui;
    private readonly SaveListController _saves;
    private readonly List<PanelContainer> _cards = new();
    private Font? _uiFont;
    private Font? _boldFont;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _rowsBox = null!;
    private Label _summaryLabel = null!;
    private TextureRect _previewRect = null!;
    private Label _previewFallback = null!;
    private Label _detailTitle = null!;
    private VBoxContainer _detailLinesBox = null!;
    private Label _statusBanner = null!;
    private Button _saveBtn = null!;
    private Button _deleteBtn = null!;
    private string? _loadedThumbPath;
    private bool _asking;

    public SaveGameMenu(GameUI ui, SaveListController saves)
    {
        _ui = ui;
        _saves = saves;
        Name = "SaveGameMenu";
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        ProcessMode = ProcessModeEnum.Always;

        _saves.Rows.Changed += Sync;
    }

    public string MenuId { get; set; } = "save_menu";

    public override string Id => MenuId;

    public override bool IsModal => false;

    public override bool RouteMouseToGui => true;

    public override bool HintsInArt => true;

    public override void SyncArtHints()
    {
    }

    public override IReadOnlyList<MenuHint> Hints => _saves.Hints;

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
        _saves.Rows.Changed -= Sync;
    }

    private void OnThemeChanged()
    {
        if (!IsInstanceValid(this)) return;
        _brandLabel?.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        _previewFallback?.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        foreach (var (btn, emphasized, danger) in _actionButtons)
        {
            if (IsInstanceValid(btn))
                GardenMenuTheme.StyleActionButton(btn, emphasized: emphasized, danger: danger);
        }
        Sync();
    }

    public override void OnOpened() => Sync();

    public override void OnUncovered() => Sync();

    public override void _Input(InputEvent @event)
    {
        if (_asking || !IsVisibleInTree())
            return;
        if (@event is InputEventKey { Pressed: true, Echo: false } key
            && (key.Keycode == Key.Delete || key.PhysicalKeycode == Key.Delete))
        {
            if (_saves.Handle(MenuInputAction.Compare))
                GetViewport().SetInputAsHandled();
        }
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (_asking) return true;
        if (action == MenuInputAction.Back && !_saves.IsConfirming)
        {
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            return false;
        }
        return _saves.Handle(action);
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_saves.IsFinished)
            return;
        if (_saves.IsConfirming && !_asking)
            Ask();
    }

    private void BuildLayout()
    {
        var root = GardenMenuTheme.BuildOverlayRoot(this);

        var headingStack = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        headingStack.AddThemeConstantOverride("separation", 4);
        root.AddChild(headingStack);

        _brandLabel = MakeLabel("GARDEN ENGINE  /  PAUSED", 12, GardenMenuTheme.Accent);
        headingStack.AddChild(_brandLabel);
        headingStack.AddChild(MakeLabel("SAVE GAME", 32, GardenMenuTheme.Ivory, bold: true));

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

        var hintLabel = MakeLabel("ENTER  SAVE     DEL  DELETE     ESC  BACK", 12, GardenMenuTheme.Stone);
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

        _previewFallback = MakeLabel("NEW SAVE SLOT", 14, GardenMenuTheme.Brass);
        _previewFallback.HorizontalAlignment = HorizontalAlignment.Center;
        _previewFallback.VerticalAlignment = VerticalAlignment.Center;
        _previewFallback.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _previewFallback.SizeFlagsVertical = SizeFlags.ExpandFill;
        previewFrame.AddChild(_previewFallback);

        _detailTitle = MakeLabel("[NEW SAVE]", 22, GardenMenuTheme.Ivory, bold: true);
        _detailTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailStack.AddChild(_detailTitle);

        _detailLinesBox = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _detailLinesBox.AddThemeConstantOverride("separation", 6);
        detailStack.AddChild(_detailLinesBox);

        _statusBanner = MakeLabel(string.Empty, 14, GardenMenuTheme.WarningGold);
        _statusBanner.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        detailStack.AddChild(_statusBanner);

        detailStack.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });

        var actionRow = new HBoxContainer();
        actionRow.AddThemeConstantOverride("separation", 10);
        detailStack.AddChild(actionRow);

        _saveBtn = MakeActionButton("SAVE", () => _saves.Handle(MenuInputAction.Accept), emphasized: true);
        _saveBtn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actionRow.AddChild(_saveBtn);

        _deleteBtn = MakeActionButton("DELETE", () => _saves.Handle(MenuInputAction.Compare), danger: true);
        actionRow.AddChild(_deleteBtn);
    }

    private void Sync()
    {
        if (!IsInsideTree() || _rowsBox is null)
            return;

        foreach (Node child in _rowsBox.GetChildren())
        {
            _rowsBox.RemoveChild(child);
            child.QueueFree();
        }
        _cards.Clear();

        var rows = _saves.Rows.Rows;
        for (int i = 0; i < rows.Count; i++)
        {
            int idx = i;
            var entry = rows[i];
            var slot = entry.Slot;
            bool selected = i == _saves.Rows.SelectedIndex;
            bool isNew = slot is null;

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

            var titleColor = isNew ? GardenMenuTheme.Brass : selected ? Colors.White : GardenMenuTheme.Ivory;
            left.AddChild(MakeLabel(isNew ? "NEW SAVE" : FormatSlotTitle(slot!), 16, titleColor, bold: selected || isNew));
            var subtitle = isNew
                ? "Create a new manual save file"
                : FormatSlotSubtitle(slot!);
            left.AddChild(MakeLabel(subtitle, 13, GardenMenuTheme.Stone));

            if (!isNew)
            {
                var right = new Label
                {
                    Text = SaveSlotText.Timestamp(slot!.Timestamp),
                    VerticalAlignment = VerticalAlignment.Center,
                    MouseFilter = MouseFilterEnum.Ignore,
                };
                if (_uiFont is not null)
                    right.AddThemeFontOverride("font", _uiFont);
                right.AddThemeFontSizeOverride("font_size", 12);
                right.AddThemeColorOverride("font_color", GardenMenuTheme.Stone);
                hbox.AddChild(right);
            }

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
                if (_saves.Rows.SelectedIndex == idx)
                    _saves.Handle(MenuInputAction.Accept);
                else
                {
                    MenuSounds.Play(this, MainMenuArt.FocusSound);
                    _saves.Rows.Select(idx);
                }
            };
            card.GuiInput += ev =>
            {
                if (ev is InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left })
                    _saves.Handle(MenuInputAction.Accept);
            };

            var layer = new MarginContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            layer.AddChild(card);
            layer.AddChild(hit);
            _rowsBox.AddChild(layer);
            _cards.Add(card);
        }

        if (_saves.Rows.SelectedIndex >= 0 && _saves.Rows.SelectedIndex < _cards.Count)
            _scroll.EnsureControlVisible(_cards[_saves.Rows.SelectedIndex]);

        SyncDetail();
        _summaryLabel.Text = _saves.Header;
        RaiseHintsChanged();
    }

    private void SyncDetail()
    {
        var selected = _saves.Rows.Selected;
        var slot = selected?.Slot;
        bool hasSlot = slot is not null;
        _deleteBtn.Disabled = !hasSlot;
        GardenMenuTheme.ApplyButtonColors(_deleteBtn, !hasSlot);
        _saveBtn.Text = hasSlot ? "OVERWRITE SAVE" : "CREATE NEW SAVE";

        _detailTitle.Text = slot is not null ? FormatSlotTitle(slot) : "NEW SAVE";
        foreach (Node child in _detailLinesBox.GetChildren())
        {
            _detailLinesBox.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var line in _saves.DetailLines)
        {
            var color = line.Tone switch
            {
                LineTone.Heading => GardenMenuTheme.Ivory,
                LineTone.Bad => GardenMenuTheme.DangerCoral,
                _ => GardenMenuTheme.Stone,
            };
            var lbl = MakeLabel(line.Text, line.Tone == LineTone.Heading ? 17 : 15, color, bold: line.Tone == LineTone.Heading);
            lbl.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detailLinesBox.AddChild(lbl);
        }

        _statusBanner.Text = _saves.Message;
        _statusBanner.Visible = !string.IsNullOrWhiteSpace(_saves.Message);
        UpdatePreview(slot);
    }

    private void UpdatePreview(SaveSlotInfo? slot)
    {
        if (slot is null)
        {
            _loadedThumbPath = null;
            _previewRect.Texture = null;
            _previewRect.Visible = false;
            _previewFallback.Text = "NEW SAVE SLOT";
            _previewFallback.Visible = true;
            return;
        }

        if (string.Equals(_loadedThumbPath, slot.ThumbnailPath, StringComparison.Ordinal))
            return;
        _loadedThumbPath = slot.ThumbnailPath;

        Texture2D? tex = null;
        if (!string.IsNullOrWhiteSpace(slot.ThumbnailPath))
        {
            try
            {
                string abs = ProjectSettings.GlobalizePath(slot.ThumbnailPath);
                if (File.Exists(abs))
                {
                    using var img = Image.LoadFromFile(abs);
                    if (img is not null && !img.IsEmpty())
                        tex = ImageTexture.CreateFromImage(img);
                }
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[SaveMenu] thumbnail load failed for {slot.ThumbnailPath}: {ex.Message}");
                tex = null;
            }
        }

        _previewRect.Texture = tex;
        _previewRect.Visible = tex is not null;
        _previewFallback.Text = "NO SCREENSHOT";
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
        _actionButtons.Add((btn, emphasized, danger));
        btn.Pressed += onPressed;
        return btn;
    }

    private static string FormatSlotTitle(SaveSlotInfo slot)
    {
        var badges = SaveSlotText.Badges(slot);
        return badges.Length > 0 ? $"{slot.Name} {badges}" : slot.Name;
    }

    private static string FormatSlotSubtitle(SaveSlotInfo slot)
    {
        var charName = SaveSlotText.CharacterName(slot);
        return string.IsNullOrEmpty(charName)
            ? SaveSlotText.Summary(slot)
            : $"{charName}  |  {SaveSlotText.Summary(slot)}";
    }

    private void Ask()
    {
        _asking = true;
        var slot = _saves.Rows.Selected?.Slot;
        var title = _saves.IsConfirmingDelete ? "DELETE SAVE" : "OVERWRITE SAVE";
        var body = _saves.IsConfirmingDelete
            ? $"Delete \"{slot?.Name ?? "this save"}\"? This action cannot be undone."
            : $"Overwrite \"{slot?.Name ?? "this save"}\"?";
        var confirmLabel = _saves.IsConfirmingDelete ? "DELETE" : "OVERWRITE";
        if (!_ui.OpenConfirmation(title, body, confirmLabel, "CANCEL", Answer))
            Answer(false);
    }

    private void Answer(bool confirmed)
    {
        _asking = false;
        if (IsInstanceValid(this) && !_saves.IsFinished && _saves.IsConfirming)
            _saves.Handle(confirmed ? MenuInputAction.Accept : MenuInputAction.Back);
    }
}
