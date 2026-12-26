using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;

namespace OpenCommonwealth.UI.Character;

public sealed partial class GardenLooksMenu : MenuView
{
    private enum LooksTab { Presets, Face, Hair, Extras, Body, Camera }

    private const int HairFeature = 4;
    private const int BeardFeature = 5;

    internal static Action<int>? FeaturePicked;

    private const float KeyRotateSpeed = 1.8f;
    private const float StepRotate = 0.25f;

    private static readonly Dictionary<LooksTab, string> TabTitles = new()
    {
        [LooksTab.Presets] = "PRESETS",
        [LooksTab.Face] = "FACE",
        [LooksTab.Hair] = "HAIR",
        [LooksTab.Extras] = "EXTRAS",
        [LooksTab.Body] = "BODY",
        [LooksTab.Camera] = "CAMERA",
    };

    private static readonly Dictionary<CharGenExtraCategory, string> ExtraTitles = new()
    {
        [CharGenExtraCategory.Makeup] = "MAKEUP",
        [CharGenExtraCategory.Blemishes] = "BLEMISHES",
        [CharGenExtraCategory.Scars] = "SCARS",
        [CharGenExtraCategory.FacePaint] = "FACE PAINT",
    };

    private static readonly Dictionary<CharGenZoomMode, string> ZoomTitles = new()
    {
        [CharGenZoomMode.CloseUp] = "CLOSE-UP",
        [CharGenZoomMode.Medium] = "PORTRAIT",
        [CharGenZoomMode.Body] = "FULL BODY",
    };

    private readonly CharacterCreatorController _creator;
    private readonly LooksEdit _edit;
    private readonly string _id;
    private readonly Action<float>? _onOrbit;
    private readonly Action<CharGenZoomMode>? _onZoom;
    private readonly Action<float, float>? _onHeadDrag;
    private readonly List<LooksTab> _tabs;
    private readonly Dictionary<LooksTab, Button> _tabButtons = new();

    private LooksTab _tab;
    private LooksMenuWidgets _ui = null!;
    private LooksFacePanel _facePanel = null!;
    private VBoxContainer _content = null!;
    private ScrollContainer _scroll = null!;
    private Label _brandLabel = null!;
    private ColorRect _accentRule = null!;
    private Button? _resetButton;
    private Button? _randomButton;
    private Button? _cancelButton;
    private Button? _doneButton;
    private Button _undoButton = null!;
    private Button _redoButton = null!;
    private Button _compareButton = null!;
    private LineEdit _nameEdit = null!;
    private Label _status = null!;
    private Button? _sexButton;
    private int _suppress;
    private bool _dirty;
    private bool _dragging;
    private float _heldRotate;

    public GardenLooksMenu(
        CharacterCreatorController creator,
        LooksEdit edit,
        string id = "looks_menu",
        Action<float>? onOrbit = null,
        Action<CharGenZoomMode>? onZoom = null,
        Action<float, float>? onHeadDrag = null)
    {
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _edit = edit;
        _id = string.IsNullOrWhiteSpace(id) ? "looks_menu" : id;
        _onOrbit = onOrbit;
        _onZoom = onZoom;
        _onHeadDrag = onHeadDrag;
        _tabs = TabsFor(edit);
        _tab = _tabs[0];
        ProcessMode = ProcessModeEnum.Always;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;
        BuildLayout();
    }

    public override string Id => _id;

    public override bool IsModal => true;

    public override bool CloseOnBack => false;

    public override bool RouteMouseToGui => true;

    private static List<LooksTab> TabsFor(LooksEdit edit) => edit switch
    {
        LooksEdit.Haircut => new() { LooksTab.Hair, LooksTab.Camera },
        LooksEdit.BodyMod => new() { LooksTab.Face, LooksTab.Extras, LooksTab.Body, LooksTab.Camera },
        _ => new() { LooksTab.Presets, LooksTab.Face, LooksTab.Hair, LooksTab.Extras, LooksTab.Body, LooksTab.Camera },
    };

