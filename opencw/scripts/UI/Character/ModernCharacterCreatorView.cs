using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.Hud;
using static OpenCommonwealth.UI.Character.CharacterCreatorHudArt;
using OpenCommonwealth.UI.Menus;

namespace OpenCommonwealth.UI.Character;

public sealed partial class ModernCharacterCreatorView : MenuView, ICharacterCreatorPanelHost
{
    private static readonly IReadOnlyDictionary<MenuInputAction, Action<ModernCharacterCreatorView>> MenuActions =
        new Dictionary<MenuInputAction, Action<ModernCharacterCreatorView>>
        {
            [MenuInputAction.Back] = view => view.HandleBackNavigation(),
            [MenuInputAction.Left] = view => view.RotateLeft(),
            [MenuInputAction.Right] = view => view.RotateRight(),
        };

    private static readonly IReadOnlyDictionary<Key, Action<ModernCharacterCreatorView>> ShortcutActions =
        new Dictionary<Key, Action<ModernCharacterCreatorView>>
        {
            [Key.A] = view => view.RotateLeft(),
            [Key.Left] = view => view.RotateLeft(),
            [Key.D] = view => view.RotateRight(),
            [Key.Right] = view => view.RotateRight(),
            [Key.Escape] = view => view.HandleBackNavigation(),
            [Key.Enter] = view => view._controller.TryConfirm(),
            [Key.KpEnter] = view => view._controller.TryConfirm(),
        };

    private readonly CharacterCreatorController _controller;
    private readonly string _id;
    private readonly Action<float>? _onRotate;
    private readonly Action<CharGenZoomMode>? _onZoom;
    private readonly Func<HudColor>? _hudColorSource;

    private readonly Dictionary<ActiveSubMenu, ChamferPillButton> _menuButtons = new();
    private readonly List<Control> _redrawTargets = new();

    private HudColor _activeTint = HudColor.Default;
    private DiegeticPalette _palette = DiegeticPalette.From(HudColor.Default);

    private ActiveSubMenu _activeMenu = ActiveSubMenu.None;
    private Label? _titleLabel;
    private ColorRect? _headerRule;
    private Label? _namePrefixLabel;
    private LineEdit? _nameEdit;
    private Label? _statusLabel;
    private ChamferPillButton? _sexButton;
    private readonly CharacterCreatorPanels _panels;
    private bool _draggingViewport;
    private bool _rebuilding;
    private bool _finishedRaised;

    public event Action<bool>? Finished;

