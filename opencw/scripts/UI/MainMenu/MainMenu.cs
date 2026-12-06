using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Credits;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Credits;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.MainMenu;

public partial class MainMenu : MenuView
{
    private static readonly string[] ButtonStyleKeys = ["normal", "hover", "pressed", "disabled", "focus"];

    private static readonly Color BoneWhite = new(0.95f, 0.96f, 0.93f, 1f);
    private static readonly Color SelectedBarFill = new(0.95f, 0.96f, 0.93f, 0.94f);
    private static readonly Color SelectedInk = new(0.05f, 0.06f, 0.05f, 1f);
    private static readonly Color IdleText = new(0.92f, 0.94f, 0.90f, 0.84f);
    private static readonly Color DisabledText = new(0.62f, 0.65f, 0.62f, 0.42f);
    private static readonly Color MutedText = new(0.84f, 0.86f, 0.82f, 0.78f);
    private static readonly Color RuleColor = new(0.95f, 0.96f, 0.93f, 0.34f);
    private static readonly Color ShadowColor = new(0f, 0f, 0f, 0.72f);

    public const string HeadingName = "TitleHeading";

    private const string ConfirmKey = "$CONFIRM";
    private const string CancelKey = "$CANCEL";

    private readonly GameUI _ui;
    private readonly MainMenuModel _model;
    private readonly VBoxContainer _column;
    private readonly VBoxContainer _titleLockup;
    private readonly Control _railHost;
    private readonly Panel _focusBar;
    private readonly VBoxContainer _entries;
    private readonly PanelContainer _detailCard;
    private readonly Label _detail;
    private readonly List<Button> _buttons = new();
    private readonly List<StyleBoxEmpty> _buttonPaddingStyles = new();
    private readonly List<float> _slideOffsets = new();
    private readonly Label _heading;
    private readonly ICreditsSource? _credits;
    private readonly Font? _boldFont;
    private readonly Font? _regularFont;
    private MainMenuArtLayer? _art;
    private SwfTranslations _words = SwfTranslations.Empty;
    private bool _hintController;
    private float _entranceTime;
    private float _focusBarY;
    private float _focusBarHeight = 46f;
    private bool _focusBarInitialized;
    private bool _entranceComplete;

    public MainMenu(
        GameUI ui,
        MainMenuModel model,
        string title = "GARDEN ENGINE",
        ICreditsSource? credits = null)
    {
        _ui = ui;
        _model = model;
        _credits = credits;
        _boldFont = SwfStageView.FontFor("$MAIN_Font_Bold", true);
        _regularFont = SwfStageView.FontFor("$MAIN_Font", false);

        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;

        if (_model.Mode == MainMenuMode.Pause)
        {
            var backdrop = new ColorRect
            {
                Color = new Color(0.02f, 0.03f, 0.025f, 0.78f),
                MouseFilter = MouseFilterEnum.Ignore,
            };
            AddChild(backdrop);
            backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }

        _column = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_column);
        _column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _column.AnchorLeft = 0.055f;
        _column.AnchorRight = 0.36f;
        _column.AnchorTop = 0.10f;
        _column.AnchorBottom = 0.90f;
        _column.OffsetLeft = 0f;
        _column.OffsetRight = 0f;
        _column.OffsetTop = 0f;
        _column.OffsetBottom = 0f;
        _column.AddThemeConstantOverride("separation", 14);

        _titleLockup = new VBoxContainer { Name = HeadingName, MouseFilter = MouseFilterEnum.Ignore };
        _titleLockup.AddThemeConstantOverride("separation", 8);