    public override void _EnterTree()
    {
        _creator.Changed += OnCreatorChanged;
        _creator.Finished += OnCreatorFinished;
        GardenMenuTheme.ThemeChanged += OnThemeChanged;
    }

    public override void _ExitTree()
    {
        _creator.Changed -= OnCreatorChanged;
        _creator.Finished -= OnCreatorFinished;
        GardenMenuTheme.ThemeChanged -= OnThemeChanged;
        _creator.EnsureInputLayerPopped();
    }

    private void OnThemeChanged()
    {
        if (!IsInstanceValid(this)) return;
        ApplyChromeTheme();
        _dirty = true;
    }

    private void ApplyChromeTheme()
    {
        _brandLabel.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        _accentRule.Color = GardenMenuTheme.Accent;
        _ui.StyleLineEdit(_nameEdit);
        foreach (var button in new[] { _undoButton, _redoButton })
            GardenMenuTheme.StyleActionButton(button);
        GardenMenuTheme.StyleActionButton(_compareButton, emphasized: _creator.IsComparing);
        if (_sexButton is not null) GardenMenuTheme.StyleActionButton(_sexButton);
        if (_resetButton is not null) GardenMenuTheme.StyleActionButton(_resetButton);
        if (_randomButton is not null) GardenMenuTheme.StyleActionButton(_randomButton);
        if (_cancelButton is not null) GardenMenuTheme.StyleActionButton(_cancelButton, danger: true);
        if (_doneButton is not null) GardenMenuTheme.StyleActionButton(_doneButton, emphasized: true);
    }

    private void OnCreatorFinished(bool _)
    {
        if (!IsInstanceValid(this)) return;
        (GetParent() as MenuHost)?.Stack.Remove(this);
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Rebuild();
        GrabFocus();
        NoteFaceMode();
    }

    private void NoteFaceMode()
    {
        if (_tab == LooksTab.Face)
            PapyrusRuntime.Find(this)?.PlayerSession.Raise("LooksMenuFaceModeEntered");
    }

    public override void OnOpened() => GrabFocus();

    public override void OnUncovered() => GrabFocus();