    public ModernCharacterCreatorView(
        CharacterCreatorController controller,
        string id = "chargen_menu",
        Action<float>? onRotate = null,
        Action<CharGenZoomMode>? onZoom = null,
        Func<HudColor>? hudColorSource = null)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _id = string.IsNullOrWhiteSpace(id) ? "chargen_menu" : id;
        _onRotate = onRotate;
        _onZoom = onZoom;
        _hudColorSource = hudColorSource;
        _activeTint = _hudColorSource?.Invoke() ?? HudColor.Default;
        _palette = DiegeticPalette.From(_activeTint);
        _panels = new CharacterCreatorPanels(this, _controller, this);
    }

    public override string Id => _id;

    public override bool IsModal => true;

    public override bool CloseOnBack => false;

    public override void _EnterTree()
    {
        _controller.Changed += OnControllerChanged;
        _controller.Finished += OnControllerFinished;
    }

    public override void _ExitTree()
    {
        _controller.Changed -= OnControllerChanged;
        _controller.Finished -= OnControllerFinished;
        _controller.EnsureInputLayerPopped();
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;

        SyncPalette();
        BuildLayout();
        _controller.Open();
        _onZoom?.Invoke(_controller.ZoomMode);
        RefreshAll();
        GrabFocus();
    }

    public override void _Process(double delta)
    {
        if (SyncPalette())
            RefreshAll();
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            if (IsTypingInNameEdit())
                _nameEdit?.ReleaseFocus();
            _draggingViewport = true;
            AcceptEvent();
        }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } && _draggingViewport)
        {
            _draggingViewport = false;
            AcceptEvent();
        }
        else if (input is InputEventMouseMotion motion && _draggingViewport)
        {
            _onRotate?.Invoke((float)(motion.Relative.X * CharGenCamera.DragSensitivity * 1.4f));
            AcceptEvent();
        }
        else if (input is InputEventKey { Pressed: true, Echo: false } key && !IsTypingInNameEdit())
        {
            if (HandleShortcutKey(key.Keycode))
                AcceptEvent();
        }
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (IsTypingInNameEdit())
            return false;
        if (!MenuActions.TryGetValue(action, out var handler))
            return false;
        handler(this);
        return true;
    }

    private void RotateLeft() => _onRotate?.Invoke(-CharGenCamera.KeyOrbitStepRadians);

    private void RotateRight() => _onRotate?.Invoke(CharGenCamera.KeyOrbitStepRadians);

    private void HandleBackNavigation()
    {
        if (_activeMenu == ActiveSubMenu.Face && _panels.FaceRegionDrawerOpen)
        {
            _panels.FaceRegionDrawerOpen = false;
            RefreshAll();
            return;
        }
        if (_activeMenu != ActiveSubMenu.None)
        {
            _activeMenu = ActiveSubMenu.None;
            _panels.FaceRegionDrawerOpen = false;
            RefreshAll();
            return;
        }
        _controller.Cancel();
    }

    private bool SyncPalette()
    {
        var next = _hudColorSource?.Invoke() ?? HudColor.Default;
        if (next == _activeTint)
            return false;
        _activeTint = next;
        _palette = DiegeticPalette.From(_activeTint);
        return true;
    }

    private bool HandleShortcutKey(Key keycode)
    {
        if (!ShortcutActions.TryGetValue(keycode, out var handler))
            return false;
        handler(this);
        return true;
    }

    private bool IsTypingInNameEdit() =>
        _nameEdit is not null && IsInstanceValid(_nameEdit) && _nameEdit.HasFocus();

    private void OnControllerChanged()
    {
        if (_rebuilding) return;
        RefreshAll();
    }

    private void OnControllerFinished(bool confirmed)
    {
        if (_finishedRaised) return;
        _finishedRaised = true;
        Finished?.Invoke(confirmed);
        (GetParent() as MenuHost)?.Stack.Remove(this);
    }

    private void BuildLayout()
    {
        BuildMinimalHeader();
        _panels.Build();
        BuildBottomPrimaryBar();
    }

    private void BuildMinimalHeader()
    {
        var header = new VBoxContainer
        {
            Name = "MinimalCharGenHeader",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        header.SetAnchor(Side.Left, 0f);
        header.SetAnchor(Side.Top, 0f);
        header.OffsetLeft = 28f;
        header.OffsetTop = 20f;
        header.OffsetRight = 320f;
        header.OffsetBottom = 104f;
        header.AddThemeConstantOverride("separation", 4);
        AddChild(header);

        _titleLabel = new Label
        {
            Text = "CHARACTER CREATOR",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        ApplyShadowedLabel(_titleLabel, 20, _palette.Bright, _palette.Shadow);
        header.AddChild(_titleLabel);

        _headerRule = new ColorRect
        {
            CustomMinimumSize = new Vector2(216f, 2f),
            Color = _palette.Bright,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        header.AddChild(_headerRule);

        var nameRow = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore,
        };
        nameRow.AddThemeConstantOverride("separation", 6);
        header.AddChild(nameRow);

        _namePrefixLabel = new Label
        {
            Text = "NAME:",
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        ApplyShadowedLabel(_namePrefixLabel, 13, _palette.Mid, _palette.Shadow);
        nameRow.AddChild(_namePrefixLabel);

        _nameEdit = CreateHudLineEdit(_controller.PlayerName);
        _nameEdit.CustomMinimumSize = new Vector2(156f, 26f);
        _nameEdit.TextChanged += OnNameTextChanged;
        _nameEdit.TextSubmitted += _ => _nameEdit.ReleaseFocus();
        nameRow.AddChild(_nameEdit);

        _statusLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        ApplyShadowedLabel(_statusLabel, 11, _palette.Warn, _palette.Shadow);
        header.AddChild(_statusLabel);
    }

    private void BuildBottomPrimaryBar()
    {
        var bar = new HBoxContainer
        {
            Name = "BottomPrimaryBar",
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        bar.SetAnchor(Side.Left, 0f);
        bar.SetAnchor(Side.Top, 1f);
        bar.SetAnchor(Side.Right, 1f);
        bar.SetAnchor(Side.Bottom, 1f);
        bar.OffsetLeft = 20f;
        bar.OffsetTop = -58f;
        bar.OffsetRight = -20f;
        bar.OffsetBottom = -18f;
        bar.AddThemeConstantOverride("separation", 8);
        AddChild(bar);

        if (_controller.AllowSexSwap)
        {
            _sexButton = AddPrimaryPill(bar, "SEX: NATE", HudIconKind.Sex, 118f);
            _sexButton.Pressed += () =>
            {
                var next = _controller.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female;
                _controller.SetSex(next);
            };
        }

        AddSubMenuPill(bar, ActiveSubMenu.Presets, "PRESETS", HudIconKind.Presets, 112f);
        AddSubMenuPill(bar, ActiveSubMenu.Face, "FACE", HudIconKind.Face, 94f);
        AddSubMenuPill(bar, ActiveSubMenu.Hair, "HAIR", HudIconKind.HairBrows, 94f);
        AddSubMenuPill(bar, ActiveSubMenu.Extras, "EXTRAS", HudIconKind.Extras, 106f);
        AddSubMenuPill(bar, ActiveSubMenu.Body, "BODY", HudIconKind.Body, 94f);
        AddSubMenuPill(bar, ActiveSubMenu.Camera, "CAMERA", HudIconKind.Camera, 108f);

        var cancelBtn = AddPrimaryPill(bar, "CANCEL", HudIconKind.Cancel, 104f);
        cancelBtn.Pressed += () => _controller.Cancel();

        var confirmBtn = AddPrimaryPill(bar, "CONFIRM", HudIconKind.Confirm, 116f, isConfirm: true);
        confirmBtn.Pressed += () => _controller.TryConfirm();
    }

    private ChamferPillButton AddPrimaryPill(HBoxContainer bar, string label, HudIconKind icon, float width, bool isConfirm = false)
    {
        var btn = new ChamferPillButton(label, icon, this, isConfirm: isConfirm)
        {
            CustomMinimumSize = new Vector2(width, 38f),
        };
        bar.AddChild(btn);
        _redrawTargets.Add(btn);
        return btn;
    }

    private void AddSubMenuPill(HBoxContainer bar, ActiveSubMenu menu, string label, HudIconKind icon, float width)
    {
        var btn = AddPrimaryPill(bar, label, icon, width);
        btn.Pressed += () => ToggleMenu(menu);
        _menuButtons[menu] = btn;
    }

    private void ToggleMenu(ActiveSubMenu menu)
    {
        if (_activeMenu == menu)
        {
            _activeMenu = ActiveSubMenu.None;
            _panels.FaceRegionDrawerOpen = false;
        }
        else
        {
            _activeMenu = menu;
            _panels.FaceRegionDrawerOpen = false;
            if (menu == ActiveSubMenu.Hair)
                _panels.ResetHairSection();
        }
        RefreshAll();
    }

    private void OnNameTextChanged(string text)
    {
        if (_rebuilding) return;
        _rebuilding = true;
        try
        {
            _controller.SetPlayerName(text);
            SyncHeaderAndSexButton();
        }
        finally
        {
            _rebuilding = false;
        }
    }

    DiegeticPalette ICharacterCreatorPanelHost.Palette => _palette;
    void ICharacterCreatorPanelHost.RefreshPanels() => RefreshAll();
    void ICharacterCreatorPanelHost.NavigateBack() => HandleBackNavigation();
    void ICharacterCreatorPanelHost.CloseBody() => ToggleMenu(ActiveSubMenu.Body);
    void ICharacterCreatorPanelHost.TrackRedraw(Control control) => _redrawTargets.Add(control);
    void ICharacterCreatorPanelHost.Rotate(float radians) => _onRotate?.Invoke(radians);
    void ICharacterCreatorPanelHost.Zoom(CharGenZoomMode mode) => _onZoom?.Invoke(mode);

    bool ICharacterCreatorPanelHost.BeginSliderChange()
    {
        if (_rebuilding) return false;
        _rebuilding = true;
        return true;
    }

    void ICharacterCreatorPanelHost.EndSliderChange() => _rebuilding = false;

    Control ICharacterCreatorPanelHost.CreateDrawer(string name) =>
        new DiegeticDrawerFrame(this)
        {
            Name = name,
            Visible = false,
            MouseFilter = MouseFilterEnum.Stop,
        };

    Control ICharacterCreatorPanelHost.CreatePill(
        string text, HudIconKind icon, Action onPressed, Vector2 minSize, bool isActive, bool expand, string? tooltip)
    {
        var btn = new ChamferPillButton(text, icon, this)
        {
            IsActive = isActive,
            CustomMinimumSize = minSize,
        };
        if (expand) btn.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        if (tooltip is not null) btn.TooltipText = tooltip;
        btn.Pressed += onPressed;
        return btn;
    }

    Control ICharacterCreatorPanelHost.CreateSlider(
        string label, float minValue, float maxValue, float currentValue, bool asPercent, Action<float> onChanged)
    {
        var slider = new DiegeticSliderControl(label, minValue, maxValue, currentValue, asPercent, this)
        {
            CustomMinimumSize = new Vector2(0f, 26f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        slider.ValueChanged += onChanged;
        return slider;
    }

    Control ICharacterCreatorPanelHost.CreateBodyTriangle(Action<BodyWeights> onWeightsChanged, out Action<BodyWeights> setWeights)
    {
        var triangle = new BodyTriangleControl(this)
        {
            CustomMinimumSize = new Vector2(244f, 212f),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        triangle.WeightsChanged += onWeightsChanged;
        setWeights = weights => triangle.Weights = weights;
        return triangle;
    }

    private void RefreshAll()
    {
        _rebuilding = true;
        try
        {
            ApplyDynamicThemeColors();
            SyncHeaderAndSexButton();

            foreach (var (menu, btn) in _menuButtons)
                btn.IsActive = menu == _activeMenu;

            _panels.Refresh(_activeMenu);
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private void ApplyDynamicThemeColors()
    {
        _titleLabel?.AddThemeColorOverride("font_color", _palette.Bright);
        _namePrefixLabel?.AddThemeColorOverride("font_color", _palette.Mid);
        if (_headerRule is not null) _headerRule.Color = _palette.Bright;
        if (_nameEdit is not null) StyleHudLineEdit(_nameEdit);
        _panels.ApplyDynamicThemeColors();
        foreach (var target in _redrawTargets)
        {
            if (IsInstanceValid(target))
                target.QueueRedraw();
        }
    }

    private void SyncHeaderAndSexButton()
    {
        if (_nameEdit is not null && !_nameEdit.HasFocus() && _nameEdit.Text != _controller.PlayerName)
            _nameEdit.Text = _controller.PlayerName;

        if (_sexButton is not null)
            _sexButton.LabelText = _controller.IsFemale ? "SEX: NORA" : "SEX: NATE";

        if (_statusLabel is not null)
        {
            _statusLabel.Text = _controller.StatusMessage;
            _statusLabel.Visible = !string.IsNullOrWhiteSpace(_controller.StatusMessage);
        }
    }

    private LineEdit CreateHudLineEdit(string text)
    {
        var edit = new LineEdit
        {
            Text = text,
            PlaceholderText = "Name...",
            MaxLength = 26,
        };
        StyleHudLineEdit(edit);
        return edit;
    }

    private void StyleHudLineEdit(LineEdit edit)
    {
        edit.AddThemeFontOverride("font", ActiveFont());
        edit.AddThemeStyleboxOverride("normal", CreateFlatBorderStyle(_palette.InputBackdrop, _palette.Hairline, 1, 6));
        edit.AddThemeStyleboxOverride("focus", CreateFlatBorderStyle(_palette.PillActiveFill, _palette.Bright, 1, 6));
        edit.AddThemeColorOverride("font_color", _palette.Bright);
        edit.AddThemeColorOverride("font_placeholder_color", _palette.Muted);
        edit.AddThemeColorOverride("caret_color", _palette.Bright);
        edit.AddThemeFontSizeOverride("font_size", 13);
    }
}
