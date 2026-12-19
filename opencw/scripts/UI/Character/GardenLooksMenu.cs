using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Eye;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;

namespace OpenCommonwealth.UI.Character;

public sealed partial class GardenLooksMenu : MenuView
{
    private enum LooksTab { Presets, Face, Hair, Extras, Body, Camera }

    private const int EyeFeature = 1;
    private const int HairFeature = 4;
    private const int BeardFeature = 5;

    internal static Action<int>? FeaturePicked;

    private const float KeyRotateSpeed = 1.8f;
    private const float StepRotate = 0.25f;
    private const int MaxSwatches = 160;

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

    private static ImageTexture? _grabber;
    private static int _grabberThemeVersion = -1;

    private readonly CharacterCreatorController _creator;
    private readonly LooksEdit _edit;
    private readonly string _id;
    private readonly Action<float>? _onOrbit;
    private readonly Action<CharGenZoomMode>? _onZoom;
    private readonly Action<float, float>? _onHeadDrag;
    private readonly List<LooksTab> _tabs;
    private readonly Dictionary<LooksTab, Button> _tabButtons = new();

    private LooksTab _tab;
    private VBoxContainer _content = null!;
    private ScrollContainer _scroll = null!;
    private Label _brandLabel = null!;
    private ColorRect _accentRule = null!;
    private Button? _resetButton;
    private Button? _randomButton;
    private Button? _cancelButton;
    private Button? _doneButton;
    private LineEdit _nameEdit = null!;
    private Label _status = null!;
    private Button? _sexButton;
    private Font? _font;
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
        StyleLineEdit(_nameEdit);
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