    public override void _Process(double delta)
    {
        if (_heldRotate != 0f)
            _onOrbit?.Invoke(_heldRotate * KeyRotateSpeed * (float)delta);
        if (_dirty)
            Rebuild();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationFocusExit || what == NotificationWMWindowFocusOut)
            _heldRotate = 0f;
    }

    private LineEdit? FocusedEdit =>
        GetViewport()?.GuiGetFocusOwner() is LineEdit edit && IsAncestorOf(edit) ? edit : null;

    public override bool HandleAction(MenuInputAction action)
    {
        if (FocusedEdit is not null)
        {
            if (action == MenuInputAction.Back)
                BlurEdit();
            return true;
        }
        if (action == MenuInputAction.Back)
            CancelOrBlur();
        else if (action == MenuInputAction.Left)
            _onOrbit?.Invoke(-StepRotate);
        else if (action == MenuInputAction.Right)
            _onOrbit?.Invoke(StepRotate);
        else if (action == MenuInputAction.TabPrev)
            CycleTab(-1);
        else if (action == MenuInputAction.TabNext)
            CycleTab(1);
        else if (action == MenuInputAction.PageUp)
            StepZoom(-1);
        else if (action == MenuInputAction.PageDown)
            StepZoom(1);
        else if (action == MenuInputAction.Sort)
            _creator.TryConfirm();
        else
            return false;
        return true;
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventKey key)
        {
            HandleKey(key);
        }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown, Pressed: true } wheel)
        {
            StepZoom(wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
            AcceptEvent();
        }
        else if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } click)
        {
            if (click.Pressed)
                BlurEdit();
            _dragging = click.Pressed;
            AcceptEvent();
        }
        else if (input is InputEventMouseMotion motion && _dragging)
        {
            if ((motion.ButtonMask & MouseButtonMask.Right) != 0 && _tab != LooksTab.Body)
                _onHeadDrag?.Invoke((float)motion.Relative.X, (float)motion.Relative.Y);
            else
                _onOrbit?.Invoke((float)(motion.Relative.X * CharGenCamera.DragSensitivity * 1.4f));
            AcceptEvent();
        }
    }

    private void HandleKey(InputEventKey key)
    {
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (FocusedEdit is not null)
        {
            if (code == Key.Escape && key.Pressed && !key.Echo)
            {
                BlurEdit();
                AcceptEvent();
            }
            return;
        }
        if (HandleHistoryKey(key, code) || HandleRotateKey(key, code) || HandlePressedKey(key, code))
            AcceptEvent();
    }

    private bool HandlePressedKey(InputEventKey key, Key code) =>
        key.Pressed && !key.Echo && !HasModifier(key) && (HandleMenuKey(code) || HandleLookKey(code));

    private static bool HasModifier(InputEventKey key) => key.CtrlPressed || key.AltPressed;

    private bool HandleHistoryKey(InputEventKey key, Key code)
    {
        if (!key.CtrlPressed || !key.Pressed || code is not (Key.Z or Key.Y))
            return false;
        if (code == Key.Y || key.ShiftPressed) _creator.Redo();
        else _creator.Undo();
        return true;
    }

    private bool HandleRotateKey(InputEventKey key, Key code)
    {
        if (HasModifier(key) || code is not (Key.A or Key.Left or Key.D or Key.Right))
            return false;
        var dir = code is Key.A or Key.Left ? -1f : 1f;
        if (key.Pressed)
            _heldRotate = dir;
        else if (Mathf.Sign(_heldRotate) == dir)
            _heldRotate = 0f;
        return true;
    }

    private bool HandleMenuKey(Key code)
    {
        if (code == Key.Escape)
            _creator.Cancel();
        else if (code is Key.Enter or Key.KpEnter)
            _creator.TryConfirm();
        else if (code is Key.Q or Key.Pageup)
            CycleTab(-1);
        else if (code is Key.E or Key.Pagedown or Key.Tab)
            CycleTab(1);
        else if (code is >= Key.Key1 and <= Key.Key6)
        {
            var index = (int)(code - Key.Key1);
            if (index < _tabs.Count) SelectTab(_tabs[index]);
        }
        else
            return false;
        return true;
    }

    private bool HandleLookKey(Key code)
    {
        if (code == Key.X && _creator.AllowSexSwap && _edit == LooksEdit.CharGen)
            _creator.SetSex(_creator.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female);
        else if (code == Key.R)
        {
            if (_edit != LooksEdit.Haircut) _creator.Randomize();
        }
        else if (code == Key.C)
            _creator.SetComparing(!_creator.IsComparing);
        else if (code is Key.W or Key.Up)
            StepZoom(-1);
        else if (code is Key.S or Key.Down)
            StepZoom(1);
        else
            return false;
        return true;
    }

    private void CancelOrBlur()
    {
        if (FocusedEdit is not null)
            BlurEdit();
        else
            _creator.Cancel();
    }

    private void Unfocused(Action change)
    {
        BlurEdit();
        change();
    }

    private void BlurEdit()
    {
        if (FocusedEdit is not { } edit) return;
        edit.ReleaseFocus();
        _creator.EndGesture();
        GrabFocus();
    }

    private void OnCreatorChanged()
    {
        if (_suppress > 0)
        {
            SyncHeader();
            return;
        }
        _dirty = true;
    }

    private void Apply(Action change)
    {
        _suppress++;
        try { change(); }
        finally { _suppress--; }
        SyncHeader();
    }

    private void BuildLayout()
    {
        var font = SwfStageView.FontFor("$MAIN_Font", true);
        _ui = new LooksMenuWidgets(font, Apply, _creator.EndGesture);
        _facePanel = new LooksFacePanel(_creator, _ui);

        var scrim = GardenMenuTheme.CreateLeftGradientScrim();
        AddChild(scrim);
        scrim.AnchorRight = 0.46f;
        scrim.AnchorBottom = 1f;

        var panel = new PanelContainer { Name = "LooksPanel", MouseFilter = MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            GardenMenuTheme.SurfaceBase, GardenMenuTheme.HairlineStrong, 1, 0, 22, 18));
        AddChild(panel);
        panel.AnchorBottom = 1f;
        panel.OffsetLeft = 36f;
        panel.OffsetRight = 476f;
        panel.OffsetTop = 32f;
        panel.OffsetBottom = -32f;

        var column = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        column.AddThemeConstantOverride("separation", 10);
        panel.AddChild(column);

        _brandLabel = _ui.MakeLabel("GARDEN ENGINE", 12, GardenMenuTheme.Accent);
        column.AddChild(_brandLabel);
        column.AddChild(_ui.MakeLabel(HeadingFor(_edit), 30, GardenMenuTheme.Ivory, SwfStageView.FontFor("$MAIN_Font_Bold", true)));
        _accentRule = new ColorRect
        {
            Color = GardenMenuTheme.Accent,
            CustomMinimumSize = new Vector2(88f, 2f),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        column.AddChild(_accentRule);

        var nameRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        nameRow.AddThemeConstantOverride("separation", 10);
        nameRow.AddChild(_ui.MakeLabel("NAME", 12, GardenMenuTheme.Stone));
        _nameEdit = new LineEdit { Text = _creator.PlayerName, MaxLength = 26, PlaceholderText = "Name...", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _ui.StyleLineEdit(_nameEdit);
        _nameEdit.TextChanged += text => Apply(() => _creator.SetPlayerName(text));
        _nameEdit.TextSubmitted += _ => BlurEdit();
        nameRow.AddChild(_nameEdit);
        if (_creator.AllowSexSwap && _edit == LooksEdit.CharGen)
        {
            _sexButton = _ui.MakeButton(string.Empty, () => Unfocused(() => _creator.SetSex(_creator.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female)), minWidth: 104);
            nameRow.AddChild(_sexButton);
        }
        column.AddChild(nameRow);

        var tabRow = new GridContainer
        {
            Columns = LooksMenuTabLayout.ColumnsFor(_tabs.Count),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        tabRow.AddThemeConstantOverride("h_separation", 6);
        tabRow.AddThemeConstantOverride("v_separation", 6);
        foreach (var tab in _tabs)
        {
            var captured = tab;
            var button = _ui.MakeButton(TabTitles[tab], () => SelectTab(captured), clipText: false);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _tabButtons[tab] = button;
            tabRow.AddChild(button);
        }
        column.AddChild(tabRow);

        _scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            MouseFilter = MouseFilterEnum.Pass,
        };
        _content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        _content.AddThemeConstantOverride("separation", 12);
        _scroll.AddChild(_content);
        column.AddChild(_scroll);

        _status = _ui.MakeLabel(string.Empty, 13, GardenMenuTheme.DangerCoral);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.Visible = false;
        column.AddChild(_status);

        var history = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        history.AddThemeConstantOverride("separation", 8);
        _undoButton = _ui.MakeButton("UNDO", () => Unfocused(() => _creator.Undo()));
        _redoButton = _ui.MakeButton("REDO", () => Unfocused(() => _creator.Redo()));
        _compareButton = _ui.MakeButton("COMPARE", () => _creator.SetComparing(!_creator.IsComparing));
        foreach (var button in new[] { _undoButton, _redoButton, _compareButton })
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            history.AddChild(button);
        }
        column.AddChild(history);

        var footer = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        footer.AddThemeConstantOverride("separation", 8);
        _resetButton = _ui.MakeButton("RESET", () => Unfocused(_creator.ResetToOpening), minWidth: 70);
        footer.AddChild(_resetButton);
        if (_edit != LooksEdit.Haircut)
        {
            _randomButton = _ui.MakeButton("RANDOM", () => _creator.Randomize(), minWidth: 84);
            footer.AddChild(_randomButton);
        }
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _cancelButton = _ui.MakeButton("CANCEL", () => _creator.Cancel(), minWidth: 84, danger: true);
        footer.AddChild(_cancelButton);
        _doneButton = _ui.MakeButton("DONE", () => _creator.TryConfirm(), minWidth: 84, emphasized: true);
        footer.AddChild(_doneButton);
        column.AddChild(footer);

        var hint = _ui.MakeLabel("A / D  ROTATE     WHEEL  ZOOM     Q / E  TAB     CTRL+Z / Y  UNDO, REDO     C  COMPARE     ENTER  DONE     ESC  CANCEL", 11, GardenMenuTheme.Stone);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        column.AddChild(hint);
    }

    private static string HeadingFor(LooksEdit edit) => edit switch
    {
        LooksEdit.Haircut => "BARBER",
        LooksEdit.BodyMod => "APPEARANCE",
        _ => "CHARACTER",
    };

    private void SelectTab(LooksTab tab)
    {
        if (_tab == tab) return;
        _tab = tab;
        _dirty = true;
        _scroll.ScrollVertical = 0;
        NoteFaceMode();
    }

    private void CycleTab(int step)
    {
        var index = _tabs.IndexOf(_tab);
        SelectTab(_tabs[((index + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);
    }

    private void StepZoom(int step)
    {
        var next = (CharGenZoomMode)Math.Clamp((int)_creator.ZoomMode + step, (int)CharGenZoomMode.CloseUp, (int)CharGenZoomMode.Body);
        SetZoom(next);
    }

    private void SetZoom(CharGenZoomMode mode)
    {
        if (mode == _creator.ZoomMode) return;
        _creator.SetZoom(mode);
        _onZoom?.Invoke(mode);
    }

    private void SyncHeader()
    {
        if (!_nameEdit.HasFocus() && _nameEdit.Text != _creator.PlayerName)
            _nameEdit.Text = _creator.PlayerName;
        if (_sexButton is not null)
            _sexButton.Text = _creator.IsFemale ? "SEX: FEMALE" : "SEX: MALE";
        _undoButton.Disabled = !_creator.CanUndo;
        _redoButton.Disabled = !_creator.CanRedo;
        var compareText = _creator.IsComparing ? "SHOWING BEFORE" : "COMPARE";
        if (_compareButton.Text != compareText)
        {
            _compareButton.Text = compareText;
            GardenMenuTheme.StyleActionButton(_compareButton, emphasized: _creator.IsComparing);
        }
        _status.Text = _creator.StatusMessage;
        _status.Visible = !string.IsNullOrWhiteSpace(_creator.StatusMessage);
    }

    private void Rebuild()
    {
        _dirty = false;
        if (FocusedEdit is { } edit && _content.IsAncestorOf(edit))
            BlurEdit();
        foreach (var child in _content.GetChildren())
        {
            _content.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var (tab, button) in _tabButtons)
            GardenMenuTheme.StyleActionButton(button, emphasized: tab == _tab);
        SyncHeader();
        if (_tab == LooksTab.Presets) BuildPresets();
        else if (_tab == LooksTab.Face) _facePanel.Build(_content);
        else if (_tab == LooksTab.Hair) BuildHair();
        else if (_tab == LooksTab.Extras) BuildExtras();
        else if (_tab == LooksTab.Body) BuildBody();
        else if (_tab == LooksTab.Camera) BuildCamera();
    }

    private void BuildPresets()
    {
        var presets = _creator.Catalog.PresetsFor(_creator.SelectedSex);
        if (presets.Count == 0)
        {
            _ui.AddNote(_content, "No presets are available for this character.");
            return;
        }
        _ui.AddHeading(_content, "FACE PRESET");
        foreach (var preset in presets)
        {
            var captured = preset;
            var selected = string.Equals(preset.Id, _creator.SelectedPresetId, StringComparison.OrdinalIgnoreCase);
            var button = _ui.MakeButton(preset.Label, () => _creator.SelectPreset(captured.Id), emphasized: selected);
            button.Alignment = HorizontalAlignment.Left;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _content.AddChild(button);
        }
    }

    private void BuildHair()
    {
        var catalog = _creator.Catalog;
        var sex = _creator.SelectedSex;
        AddPartStepper("HAIRSTYLE", catalog.HairstylesFor(sex), _creator.SelectedHairFormKey, _creator.IsHairCleared, key =>
        {
            _creator.SelectHair(key);
            FeaturePicked?.Invoke(HairFeature);
        });
        if (_edit != LooksEdit.Haircut || catalog.EyebrowsFor(sex).Count > 0)
            AddPartStepper("EYEBROWS", catalog.EyebrowsFor(sex), _creator.SelectedEyebrowFormKey, _creator.AreEyebrowsCleared, key => _creator.SelectEyebrows(key));
        if (!_creator.IsFemale)
            AddPartStepper("FACIAL HAIR", catalog.FacialHairFor(sex), _creator.SelectedFacialHairFormKey, _creator.IsFacialHairCleared, key =>
            {
                _creator.SelectFacialHair(key);
                FeaturePicked?.Invoke(BeardFeature);
            });
        _ui.AddSwatches(_content, "HAIR COLOR", catalog.HairColors, _creator.SelectedHairColorFormKey, key => _creator.SelectHairColor(key));
        if (!_creator.IsFemale)
        {
            var beardColors = catalog.HairColors.Count > 0 ? catalog.HairColors : catalog.TintColors;
            if (beardColors.Count > 0)
                _ui.AddSwatches(_content, "FACIAL HAIR COLOR", beardColors, _creator.SelectedFacialHairColorFormKey ?? _creator.SelectedHairColorFormKey, key => _creator.SelectFacialHairColor(key));
        }
    }

    private void BuildExtras()
    {
        var catalog = _creator.Catalog;
        var category = _creator.ActiveExtraCategory;
        _ui.AddHeading(_content, "CATEGORY");
        var categories = _ui.AddFlow(_content, 6);
        foreach (var candidate in Enum.GetValues<CharGenExtraCategory>())
        {
            var captured = candidate;
            categories.AddChild(_ui.MakeButton(ExtraTitles[candidate], () => _creator.SetExtraCategory(captured), emphasized: candidate == category, minWidth: 74));
        }

        var options = catalog.ExtrasFor(category, _creator.SelectedSex);
        if (options.Count == 0)
        {
            _ui.AddNote(_content, "No options in this category.");
            return;
        }
        var active = _creator.GetExtras(category);
        var activeIds = active.Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = options.Where(o => !activeIds.Contains(o.Id)).ToList();
        if (available.Count > 0)
        {
            var labels = new List<string> { "SELECT..." };
            labels.AddRange(available.Select(o => o.Name));
            _ui.AddStepper(_content, "ADD " + ExtraTitles[category], labels, 0, index =>
            {
                if (index > 0)
                    _creator.SetExtraLayer(category, available[index - 1].Id, null, 1f);
            });
        }
        foreach (var layer in active)
        {
            var layerId = layer.Id;
            var label = options.FirstOrDefault(o => string.Equals(o.Id, layerId, StringComparison.OrdinalIgnoreCase))?.Name ?? layerId;
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddThemeConstantOverride("separation", 6);
            var title = _ui.MakeLabel(label.ToUpperInvariant(), 12, GardenMenuTheme.Ivory);
            title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            row.AddChild(title);
            row.AddChild(_ui.MakeButton("REMOVE", () => _creator.SetExtraLayer(category, layerId, null, 0f), minWidth: 72, danger: true));
            _content.AddChild(row);
            _ui.AddSlider(_content, "OPACITY", layer.Opacity, (0.05f, 1f), value =>
            {
                if (_creator.GetExtraLayer(category, layerId) is { } current)
                    _creator.SetExtraLayer(category, layerId, current.ColorFormKey, value);
            });
            _ui.AddSwatches(_content, "COLOR", catalog.TintColors, layer.ColorFormKey, key =>
            {
                if (_creator.GetExtraLayer(category, layerId) is { } current)
                    _creator.SetExtraLayer(category, layerId, key, current.Opacity);
            });
        }
        if (active.Count > 0)
            _content.AddChild(_ui.MakeButton("CLEAR " + ExtraTitles[category], () => _creator.ClearExtraCategory(category), danger: true));
        _content.AddChild(_ui.MakeButton("CLEAR ALL EXTRAS", () => _creator.ClearAllExtras(), danger: true));
    }

    private void BuildBody()
    {
        _ui.AddHeading(_content, "BODY TYPE");
        var weights = _creator.BodyWeights;
        var readout = _ui.MakeLabel(WeightText(weights), 13, GardenMenuTheme.Ivory);
        var triangle = new GardenBodyTriangle { Weights = weights, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        triangle.WeightsChanged += next =>
        {
            Apply(() => _creator.SetBodyWeights(next));
            readout.Text = WeightText(_creator.BodyWeights);
            triangle.Weights = _creator.BodyWeights;
        };
        triangle.DragEnded += _creator.EndGesture;
        _content.AddChild(triangle);
        _content.AddChild(readout);
        _ui.AddNote(_content, "Drag inside the triangle to blend thin, muscular and large.");
    }

    private static string WeightText(BodyWeights w) =>
        $"THIN {w.Thin * 100f:0}%    MUSCULAR {w.Muscular * 100f:0}%    LARGE {w.Large * 100f:0}%";

    private void BuildCamera()
    {
        _ui.AddHeading(_content, "FRAMING");
        var zoomRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        zoomRow.AddThemeConstantOverride("separation", 6);
        foreach (var mode in Enum.GetValues<CharGenZoomMode>())
        {
            var captured = mode;
            var button = _ui.MakeButton(ZoomTitles[mode], () => { SetZoom(captured); Rebuild(); }, emphasized: mode == _creator.ZoomMode);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            zoomRow.AddChild(button);
        }
        _content.AddChild(zoomRow);

        _ui.AddHeading(_content, "TURN");
        var turnRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        turnRow.AddThemeConstantOverride("separation", 6);
        var left = _ui.MakeButton("< LEFT", () => _onOrbit?.Invoke(-StepRotate * 2f));
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var right = _ui.MakeButton("RIGHT >", () => _onOrbit?.Invoke(StepRotate * 2f));
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        turnRow.AddChild(left);
        turnRow.AddChild(right);
        _content.AddChild(turnRow);
        _ui.AddNote(_content, "Drag on the mirror view to turn the character. Use the mouse wheel to zoom.");
    }

    private void AddPartStepper(string title, IReadOnlyList<CharGenHeadPartOption> parts, string? selectedKey, bool isCleared, Action<string?> pick)
    {
        if (parts.Count == 0) return;
        var labels = new List<string> { isCleared ? "NONE" : "DEFAULT" };
        labels.AddRange(parts.Select(part => part.Name));
        var selected = string.IsNullOrWhiteSpace(selectedKey)
            ? 0
            : parts.ToList().FindIndex(part => string.Equals(part.FormKey, selectedKey, StringComparison.OrdinalIgnoreCase)) + 1;
        _ui.AddStepper(_content, title, labels, Math.Max(0, selected), index => pick(index <= 0 ? null : parts[index - 1].FormKey));
    }
}
