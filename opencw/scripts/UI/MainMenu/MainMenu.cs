using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Credits;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Credits;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.MainMenu;

public partial class MainMenu : MenuView
{
    private static readonly Dictionary<string, string> LabelFallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        [MainMenuModel.NewKey] = "NEW GAME",
        [MainMenuModel.ContinueKey] = "CONTINUE",
        [MainMenuModel.LoadKey] = "LOAD",
        [MainMenuModel.SettingsKey] = "SETTINGS",
        [MainMenuModel.CreditsKey] = "CREDITS",
        [MainMenuModel.QuitKey] = "QUIT",
        [MainMenuModel.SaveKey] = "SAVE",
        [MainMenuModel.QuicksaveKey] = "QUICKSAVE",
        [MainMenuModel.NewPromptKey] = "Start a new game?",
        [MainMenuModel.ContinuePromptKey] = "Load your most recent save?",
        [MainMenuModel.QuitPromptKey] = "Quit to desktop?",
        [MainMenuModel.PauseQuitPromptKey] = "Quit to main menu? Any unsaved progress will be lost.",
        ["$CONFIRM"] = "CONFIRM",
        ["$CANCEL"] = "CANCEL",
    };

    public const string HeadingName = "TitleHeading";

    private const string ConfirmKey = "$CONFIRM";
    private const string CancelKey = "$CANCEL";

    private readonly GameUI _ui;
    private readonly MainMenuModel _model;
    private readonly List<Button> _buttons = new();
    private readonly ICreditsSource? _credits;
    private readonly VBoxContainer _menuColumn;
    private readonly Label _noticeLabel;
    private readonly StyleBoxFlat _normalStyle;
    private readonly StyleBoxFlat _selectedStyle;
    private readonly StyleBoxFlat _disabledStyle;
    private Label? _brandLabel;
    private ColorRect? _accentRule;
    private SwfTranslations _words = SwfTranslations.Empty;
    private Font? _menuFont;

    public MainMenu(
        GameUI ui,
        MainMenuModel model,
        string title = "GARDEN ENGINE",
        ICreditsSource? credits = null)
    {
        _ui = ui;
        _model = model;
        _credits = credits;

        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;

        _normalStyle = GardenMenuTheme.MakeNavItemStyle(new Color(0.06f, 0.068f, 0.082f, 0.42f), Colors.Transparent, leftAccent: 0, marginH: 20, marginV: 11);
        _selectedStyle = GardenMenuTheme.MakeNavItemStyle(GardenMenuTheme.SurfaceRowSelected, GardenMenuTheme.Brass, leftAccent: 4, marginH: 20, marginV: 11);
        _disabledStyle = GardenMenuTheme.MakeNavItemStyle(new Color(0.05f, 0.055f, 0.065f, 0.28f), Colors.Transparent, leftAccent: 0, marginH: 20, marginV: 11);

        var scrim = GardenMenuTheme.CreateLeftGradientScrim();
        AddChild(scrim);
        scrim.AnchorLeft = 0f;
        scrim.AnchorRight = 0.56f;
        scrim.AnchorTop = 0f;
        scrim.AnchorBottom = 1f;

        if (_model.Mode == MainMenuMode.Pause)
        {
            var backdrop = new ColorRect
            {
                Color = GardenMenuTheme.ScrimBackdrop,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            AddChild(backdrop);
            backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }

        AddHeading(_model.Mode == MainMenuMode.Pause ? "PAUSED" : title);

        var rail = new VBoxContainer
        {
            Name = "MainMenuRail",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        rail.AddThemeConstantOverride("separation", 14);
        AddChild(rail);
        rail.AnchorLeft = 0.06f;
        rail.AnchorRight = 0.06f;
        rail.AnchorTop = 0.29f;
        rail.AnchorBottom = 0.29f;
        rail.OffsetLeft = 0f;
        rail.OffsetTop = 0f;
        rail.OffsetRight = 340f;
        rail.OffsetBottom = 460f;

        _menuColumn = new VBoxContainer
        {
            Name = "MenuButtons",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _menuColumn.AddThemeConstantOverride("separation", 6);
        rail.AddChild(_menuColumn);

        _noticeLabel = new Label
        {
            Name = "MenuNotice",
            MouseFilter = MouseFilterEnum.Ignore,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        _noticeLabel.AddThemeFontSizeOverride("font_size", 14);
        _noticeLabel.AddThemeColorOverride("font_color", GardenMenuTheme.WarningGold);
        _noticeLabel.AddThemeColorOverride("font_shadow_color", GardenMenuTheme.Shadow);
        _noticeLabel.AddThemeConstantOverride("shadow_offset_x", 1);
        _noticeLabel.AddThemeConstantOverride("shadow_offset_y", 1);
        rail.AddChild(_noticeLabel);

        var footerHint = new Label
        {
            Name = "MenuFooterHint",
            Text = _model.ResumesOnBack
                ? "ENTER / CLICK  SELECT     UP / DOWN  NAVIGATE     ESC  RESUME"
                : "ENTER / CLICK  SELECT     UP / DOWN  NAVIGATE",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        footerHint.AddThemeFontSizeOverride("font_size", 13);
        footerHint.AddThemeColorOverride("font_color", GardenMenuTheme.Stone);
        footerHint.AddThemeColorOverride("font_shadow_color", GardenMenuTheme.Shadow);
        footerHint.AddThemeConstantOverride("shadow_offset_x", 1);
        footerHint.AddThemeConstantOverride("shadow_offset_y", 1);
        AddChild(footerHint);
        footerHint.AnchorLeft = 0.06f;
        footerHint.AnchorRight = 0.78f;
        footerHint.AnchorTop = 0.92f;
        footerHint.AnchorBottom = 0.96f;
        footerHint.OffsetLeft = 0f;
        footerHint.OffsetTop = 0f;
        footerHint.OffsetRight = 0f;
        footerHint.OffsetBottom = 0f;

        Sync();
    }

    private void AddHeading(string title)
    {
        var boldFont = SwfStageView.FontFor("$MAIN_Font_Bold", true);
        _menuFont = SwfStageView.FontFor("$MAIN_Font", true) ?? boldFont;
        var lockup = new VBoxContainer { Name = HeadingName, MouseFilter = MouseFilterEnum.Ignore };
        lockup.AddThemeConstantOverride("separation", 10);

        if (_model.Mode == MainMenuMode.Pause)
        {
            _brandLabel = new Label
            {
                Text = "GARDEN ENGINE",
                MouseFilter = MouseFilterEnum.Ignore,
            };
            if (_menuFont is not null)
                _brandLabel.AddThemeFontOverride("font", _menuFont);
            _brandLabel.AddThemeFontSizeOverride("font_size", 12);
            _brandLabel.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
            _brandLabel.AddThemeColorOverride("font_shadow_color", GardenMenuTheme.Shadow);
            _brandLabel.AddThemeConstantOverride("shadow_offset_x", 1);
            _brandLabel.AddThemeConstantOverride("shadow_offset_y", 1);
            lockup.AddChild(_brandLabel);
        }

        var heading = new Label
        {
            Text = title.ToUpperInvariant(),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        if (boldFont is not null)
            heading.AddThemeFontOverride("font", boldFont);
        heading.AddThemeFontSizeOverride("font_size", 46);
        heading.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        heading.AddThemeColorOverride("font_shadow_color", GardenMenuTheme.Shadow);
        heading.AddThemeConstantOverride("shadow_offset_x", 2);
        heading.AddThemeConstantOverride("shadow_offset_y", 2);
        heading.AddThemeConstantOverride("shadow_outline_size", 4);
        lockup.AddChild(heading);

        _accentRule = new ColorRect
        {
            Color = GardenMenuTheme.Accent,
            CustomMinimumSize = new Vector2(88f, 2f),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        lockup.AddChild(_accentRule);

        AddChild(lockup);
        lockup.AnchorLeft = 0.06f;
        lockup.AnchorRight = 0.48f;
        lockup.AnchorTop = 0.11f;
        lockup.AnchorBottom = 0.11f;
        lockup.OffsetLeft = 0f;
        lockup.OffsetRight = 0f;
        lockup.OffsetTop = 0f;
        lockup.OffsetBottom = 0f;
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        GardenMenuTheme.ThemeChanged += OnThemeChanged;
    }

    public override void _ExitTree()
    {
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            GardenMenuTheme.ThemeChanged -= OnThemeChanged;
            _buttons.Clear();
            Chosen = null;
        }
        base._Notification(what);
    }

    private void OnThemeChanged()
    {
        if (!IsInstanceValid(this)) return;
        _selectedStyle.BorderColor = GardenMenuTheme.Accent;
        _brandLabel?.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        if (_accentRule is not null) _accentRule.Color = GardenMenuTheme.Accent;
        Sync();
    }

    public event Action<MainMenuAction>? Chosen;

    public bool ArtActive => false;

    public override void _Ready()
    {
        base._Ready();
        _words = SwfMovieSource.Translations();
        _menuFont ??= SwfStageView.FontFor("$MAIN_Font", true);
        Sync();
    }

    public override string Id => "main_menu";

    public override bool HintsInArt => false;

    public override void SyncArtHints()
    {
    }

    public override bool CloseOnBack => _model.ResumesOnBack;

    public override IReadOnlyList<MenuHint> Hints => MainMenuArt.Hints;

    public MainMenuModel Model => _model;

    public void Refresh()
    {
        _model.Refresh();
        Sync();
    }

    public void SetInteractionBlocked(bool blocked, string? notice = null)
    {
        _model.SetInteractionBlocked(blocked, notice);
        Sync();
    }

    public override void OnOpened() => Refresh();

    public override void OnUncovered() => Refresh();

    public override bool HandleAction(MenuInputAction action)
    {
        if (_model.InteractionBlocked)
            return action == MenuInputAction.Accept || CursorMoves.ContainsKey(action);
        var previousIndex = _model.SelectedIndex;
        if (action == MenuInputAction.Accept) return Accept();
        if (action == MenuInputAction.Back && MainMenuArt.BackSound(_model.ResumesOnBack) is { } cancel)
            MenuSounds.Play(this, cancel);
        if (!CursorMoves.TryGetValue(action, out var move)) return false;
        _model.Move(move);
        if (_model.SelectedIndex != previousIndex)
            MenuSounds.Play(this, MainMenuArt.FocusSound);
        Sync();
        return true;
    }

    private static readonly Dictionary<MenuInputAction, CursorMove> CursorMoves = new()
    {
        [MenuInputAction.Up] = CursorMove.Up,
        [MenuInputAction.Down] = CursorMove.Down,
        [MenuInputAction.PageUp] = CursorMove.Home,
        [MenuInputAction.PageDown] = CursorMove.End,
    };

    private bool Accept()
    {
        if (_model.Activate() is not { } entry)
        {
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            return true;
        }
        if (MainMenuArt.PressSound(true, MainMenuArt.Silent(entry.Action)) is { } sound)
            MenuSounds.Play(this, sound);
        Choose(entry);
        return true;
    }

    private void Choose(MainMenuEntry entry)
    {
        if (entry.Action == MainMenuAction.Credits && _credits is not null)
        {
            var roll = new CreditsMenu(_credits);
            if (!_ui.OpenMenu(roll))
                roll.Free();
            return;
        }
        if (entry.Action == MainMenuAction.Quicksave)
        {
            if (_model.Quicksave().Ok)
                Chosen?.Invoke(entry.Action);
            else
                Sync();
            return;
        }
        if (!entry.NeedsConfirmation)
        {
            Chosen?.Invoke(entry.Action);
            return;
        }
        var action = entry.Action;
        _ui.OpenConfirmation(ResolveText(entry.Label), ResolveText(entry.ConfirmPrompt), ResolveText(ConfirmKey), ResolveText(CancelKey), confirmed =>
        {
            MenuSounds.Play(this, confirmed ? MainMenuArt.OkSound : MainMenuArt.CancelSound);
            if (confirmed)
                Chosen?.Invoke(action);
        });
    }

    private void Sync()
    {
        var entries = _model.Entries;
        if (_buttons.Count != entries.Count)
            RebuildButtons(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var button = _buttons[i];
            bool enabled = entry.Enabled;
            bool selected = enabled && i == _model.SelectedIndex;
            button.Disabled = !enabled;
            button.TooltipText = entry.DisabledReason;
            button.Text = ResolveText(entry.Label).ToUpperInvariant();

            var bgStyle = !enabled ? _disabledStyle : selected ? _selectedStyle : _normalStyle;
            button.AddThemeStyleboxOverride("normal", bgStyle);
            button.AddThemeStyleboxOverride("hover", !enabled ? _disabledStyle : _selectedStyle);
            button.AddThemeStyleboxOverride("focus", !enabled ? _disabledStyle : _selectedStyle);
            button.AddThemeStyleboxOverride("pressed", !enabled ? _disabledStyle : _selectedStyle);
            button.AddThemeStyleboxOverride("disabled", _disabledStyle);
            button.AddThemeColorOverride("font_color", !enabled ? GardenMenuTheme.DisabledStone : selected ? GardenMenuTheme.Ivory : GardenMenuTheme.Stone);
            button.AddThemeColorOverride("font_hover_color", !enabled ? GardenMenuTheme.DisabledStone : Colors.White);
            button.AddThemeColorOverride("font_focus_color", !enabled ? GardenMenuTheme.DisabledStone : Colors.White);
            button.AddThemeColorOverride("font_pressed_color", Colors.White);
            button.AddThemeColorOverride("font_disabled_color", GardenMenuTheme.DisabledStone);
        }
        _noticeLabel.Text = _model.Notice;
        _noticeLabel.Visible = !string.IsNullOrWhiteSpace(_model.Notice);
        RaiseHintsChanged();
    }

    private void RebuildButtons(int count)
    {
        foreach (var old in _buttons)
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _buttons.Clear();

        for (var i = 0; i < count; i++)
        {
            var index = i;
            var button = new Button
            {
                FocusMode = FocusModeEnum.None,
                MouseFilter = MouseFilterEnum.Stop,
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(340f, 48f),
                Flat = false,
            };
            if (_menuFont is not null)
                button.AddThemeFontOverride("font", _menuFont);
            button.AddThemeFontSizeOverride("font_size", 20);
            button.MouseEntered += () => OnHover(index);
            button.Pressed += () => OnPressed(index);
            _menuColumn.AddChild(button);
            _buttons.Add(button);
        }
    }

    private void OnHover(int index)
    {
        if (_model.InteractionBlocked) return;
        var previousIndex = _model.SelectedIndex;
        if (index < _model.Entries.Count && _model.Select(_model.Entries[index].Action))
        {
            if (_model.SelectedIndex != previousIndex)
                MenuSounds.Play(this, MainMenuArt.FocusSound);
            Sync();
        }
    }

    private void OnPressed(int index)
    {
        if (_model.InteractionBlocked) return;
        if (index >= _model.Entries.Count || !_model.Select(_model.Entries[index].Action))
            return;
        Sync();
        Accept();
    }

    private string ResolveText(string key)
    {
        var resolved = _words.Resolve(key);
        if (!string.IsNullOrWhiteSpace(resolved) && !resolved.StartsWith('$'))
            return resolved;
        if (LabelFallbacks.TryGetValue(key, out var fallback))
            return fallback;
        return resolved.TrimStart('$');
    }
}