    public override bool HandleAction(MenuInputAction action)
    {
        if (_nameEdit.HasFocus())
        {
            if (action == MenuInputAction.Back)
                BlurName();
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
            if (click.Pressed && _nameEdit.HasFocus())
                BlurName();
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
        if (key.CtrlPressed || key.AltPressed)
            return;
        if (_nameEdit.HasFocus())
        {
            if (code == Key.Escape && key.Pressed && !key.Echo)
            {
                BlurName();
                AcceptEvent();
            }
            return;
        }
        if (code is Key.A or Key.Left or Key.D or Key.Right)
        {
            var dir = code is Key.A or Key.Left ? -1f : 1f;
            if (key.Pressed)
                _heldRotate = dir;
            else if (Mathf.Sign(_heldRotate) == dir)
                _heldRotate = 0f;
            AcceptEvent();
            return;
        }
        if (!key.Pressed || key.Echo)
            return;
        var handled = true;
        if (code == Key.Escape)
            _creator.Cancel();
        else if (code is Key.Enter or Key.KpEnter)
            _creator.TryConfirm();
        else if (code is Key.Q or Key.Pageup)
            CycleTab(-1);
        else if (code is Key.E or Key.Pagedown or Key.Tab)
            CycleTab(1);
        else if (code == Key.X && _creator.AllowSexSwap && _edit == LooksEdit.CharGen)
            _creator.SetSex(_creator.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female);
        else if (code == Key.R)
        {
            if (_edit != LooksEdit.Haircut) _creator.Randomize();
        }
        else if (code is Key.W or Key.Up)
            StepZoom(-1);
        else if (code is Key.S or Key.Down)
            StepZoom(1);
        else if (code is >= Key.Key1 and <= Key.Key6)
        {
            var index = (int)(code - Key.Key1);
            if (index < _tabs.Count) SelectTab(_tabs[index]);
        }
        else
            handled = false;
        if (handled)
            AcceptEvent();
    }

    private void CancelOrBlur()
    {
        if (_nameEdit.HasFocus())
            BlurName();
        else
            _creator.Cancel();
    }

    private void BlurName()
    {
        _nameEdit.ReleaseFocus();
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
        _font = SwfStageView.FontFor("$MAIN_Font", true);
        var boldFont = SwfStageView.FontFor("$MAIN_Font_Bold", true) ?? _font;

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

        _brandLabel = MakeLabel("GARDEN ENGINE", 12, GardenMenuTheme.Accent, _font);
        column.AddChild(_brandLabel);
        column.AddChild(MakeLabel(HeadingFor(_edit), 30, GardenMenuTheme.Ivory, boldFont));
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
        nameRow.AddChild(MakeLabel("NAME", 12, GardenMenuTheme.Stone, _font));
        _nameEdit = new LineEdit { Text = _creator.PlayerName, MaxLength = 26, PlaceholderText = "Name...", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        StyleLineEdit(_nameEdit);
        _nameEdit.TextChanged += text => Apply(() => _creator.SetPlayerName(text));
        _nameEdit.TextSubmitted += _ => BlurName();
        nameRow.AddChild(_nameEdit);
        if (_creator.AllowSexSwap && _edit == LooksEdit.CharGen)
        {
            _sexButton = MakeButton(string.Empty, () => _creator.SetSex(_creator.IsFemale ? CharGenDefaults.Male : CharGenDefaults.Female), minWidth: 104);
            nameRow.AddChild(_sexButton);
        }
        column.AddChild(nameRow);

        var tabRow = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        tabRow.AddThemeConstantOverride("h_separation", 6);
        tabRow.AddThemeConstantOverride("v_separation", 6);
        foreach (var tab in _tabs)
        {
            var captured = tab;
            var button = MakeButton(TabTitles[tab], () => SelectTab(captured), minWidth: 62);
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

        _status = MakeLabel(string.Empty, 13, GardenMenuTheme.DangerCoral, _font);
        _status.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _status.Visible = false;
        column.AddChild(_status);

        var footer = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        footer.AddThemeConstantOverride("separation", 8);
        _resetButton = MakeButton("RESET", () => _creator.ResetToOpening(), minWidth: 70);
        footer.AddChild(_resetButton);
        if (_edit != LooksEdit.Haircut)
        {
            _randomButton = MakeButton("RANDOM", () => _creator.Randomize(), minWidth: 84);
            footer.AddChild(_randomButton);
        }
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        _cancelButton = MakeButton("CANCEL", () => _creator.Cancel(), minWidth: 84, danger: true);
        footer.AddChild(_cancelButton);
        _doneButton = MakeButton("DONE", () => _creator.TryConfirm(), minWidth: 84, emphasized: true);
        footer.AddChild(_doneButton);
        column.AddChild(footer);

        var hint = MakeLabel("A / D  ROTATE     WHEEL  ZOOM     Q / E  TAB     ENTER  DONE     ESC  CANCEL", 11, GardenMenuTheme.Stone, _font);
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
        _status.Text = _creator.StatusMessage;
        _status.Visible = !string.IsNullOrWhiteSpace(_creator.StatusMessage);
    }

    private void Rebuild()
    {
        _dirty = false;
        foreach (var child in _content.GetChildren())
        {
            _content.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var (tab, button) in _tabButtons)
            GardenMenuTheme.StyleActionButton(button, emphasized: tab == _tab);
        SyncHeader();
        if (_tab == LooksTab.Presets) BuildPresets();
        else if (_tab == LooksTab.Face) BuildFace();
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
            AddNote("No presets are available for this character.");
            return;
        }
        AddHeading("FACE PRESET");
        foreach (var preset in presets)
        {
            var captured = preset;
            var selected = string.Equals(preset.Id, _creator.SelectedPresetId, StringComparison.OrdinalIgnoreCase);
            var button = MakeButton(preset.Label, () => _creator.SelectPreset(captured.Id), emphasized: selected);
            button.Alignment = HorizontalAlignment.Left;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _content.AddChild(button);
        }
    }

    private void BuildFace()
    {
        var catalog = _creator.Catalog;
        var region = _creator.ActiveFaceRegion;
        AddHeading("REGION");
        var regions = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        regions.AddThemeConstantOverride("h_separation", 6);
        regions.AddThemeConstantOverride("v_separation", 6);
        foreach (var candidate in Enum.GetValues<FaceMorphRegion>())
        {
            var captured = candidate;
            regions.AddChild(MakeButton(RegionName(candidate), () =>
            {
                _creator.SetFaceRegion(captured);
                FeaturePicked?.Invoke(FeatureOf(captured));
            }, emphasized: candidate == region, minWidth: 64));
        }
        _content.AddChild(regions);

        var morph = _creator.GetFaceMorph(region);
        var types = catalog.TypesFor(region);
        if (types.Count > 0)
        {
            AddStepper("SHAPE", types.ToList(), Math.Clamp(morph.TypeIndex, 0, types.Count - 1), index =>
            {
                var current = _creator.GetFaceMorph(region);
                _creator.SetFaceMorph(region, index, current.Position, current.Scale, current.Angle);
            });
        }
        AddSlider("POSITION", morph.Position, -1f, 1f, value =>
        {
            var current = _creator.GetFaceMorph(region);
            _creator.SetFaceMorph(region, current.TypeIndex, value, current.Scale, current.Angle);
        });
        AddSlider("SCALE", morph.Scale, -1f, 1f, value =>
        {
            var current = _creator.GetFaceMorph(region);
            _creator.SetFaceMorph(region, current.TypeIndex, current.Position, value, current.Angle);
        });
        AddSlider("ANGLE", morph.Angle, -1f, 1f, value =>
        {
            var current = _creator.GetFaceMorph(region);
            _creator.SetFaceMorph(region, current.TypeIndex, current.Position, current.Scale, value);
        });
        _content.AddChild(MakeButton("RESET " + RegionName(region), () => _creator.ResetFaceRegion(region)));

        if (catalog.SkinTones.Count > 0)
            AddSwatches("SKIN TONE", catalog.SkinTones, _creator.SelectedSkinToneFormKey, key => _creator.SelectSkinTone(key));

        var eyeKeys = EyeAppearanceConfig.Presets.Keys.ToList();
        if (eyeKeys.Count > 0)
        {
            var eyeLabels = eyeKeys.Select(FormatPresetLabel).ToList();
            var currentEye = string.IsNullOrWhiteSpace(_creator.SelectedEyePresetId)
                ? 0
                : Math.Max(0, eyeKeys.FindIndex(k => string.Equals(k, _creator.SelectedEyePresetId, StringComparison.OrdinalIgnoreCase)));
            AddStepper("EYE COLOR", eyeLabels, currentEye, idx =>
            {
                _creator.SetEyePreset(idx == 0 ? null : eyeKeys[idx]);
                FeaturePicked?.Invoke(EyeFeature);
            });
        }

        var sculptNote = MakeLabel("Skin tone, eye color and facial sculpt morphs apply live to the head mesh and save with your character.", 12, GardenMenuTheme.Stone, _font);
        sculptNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _content.AddChild(sculptNote);
    }

    private static int FeatureOf(FaceMorphRegion region) => region switch
    {
        FaceMorphRegion.Eyes => EyeFeature,
        FaceMorphRegion.Nose => 2,
        FaceMorphRegion.Mouth => 3,
        _ => 0,
    };

    private static string FormatPresetLabel(string id) =>
        string.Join(' ', id.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    private string RegionName(FaceMorphRegion region) =>
        _creator.Catalog.RegionNames.TryGetValue(region, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name.ToUpperInvariant()
            : region.ToString().ToUpperInvariant();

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
        AddSwatches("HAIR COLOR", catalog.HairColors, _creator.SelectedHairColorFormKey, key => _creator.SelectHairColor(key));
    }

    private void BuildExtras()
    {
        var catalog = _creator.Catalog;
        var category = _creator.ActiveExtraCategory;
        AddHeading("CATEGORY");
        var categories = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        categories.AddThemeConstantOverride("h_separation", 6);
        categories.AddThemeConstantOverride("v_separation", 6);
        foreach (var candidate in Enum.GetValues<CharGenExtraCategory>())
        {
            var captured = candidate;
            categories.AddChild(MakeButton(ExtraTitles[candidate], () => _creator.SetExtraCategory(captured), emphasized: candidate == category, minWidth: 74));
        }
        _content.AddChild(categories);

        var options = catalog.ExtrasFor(category, _creator.SelectedSex);
        if (options.Count == 0)
        {
            AddNote("No options in this category.");
            return;
        }
        var layer = _creator.GetExtra(category);
        var labels = new List<string> { "NONE" };
        labels.AddRange(options.Select(option => option.Name));
        var selected = layer is null ? 0 : options.ToList().FindIndex(o => string.Equals(o.Id, layer.Id, StringComparison.OrdinalIgnoreCase)) + 1;
        AddStepper(ExtraTitles[category], labels, Math.Max(0, selected), index =>
        {
            var current = _creator.GetExtra(category);
            if (index <= 0)
                _creator.SetExtra(category, null, null, 0f);
            else if (_creator.GetPresetExtra(category) is { } preset && string.Equals(preset.Id, options[index - 1].Id, StringComparison.OrdinalIgnoreCase))
                _creator.SetExtra(category, preset.Id, preset.ColorFormKey, preset.Opacity);
            else
                _creator.SetExtra(category, options[index - 1].Id, string.IsNullOrEmpty(current?.ColorFormKey) ? null : current.ColorFormKey, current?.Opacity ?? 1f);
        });
        if (layer is null)
            return;
        AddSlider("OPACITY", layer.Opacity, 0.05f, 1f, value =>
        {
            if (_creator.GetExtra(category) is { } current)
                _creator.SetExtra(category, current.Id, current.ColorFormKey, value);
        });
        AddSwatches("COLOR", catalog.TintColors, layer.ColorFormKey, key =>
        {
            if (_creator.GetExtra(category) is { } current)
                _creator.SetExtra(category, current.Id, key, current.Opacity);
        });
        _content.AddChild(MakeButton("CLEAR ALL EXTRAS", () => _creator.ClearAllExtras(), danger: true));
    }

    private void BuildBody()
    {
        AddHeading("BODY TYPE");
        var weights = _creator.BodyWeights;
        var readout = MakeLabel(WeightText(weights), 13, GardenMenuTheme.Ivory, _font);
        var triangle = new GardenBodyTriangle { Weights = weights, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        triangle.WeightsChanged += next =>
        {
            Apply(() => _creator.SetBodyWeights(next));
            readout.Text = WeightText(_creator.BodyWeights);
            triangle.Weights = _creator.BodyWeights;
        };
        _content.AddChild(triangle);
        _content.AddChild(readout);
        AddNote("Drag inside the triangle to blend thin, muscular and large.");
    }

    private static string WeightText(BodyWeights w) =>
        $"THIN {w.Thin * 100f:0}%    MUSCULAR {w.Muscular * 100f:0}%    LARGE {w.Large * 100f:0}%";

    private void BuildCamera()
    {
        AddHeading("FRAMING");
        var zoomRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        zoomRow.AddThemeConstantOverride("separation", 6);
        foreach (var mode in Enum.GetValues<CharGenZoomMode>())
        {
            var captured = mode;
            var button = MakeButton(ZoomTitles[mode], () => { SetZoom(captured); Rebuild(); }, emphasized: mode == _creator.ZoomMode);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            zoomRow.AddChild(button);
        }
        _content.AddChild(zoomRow);

        AddHeading("TURN");
        var turnRow = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        turnRow.AddThemeConstantOverride("separation", 6);
        var left = MakeButton("< LEFT", () => _onOrbit?.Invoke(-StepRotate * 2f));
        left.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var right = MakeButton("RIGHT >", () => _onOrbit?.Invoke(StepRotate * 2f));
        right.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        turnRow.AddChild(left);
        turnRow.AddChild(right);
        _content.AddChild(turnRow);
        AddNote("Drag on the mirror view to turn the character. Use the mouse wheel to zoom.");
    }

    private void AddHeading(string text) => _content.AddChild(MakeLabel(text, 12, GardenMenuTheme.Brass, _font));

    private void AddNote(string text)
    {
        var note = MakeLabel(text, 12, GardenMenuTheme.Stone, _font);
        note.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _content.AddChild(note);
    }

    private void AddPartStepper(string title, IReadOnlyList<CharGenHeadPartOption> parts, string? selectedKey, bool isCleared, Action<string?> pick)
    {
        if (parts.Count == 0) return;
        var labels = new List<string> { isCleared ? "NONE" : "DEFAULT" };
        labels.AddRange(parts.Select(part => part.Name));
        var selected = string.IsNullOrWhiteSpace(selectedKey)
            ? 0
            : parts.ToList().FindIndex(part => string.Equals(part.FormKey, selectedKey, StringComparison.OrdinalIgnoreCase)) + 1;
        AddStepper(title, labels, Math.Max(0, selected), index => pick(index <= 0 ? null : parts[index - 1].FormKey));
    }

    private void AddStepper(string title, IReadOnlyList<string> labels, int index, Action<int> pick)
    {
        if (labels.Count == 0) return;
        AddHeading(title);
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        row.AddChild(MakeButton("<", () => pick(((index - 1) % labels.Count + labels.Count) % labels.Count), minWidth: 36));
        var text = MakeLabel($"{labels[Math.Clamp(index, 0, labels.Count - 1)]}  ({index + 1}/{labels.Count})", 14, GardenMenuTheme.Ivory, _font);
        text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.ClipText = true;
        row.AddChild(text);
        row.AddChild(MakeButton(">", () => pick((index + 1) % labels.Count), minWidth: 36));
        _content.AddChild(row);
    }

    private void AddSwatches(string title, IReadOnlyList<CharGenColorSwatch> colors, string? selectedKey, Action<string> pick)
    {
        if (colors.Count == 0) return;
        AddHeading(title);
        var flow = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
        flow.AddThemeConstantOverride("h_separation", 5);
        flow.AddThemeConstantOverride("v_separation", 5);
        foreach (var swatch in colors.Take(MaxSwatches))
        {
            var captured = swatch;
            var selected = string.Equals(swatch.FormKey, selectedKey, StringComparison.OrdinalIgnoreCase);
            var button = new Button
            {
                CustomMinimumSize = new Vector2(26f, 26f),
                FocusMode = FocusModeEnum.None,
                TooltipText = swatch.Name,
            };
            foreach (var state in new[] { "normal", "hover", "pressed", "focus" })
                button.AddThemeStyleboxOverride(state, SwatchStyle(swatch, selected, state == "hover"));
            button.Pressed += () => pick(captured.FormKey);
            flow.AddChild(button);
        }
        _content.AddChild(flow);
    }

    private static StyleBoxFlat SwatchStyle(CharGenColorSwatch swatch, bool selected, bool hover)
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(swatch.R, swatch.G, swatch.B, 1f),
            BorderColor = selected ? GardenMenuTheme.Ivory : hover ? GardenMenuTheme.Brass : GardenMenuTheme.HairlineStrong,
        };
        style.SetBorderWidthAll(selected ? 3 : hover ? 2 : 1);
        style.SetCornerRadiusAll(3);
        return style;
    }

    private void AddSlider(string title, float value, float min, float max, Action<float> set)
    {
        var header = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        header.AddChild(MakeLabel(title, 12, GardenMenuTheme.Brass, _font));
        var readout = MakeLabel(value.ToString("0.00"), 12, GardenMenuTheme.Stone, _font);
        readout.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        readout.HorizontalAlignment = HorizontalAlignment.Right;
        header.AddChild(readout);
        _content.AddChild(header);

        var slider = new HSlider
        {
            MinValue = min,
            MaxValue = max,
            Step = 0.01,
            Value = value,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0f, 24f),
        };
        StyleSlider(slider);
        slider.ValueChanged += next =>
        {
            readout.Text = ((float)next).ToString("0.00");
            Apply(() => set((float)next));
        };
        _content.AddChild(slider);
    }

    private Label MakeLabel(string text, int size, Color color, Font? font)
    {
        var label = new Label { Text = text, MouseFilter = MouseFilterEnum.Ignore };
        if (font is not null)
            label.AddThemeFontOverride("font", font);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_shadow_color", GardenMenuTheme.Shadow);
        label.AddThemeConstantOverride("shadow_offset_x", 1);
        label.AddThemeConstantOverride("shadow_offset_y", 1);
        return label;
    }

    private Button MakeButton(string text, Action onPressed, bool emphasized = false, bool danger = false, int minWidth = 0)
    {
        var button = new Button
        {
            Text = text,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(minWidth, 32f),
            ClipText = true,
        };
        if (_font is not null)
            button.AddThemeFontOverride("font", _font);
        button.AddThemeFontSizeOverride("font_size", 13);
        GardenMenuTheme.StyleActionButton(button, emphasized, danger);
        button.Pressed += onPressed;
        return button;
    }

    private void StyleLineEdit(LineEdit edit)
    {
        if (_font is not null)
            edit.AddThemeFontOverride("font", _font);
        edit.AddThemeFontSizeOverride("font_size", 14);
        edit.AddThemeStyleboxOverride("normal", GardenMenuTheme.MakeActionButtonStyle(GardenMenuTheme.SurfaceElevated, GardenMenuTheme.HairlineStrong, 1, 10, 6));
        edit.AddThemeStyleboxOverride("focus", GardenMenuTheme.MakeActionButtonStyle(GardenMenuTheme.SurfaceRowSelected, GardenMenuTheme.Brass, 2, 10, 6));
        edit.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        edit.AddThemeColorOverride("font_placeholder_color", GardenMenuTheme.DisabledStone);
        edit.AddThemeColorOverride("caret_color", GardenMenuTheme.Brass);
        edit.AddThemeColorOverride("selection_color", GardenMenuTheme.BrassMuted);
    }

    private static void StyleSlider(HSlider slider)
    {
        var track = new StyleBoxFlat { BgColor = GardenMenuTheme.SurfaceRow, ContentMarginTop = 3f, ContentMarginBottom = 3f };
        track.SetCornerRadiusAll(2);
        var filled = new StyleBoxFlat { BgColor = GardenMenuTheme.BrassMuted, ContentMarginTop = 3f, ContentMarginBottom = 3f };
        filled.SetCornerRadiusAll(2);
        slider.AddThemeStyleboxOverride("slider", track);
        slider.AddThemeStyleboxOverride("grabber_area", filled);
        slider.AddThemeStyleboxOverride("grabber_area_highlight", filled);
        var grabber = BrassGrabber();
        slider.AddThemeIconOverride("grabber", grabber);
        slider.AddThemeIconOverride("grabber_highlight", grabber);
        slider.AddThemeIconOverride("grabber_disabled", grabber);
    }

    private static ImageTexture BrassGrabber()
    {
        var version = MenuThemePalette.Version;
        if (_grabber is not null && _grabberThemeVersion == version) return _grabber;
        _grabberThemeVersion = version;
        const int size = 18;
        using var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        var center = (size - 1) / 2f;
        var accent = GardenMenuTheme.Accent;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var distance = new Vector2(x - center, y - center).Length();
                if (distance <= 8f)
                    image.SetPixel(x, y, distance <= 3.5f ? GardenMenuTheme.Ivory : accent);
            }
        }
        return _grabber = ImageTexture.CreateFromImage(image);
    }
}