        _heading = new Label
        {
            Text = title.ToUpperInvariant(),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        if (_boldFont is not null)
            _heading.AddThemeFontOverride("font", _boldFont);
        _heading.AddThemeFontSizeOverride("font_size", 46);
        _heading.AddThemeColorOverride("font_color", BoneWhite);
        _heading.AddThemeColorOverride("font_shadow_color", ShadowColor);
        _heading.AddThemeConstantOverride("shadow_offset_x", 2);
        _heading.AddThemeConstantOverride("shadow_offset_y", 2);
        _heading.AddThemeConstantOverride("shadow_outline_size", 4);
        _titleLockup.AddChild(_heading);

        _titleLockup.AddChild(new ColorRect
        {
            Color = RuleColor,
            CustomMinimumSize = new Vector2(240f, 2f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        });

        var topGap = new Control { CustomMinimumSize = new Vector2(0f, 16f), MouseFilter = MouseFilterEnum.Ignore };

        _railHost = new Control
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkBegin,
        };

        _focusBar = new Panel
        {
            Name = "FocusBar",
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        var focusStyle = new StyleBoxFlat
        {
            BgColor = SelectedBarFill,
            AntiAliasing = false,
        };
        _focusBar.AddThemeStyleboxOverride("panel", focusStyle);
        _railHost.AddChild(_focusBar);

        _entries = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _entries.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _entries.AddThemeConstantOverride("separation", 4);
        _railHost.AddChild(_entries);

        _detailCard = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        var cardStyle = new StyleBoxFlat
        {
            BgColor = Colors.Transparent,
            BorderColor = RuleColor,
            BorderWidthLeft = 2,
            ContentMarginLeft = 12f,
            ContentMarginRight = 8f,
            ContentMarginTop = 2f,
            ContentMarginBottom = 2f,
        };
        _detailCard.AddThemeStyleboxOverride("panel", cardStyle);

        _detail = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        if (_regularFont is not null)
            _detail.AddThemeFontOverride("font", _regularFont);
        _detail.AddThemeFontSizeOverride("font_size", 15);
        _detail.AddThemeColorOverride("font_color", MutedText);
        _detail.AddThemeColorOverride("font_shadow_color", ShadowColor);
        _detail.AddThemeConstantOverride("shadow_offset_x", 1);
        _detail.AddThemeConstantOverride("shadow_offset_y", 1);
        _detailCard.AddChild(_detail);

        var spacer = new Control { SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        _column.AddChild(_titleLockup);
        _column.AddChild(topGap);
        _column.AddChild(_railHost);
        _column.AddChild(spacer);
        _column.AddChild(_detailCard);

        Sync();
    }

    public event Action<MainMenuAction>? Chosen;

    public bool ArtActive => _art is not null;

    public override void _Ready()
    {
        _words = SwfMovieSource.Translations();
        _art = MainMenuArtLayer.TryCreate(this, _column, _entries, _buttons, _model.Mode == MainMenuMode.Pause);
        if (_art is not null)
            PlaceHeading(true);
        Sync();
        _entranceTime = 0f;
        _entranceComplete = false;
        _focusBarInitialized = false;
    }

    public override void _Process(double delta)
    {
        if (_art is not null)
            return;

        var dt = (float)Math.Clamp(delta, 0.0, 0.1);
        if (!_entranceComplete)
        {
            _entranceTime += dt;
            UpdateEntrance();
        }
        UpdateFocusMotion(dt);
    }

    public override string Id => "main_menu";

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_art is not null, _art?.HasHintBar ?? false);

    public override void SyncArtHints()
    {
        if (_art is not null && UsingController != _hintController)
            Sync();
    }

    public override bool CloseOnBack => _model.ResumesOnBack;

    public override IReadOnlyList<MenuHint> Hints => MainMenuArt.Hints;

    public MainMenuModel Model => _model;

    public void Refresh()
    {
        _model.Refresh();
        Sync();
    }

    public override void OnOpened()
    {
        _entranceTime = 0f;
        _entranceComplete = false;
        _focusBarInitialized = false;
        Refresh();
    }

    public override void OnUncovered() => Refresh();

    public override bool HandleAction(MenuInputAction action)
    {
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

    private void UpdateEntrance()
    {
        var titleAlpha = MainMenuMotion.StaggeredProgress(_entranceTime, 0.0f, 0.30f);
        _titleLockup.Modulate = new Color(1f, 1f, 1f, titleAlpha);

        var allDone = titleAlpha >= 0.999f;
        for (var i = 0; i < _buttons.Count; i++)
        {
            var rowAlpha = MainMenuMotion.StaggeredProgress(_entranceTime, 0.06f + i * 0.045f, 0.24f);
            _buttons[i].Modulate = new Color(1f, 1f, 1f, rowAlpha);
            if (rowAlpha < 0.999f)
                allDone = false;
        }

        var cardAlpha = MainMenuMotion.StaggeredProgress(_entranceTime, 0.30f, 0.28f);
        _detailCard.Modulate = new Color(1f, 1f, 1f, cardAlpha);
        if (_focusBar.Visible)
            _focusBar.Modulate = new Color(1f, 1f, 1f, MainMenuMotion.StaggeredProgress(_entranceTime, 0.08f, 0.24f));

        if (allDone && cardAlpha >= 0.999f)
        {
            _focusBar.Modulate = Colors.White;
            _entranceComplete = true;
        }
    }

    private void UpdateFocusMotion(float dt)
    {
        var railHeight = (float)_entries.GetCombinedMinimumSize().Y;
        if (MathF.Abs((float)_railHost.CustomMinimumSize.Y - railHeight) > 0.5f)
            _railHost.CustomMinimumSize = new Vector2(0f, railHeight);

        var selectedIdx = _model.SelectedIndex;
        for (var i = 0; i < _buttons.Count; i++)
        {
            var targetOffset = i == selectedIdx ? 8f : 0f;
            var prev = _slideOffsets[i];
            if (MathF.Abs(prev - targetOffset) <= 0.08f)
            {
                if (prev != targetOffset)
                {
                    _slideOffsets[i] = targetOffset;
                    _buttonPaddingStyles[i].ContentMarginLeft = 14f + targetOffset;
                }
                continue;
            }
            var next = MainMenuMotion.Approach(prev, targetOffset, 20f, dt);
            _slideOffsets[i] = next;
            _buttonPaddingStyles[i].ContentMarginLeft = 14f + next;
        }

        if (selectedIdx >= 0 && selectedIdx < _buttons.Count)
        {
            var active = _buttons[selectedIdx];
            var targetY = (float)active.Position.Y;
            var targetH = active.Size.Y > 1.0 ? (float)active.Size.Y : 44f;
            var barWidth = MathF.Max((float)_railHost.Size.X, 240f);
            if (!_focusBarInitialized)
            {
                _focusBarY = targetY;
                _focusBarHeight = targetH;
                _focusBarInitialized = true;
                _focusBar.Position = new Vector2(0f, _focusBarY);
                _focusBar.Size = new Vector2(barWidth, _focusBarHeight);
            }
            else if (MathF.Abs(_focusBarY - targetY) > 0.12f || MathF.Abs(_focusBarHeight - targetH) > 0.12f || MathF.Abs((float)_focusBar.Size.X - barWidth) > 0.5f)
            {
                _focusBarY = MainMenuMotion.Approach(_focusBarY, targetY, 24f, dt);
                _focusBarHeight = MainMenuMotion.Approach(_focusBarHeight, targetH, 24f, dt);
                _focusBar.Position = new Vector2(0f, _focusBarY);
                _focusBar.Size = new Vector2(barWidth, _focusBarHeight);
            }
            else if (_focusBarY != targetY || _focusBarHeight != targetH)
            {
                _focusBarY = targetY;
                _focusBarHeight = targetH;
                _focusBar.Position = new Vector2(0f, _focusBarY);
                _focusBar.Size = new Vector2(barWidth, _focusBarHeight);
            }

            _focusBar.Visible = true;
        }
        else
        {
            _focusBar.Visible = false;
        }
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
        _ui.OpenConfirmation(_words.Resolve(entry.Label), _words.Resolve(entry.ConfirmPrompt), _words.Resolve(ConfirmKey), _words.Resolve(CancelKey), confirmed =>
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
            var selected = i == _model.SelectedIndex;
            if (_art is null)
                button.Text = MainMenuArt.Label(entry.Label, _words);
            button.Disabled = !entry.Enabled;
            button.TooltipText = entry.DisabledReason;
            var color = !entry.Enabled ? DisabledText : selected ? SelectedInk : IdleText;
            button.AddThemeColorOverride("font_color", color);
            button.AddThemeColorOverride("font_hover_color", selected ? SelectedInk : BoneWhite);
            button.AddThemeColorOverride("font_pressed_color", SelectedInk);
            button.AddThemeColorOverride("font_disabled_color", DisabledText);
        }
        var detail = _model.LastSave is { } last
            ? (_model.Mode == MainMenuMode.Pause ? "LAST SAVE  |  " : "CONTINUE  |  ") + last.Name + "\n" + SaveSlotText.Summary(last) + "\n" + SaveSlotText.Timestamp(last.Timestamp)
            : string.Empty;
        _detail.Text = _model.Notice.Length > 0
            ? (detail.Length > 0 ? _model.Notice + "\n" + detail : _model.Notice)
            : detail;
        _detailCard.Visible = _detail.Text.Length > 0;
        _hintController = UsingController;
        if (_art is not null && !_art.Apply(entries.Select((e, i) => new MainMenuRow(e.Label, e.Enabled, i == _model.SelectedIndex)).ToList(), _model.Notice, Hints, _hintController, _words))
        {
            _art = null;
            PlaceHeading(false);
            Sync();
            return;
        }
        RaiseHintsChanged();
    }

    private void PlaceHeading(bool overArt)
    {
        if (overArt ? _model.Mode == MainMenuMode.Pause : _titleLockup.GetParent() == _column)
            return;
        _titleLockup.GetParent()?.RemoveChild(_titleLockup);
        if (!overArt)
        {
            _column.AddChild(_titleLockup);
            _column.MoveChild(_titleLockup, 0);
            return;
        }
        AddChild(_titleLockup);
        _titleLockup.AnchorLeft = 0.055f;
        _titleLockup.AnchorRight = 0.36f;
        _titleLockup.AnchorTop = 0.10f;
        _titleLockup.AnchorBottom = 0.10f;
        _titleLockup.OffsetLeft = 0f;
        _titleLockup.OffsetRight = 0f;
        _titleLockup.OffsetTop = 0f;
        _titleLockup.OffsetBottom = 0f;
    }

    private void RebuildButtons(int count)
    {
        foreach (var old in _buttons)
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _buttons.Clear();
        _buttonPaddingStyles.Clear();
        _slideOffsets.Clear();

        for (var i = 0; i < count; i++)
        {
            var index = i;
            var padStyle = new StyleBoxEmpty
            {
                ContentMarginLeft = 14f,
                ContentMarginRight = 12f,
                ContentMarginTop = 6f,
                ContentMarginBottom = 6f,
            };
            var button = new Button
            {
                Flat = true,
                Alignment = HorizontalAlignment.Left,
                FocusMode = FocusModeEnum.None,
                MouseFilter = MouseFilterEnum.Stop,
                CustomMinimumSize = new Vector2(0f, 44f),
            };
            if (_boldFont is not null)
                button.AddThemeFontOverride("font", _boldFont);
            button.AddThemeFontSizeOverride("font_size", 26);
            foreach (var key in ButtonStyleKeys)
                button.AddThemeStyleboxOverride(key, padStyle);

            button.MouseEntered += () => OnHover(index);
            button.Pressed += () => OnPressed(index);
            if (_art is null)
                _entries.AddChild(button);
            else
                _art.Adopt(button);

            _buttons.Add(button);
            _buttonPaddingStyles.Add(padStyle);
            _slideOffsets.Add(0f);
        }
    }

    private void OnHover(int index)
    {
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
        if (index >= _model.Entries.Count || !_model.Select(_model.Entries[index].Action))
            return;
        Sync();
        Accept();
    }
}
