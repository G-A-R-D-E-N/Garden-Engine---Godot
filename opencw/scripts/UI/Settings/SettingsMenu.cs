using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Graphics;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Settings;

public partial class SettingsMenu : MenuView
{
    private enum SettingsTab
    {
        Graphics,
        Display,
        Audio,
        Gameplay,
        Controls,
    }

    private sealed record NavRow(PanelContainer Card, Action<int>? Step, Action? Activate);

    private static readonly (SettingsTab Tab, string Title)[] Tabs =
    {
        (SettingsTab.Graphics, "GRAPHICS"),
        (SettingsTab.Display, "DISPLAY"),
        (SettingsTab.Audio, "AUDIO"),
        (SettingsTab.Gameplay, "GAMEPLAY"),
        (SettingsTab.Controls, "CONTROLS"),
    };

    private static readonly MenuHint[] StaticHints =
    {
        new(MenuInputAction.Back, "BACK"),
    };

    private readonly GameUI _ui;
    private readonly SettingsPageModel _page;
    private readonly bool _pause;
    private readonly Dictionary<SettingsTab, Button> _tabButtons = new();
    private readonly List<NavRow> _navRows = new();
    private readonly List<Label> _sectionHeaders = new();
    private readonly List<(Button Button, bool Emphasized)> _footerButtons = new();
    private Label? _breadcrumb;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _rowsBox = null!;
    private Label _captureBanner = null!;
    private PanelContainer _restartBanner = null!;
    private Label _restartLabel = null!;
    private Button _resetBindingsButton = null!;
    private SettingsTab _activeTab = SettingsTab.Graphics;
    private bool _showAdvancedGraphics;
    private Label? _qualityPresetValueLabel;
    private string? _rebindingAction;
    private ulong _rebindArmedFrame;
    private int _selectedRow;
    private int _hideToken;
    private Font? _uiFont;
    private Font? _boldFont;

    public SettingsMenu(GameUI ui, SettingsPageModel page, bool pause = false)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(page);
        _ui = ui;
        _page = page;
        _pause = pause;
        Name = "SettingsMenu";
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        ProcessMode = ProcessModeEnum.Always;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
    }

    public override string Id => "settings";

    public override bool IsModal => true;

    public override bool RouteMouseToGui => true;

    public override IReadOnlyList<MenuHint> Hints => StaticHints;

    public override bool HintsInArt => false;

    public override void SyncArtHints()
    {
    }

    public override void _EnterTree() => GardenMenuTheme.ThemeChanged += OnThemeChanged;

    public override void _ExitTree() => GardenMenuTheme.ThemeChanged -= OnThemeChanged;

    private void OnThemeChanged()
    {
        if (!IsInstanceValid(this)) return;
        _breadcrumb?.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        StyleTabButtons();
        UpdateRowFocus();
        foreach (var header in _sectionHeaders)
        {
            if (IsInstanceValid(header))
                header.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        }
        _footerButtons.RemoveAll(entry => !IsInstanceValid(entry.Button));
        foreach (var (button, emphasized) in _footerButtons)
        {
            if (IsInstanceValid(button))
                GardenMenuTheme.StyleActionButton(button, emphasized: emphasized);
        }
    }

    public override void _Ready()
    {
        _boldFont = SwfStageView.FontFor("$MAIN_Font_Bold", true);
        _uiFont = SwfStageView.FontFor("$MAIN_Font", true) ?? _boldFont;
        BuildLayout();
        SelectTab(_activeTab);
    }

    public override void OnOpened()
    {
        _hideToken = _ui.Hud.State.PushHidden();
        if (IsInsideTree())
            RebuildRows();
    }

    public override void OnClosed()
    {
        _rebindingAction = null;
        if (_hideToken != 0)
        {
            _ui.Hud.State.PopHidden(_hideToken);
            _hideToken = 0;
        }
        GameSettings.Save();
        _page.Settings.Apply();
        base.OnClosed();
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (_rebindingAction is not null)
        {
            if (action == MenuInputAction.Back)
            {
                _rebindingAction = null;
                MenuSounds.Play(this, MainMenuArt.CancelSound);
                UpdateCaptureBanner();
            }
            return true;
        }
        if (action == MenuInputAction.Back)
        {
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            return false;
        }
        if (action is MenuInputAction.Up or MenuInputAction.Down)
        {
            if (_navRows.Count == 0) return true;
            int step = action == MenuInputAction.Up ? -1 : 1;
            _selectedRow = (_selectedRow + step + _navRows.Count) % _navRows.Count;
            MenuSounds.Play(this, MainMenuArt.FocusSound);
            UpdateRowFocus();
            return true;
        }
        if (action is MenuInputAction.Left or MenuInputAction.Right)
        {
            int delta = action == MenuInputAction.Left ? -1 : 1;
            if (_selectedRow >= 0 && _selectedRow < _navRows.Count && _navRows[_selectedRow].Step is { } step)
            {
                step(delta);
                return true;
            }
            StepTab(delta);
            return true;
        }
        if (action is MenuInputAction.TabPrev or MenuInputAction.PageUp)
        {
            StepTab(-1);
            return true;
        }
        if (action is MenuInputAction.TabNext or MenuInputAction.PageDown)
        {
            StepTab(1);
            return true;
        }
        if (action == MenuInputAction.Accept)
        {
            if (_selectedRow >= 0 && _selectedRow < _navRows.Count && _navRows[_selectedRow].Activate is { } activate)
            {
                activate();
                return true;
            }
            return true;
        }
        return false;
    }

    public override void _Input(InputEvent input)
    {
        if (_rebindingAction is null)
            return;

        if (input is InputEventMouseButton wheel && IsWheelButton(wheel.ButtonIndex))
            return;

        if (input is InputEventMouseButton && Engine.GetProcessFrames() == _rebindArmedFrame)
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        InputEvent? accepted = input switch
        {
            InputEventKey { Pressed: true, Echo: false } key => key,
            InputEventMouseButton { Pressed: true } mouse => mouse,
            InputEventJoypadButton { Pressed: true } joy => joy,
            _ => null,
        };
        if (accepted is null)
            return;

        GetViewport().SetInputAsHandled();

        if (accepted is InputEventKey keyEv)
        {
            var code = keyEv.PhysicalKeycode != Key.None ? keyEv.PhysicalKeycode : keyEv.Keycode;
            if (code == Key.Escape)
            {
                _rebindingAction = null;
                MenuSounds.Play(this, MainMenuArt.CancelSound);
                UpdateCaptureBanner();
                return;
            }
            if (code == Key.None)
                return;
        }
        else if (accepted is InputEventJoypadButton { ButtonIndex: JoyButton.B })
        {
            _rebindingAction = null;
            MenuSounds.Play(this, MainMenuArt.CancelSound);
            UpdateCaptureBanner();
            return;
        }

        var before = KeyTexts();
        GameSettings.Rebind(_rebindingAction, accepted);
        GameSettings.Save();
        var rebound = accepted is InputEventJoypadButton ? null : _rebindingAction;
        _page.Keys.ImportLegacyKeyboard(KeyBindingLegacy.Normalize(KeyTexts().Where(kv =>
            KeyBindingInputMap.ActionNameFor(kv.Key) == rebound || before.GetValueOrDefault(kv.Key) != kv.Value)));
        _rebindingAction = null;
        MenuSounds.Play(this, MainMenuArt.OkSound);
        UpdateCaptureBanner();
        RebuildRows();
    }

    private static Dictionary<string, string> KeyTexts()
    {
        var texts = new Dictionary<string, string>();
        foreach (var action in DefaultBindableActions.All)
            if (GameSettings.KeyText(KeyBindingInputMap.ActionNameFor(action.Id)) is { } text)
                texts[action.Id] = text;
        return texts;
    }

    private static bool IsWheelButton(MouseButton button) => button is
        MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight;

    private void StartRebind(string actionName)
    {
        _rebindingAction = actionName;
        _rebindArmedFrame = Engine.GetProcessFrames();
        MenuSounds.Play(this, MainMenuArt.FocusSound);
        UpdateCaptureBanner();
    }

    private void BuildLayout()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var scrim = new ColorRect
        {
            Color = GardenMenuTheme.ScrimBackdrop,
            MouseFilter = MouseFilterEnum.Stop,
        };
        AddChild(scrim);
        scrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var frame = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(frame);
        frame.AnchorLeft = 0.04f;
        frame.AnchorRight = 0.96f;
        frame.AnchorTop = 0.05f;
        frame.AnchorBottom = 0.95f;
        frame.OffsetLeft = 0f;
        frame.OffsetRight = 0f;
        frame.OffsetTop = 0f;
        frame.OffsetBottom = 0f;

        var root = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        root.AddThemeConstantOverride("separation", 16);
        frame.AddChild(root);

        var topBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        topBar.AddThemeConstantOverride("separation", 16);
        root.AddChild(topBar);

        var headingStack = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        headingStack.AddThemeConstantOverride("separation", 4);
        topBar.AddChild(headingStack);

        var breadcrumb = new Label
        {
            Text = _pause ? "GARDEN ENGINE  /  PAUSED" : "GARDEN ENGINE",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        if (_uiFont is not null)
            breadcrumb.AddThemeFontOverride("font", _uiFont);
        breadcrumb.AddThemeFontSizeOverride("font_size", 12);
        breadcrumb.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        _breadcrumb = breadcrumb;
        headingStack.AddChild(breadcrumb);

        var title = new Label
        {
            Text = "SETTINGS",
            MouseFilter = MouseFilterEnum.Ignore,
        };
        if (_boldFont is not null)
            title.AddThemeFontOverride("font", _boldFont);
        title.AddThemeFontSizeOverride("font_size", 32);
        title.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        headingStack.AddChild(title);

        root.AddChild(new ColorRect
        {
            Color = GardenMenuTheme.HairlineStrong,
            CustomMinimumSize = new Vector2(0f, 1f),
            MouseFilter = MouseFilterEnum.Ignore,
        });

        var body = new HBoxContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        body.AddThemeConstantOverride("separation", 24);
        root.AddChild(body);

        var sidebarPanel = new PanelContainer
        {
            CustomMinimumSize = new Vector2(236f, 0f),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Stop,
        };
        sidebarPanel.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            GardenMenuTheme.SurfaceBase,
            GardenMenuTheme.Hairline,
            borderSize: 1,
            topAccentWidth: 2,
            marginH: 14,
            marginV: 18,
            radius: 3));
        body.AddChild(sidebarPanel);

        var sidebar = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        sidebar.AddThemeConstantOverride("separation", 6);
        sidebarPanel.AddChild(sidebar);

        foreach (var (tab, label) in Tabs)
        {
            var captured = tab;
            var btn = new Button
            {
                Text = label,
                Alignment = HorizontalAlignment.Left,
                FocusMode = FocusModeEnum.None,
                CustomMinimumSize = new Vector2(0f, 44f),
            };
            if (_uiFont is not null)
                btn.AddThemeFontOverride("font", _uiFont);
            btn.AddThemeFontSizeOverride("font_size", 16);
            btn.Pressed += () =>
            {
                MenuSounds.Play(this, MainMenuArt.FocusSound);
                SelectTab(captured);
            };
            sidebar.AddChild(btn);
            _tabButtons[tab] = btn;
        }

        var contentPanel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Stop,
        };
        contentPanel.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakePanelStyle(
            GardenMenuTheme.SurfaceBase,
            GardenMenuTheme.Hairline,
            borderSize: 1,
            topAccentWidth: 2,
            marginH: 22,
            marginV: 18,
            radius: 3));
        body.AddChild(contentPanel);

        var contentStack = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        contentStack.AddThemeConstantOverride("separation", 12);
        contentPanel.AddChild(contentStack);

        _captureBanner = new Label
        {
            Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (_uiFont is not null)
            _captureBanner.AddThemeFontOverride("font", _uiFont);
        _captureBanner.AddThemeFontSizeOverride("font_size", 15);
        _captureBanner.AddThemeColorOverride("font_color", GardenMenuTheme.WarningGold);
        contentStack.AddChild(_captureBanner);

        _scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        contentStack.AddChild(_scroll);

        _rowsBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _rowsBox.AddThemeConstantOverride("separation", 8);
        _scroll.AddChild(_rowsBox);

        _restartBanner = new PanelContainer
        {
            Visible = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _restartBanner.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakeActionButtonStyle(
            new Color(0.16f, 0.13f, 0.06f, 0.94f),
            GardenMenuTheme.WarningGold,
            borderSize: 1,
            marginH: 16,
            marginV: 10));
        var restartRow = new HBoxContainer();
        restartRow.AddThemeConstantOverride("separation", 12);
        _restartBanner.AddChild(restartRow);

        _restartLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        if (_uiFont is not null)
            _restartLabel.AddThemeFontOverride("font", _uiFont);
        _restartLabel.AddThemeFontSizeOverride("font_size", 14);
        _restartLabel.AddThemeColorOverride("font_color", GardenMenuTheme.WarningGold);
        restartRow.AddChild(_restartLabel);

        var restartBtn = MakeActionButton("RESTART GAME", OnRestartGamePressed, emphasized: true);
        restartBtn.CustomMinimumSize = new Vector2(160f, 36f);
        restartRow.AddChild(restartBtn);
        root.AddChild(_restartBanner);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 12);
        root.AddChild(footer);

        var resetTabBtn = MakeActionButton("RESET TAB", () =>
        {
            ResetCurrentTab();
            MenuSounds.Play(this, MainMenuArt.OkSound);
        });
        footer.AddChild(resetTabBtn);

        _resetBindingsButton = MakeActionButton("RESET BINDINGS", () =>
        {
            GameSettings.ResetBindings();
            GameSettings.Save();
            _page.Keys.ResetAll();
            MenuSounds.Play(this, MainMenuArt.OkSound);
            RebuildRows();
        });
        footer.AddChild(_resetBindingsButton);

        var navHint = new Label
        {
            Text = "UP / DOWN  ROW     LEFT / RIGHT  ADJUST     PAGE UP / DOWN  CATEGORY     ESC  BACK",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        if (_uiFont is not null)
            navHint.AddThemeFontOverride("font", _uiFont);
        navHint.AddThemeFontSizeOverride("font_size", 12);
        navHint.AddThemeColorOverride("font_color", GardenMenuTheme.Stone);
        footer.AddChild(navHint);

        var closeBtn = MakeActionButton("SAVE & CLOSE", () =>
        {
            MenuSounds.Play(this, MainMenuArt.OkSound);
            _ui.CloseMenu();
        }, emphasized: true);
        footer.AddChild(closeBtn);
    }

    private void StepTab(int delta)
    {
        int next = ((int)_activeTab + delta + Tabs.Length) % Tabs.Length;
        MenuSounds.Play(this, MainMenuArt.FocusSound);
        SelectTab(Tabs[next].Tab);
    }

    private void SelectTab(SettingsTab tab)
    {
        _activeTab = tab;
        _rebindingAction = null;
        _selectedRow = 0;
        UpdateCaptureBanner();
        StyleTabButtons();
        _resetBindingsButton.Visible = _activeTab == SettingsTab.Controls;
        RebuildRows();
        UpdateRestartBanner();
    }

    private void StyleTabButtons()
    {
        foreach (var (key, btn) in _tabButtons)
        {
            bool active = key == _activeTab;
            btn.AddThemeStyleboxOverride("normal", GardenMenuTheme.MakeNavItemStyle(
                active ? GardenMenuTheme.SurfaceRowSelected : Colors.Transparent,
                active ? GardenMenuTheme.Accent : Colors.Transparent,
                leftAccent: active ? 4 : 0,
                marginH: 16,
                marginV: 10));
            btn.AddThemeStyleboxOverride("hover", GardenMenuTheme.MakeNavItemStyle(
                GardenMenuTheme.SurfaceRowHover,
                GardenMenuTheme.Accent,
                leftAccent: 4,
                marginH: 16,
                marginV: 10));
            btn.AddThemeStyleboxOverride("pressed", GardenMenuTheme.MakeNavItemStyle(
                GardenMenuTheme.SurfaceRowSelected,
                GardenMenuTheme.Accent,
                leftAccent: 4,
                marginH: 16,
                marginV: 10));
            GardenMenuTheme.ApplyButtonColors(btn, emphasized: active);
        }
    }

    private void RebuildRows()
    {
        if (_rowsBox is null)
            return;

        foreach (Node child in _rowsBox.GetChildren())
        {
            _rowsBox.RemoveChild(child);
            child.QueueFree();
        }
        _navRows.Clear();
        _sectionHeaders.Clear();
        _qualityPresetValueLabel = null;

        switch (_activeTab)
        {
            case SettingsTab.Graphics:
                BuildGraphicsRows();
                break;
            case SettingsTab.Display:
                BuildDisplayRows();
                break;
            case SettingsTab.Audio:
                BuildAudioRows();
                break;
            case SettingsTab.Gameplay:
                BuildGameplayRows();
                break;
            case SettingsTab.Controls:
                BuildControlRows();
                break;
        }
        _selectedRow = _navRows.Count == 0 ? 0 : Math.Clamp(_selectedRow, 0, _navRows.Count - 1);
        UpdateRowFocus();
        UpdateRestartBanner();
    }

    private void UpdateRowFocus()
    {
        for (int i = 0; i < _navRows.Count; i++)
        {
            bool focused = i == _selectedRow;
            _navRows[i].Card.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakeRowStyle(
                focused ? GardenMenuTheme.SurfaceRowSelected : GardenMenuTheme.SurfaceRow,
                focused ? GardenMenuTheme.Brass : GardenMenuTheme.Hairline,
                leftAccent: focused ? 3 : 0,
                bottomBorder: 1,
                marginH: 18,
                marginV: 10));
        }
        if (_scroll is not null && _selectedRow >= 0 && _selectedRow < _navRows.Count)
            _scroll.EnsureControlVisible(_navRows[_selectedRow].Card);
    }

    private void BuildGraphicsRows()
    {
        var presetOptions = new[] { "LOW", "MEDIUM", "HIGH", "ULTRA", "CUSTOM" };
        var currentPreset = GameSettings.CurrentQualityPreset;
        _qualityPresetValueLabel = AddStepperRow(
            "Quality Preset",
            presetOptions,
            (int)currentPreset,
            next =>
            {
                GameSettings.ApplyQualityPreset((GraphicsQualityPreset)next);
                GameSettings.Save();
                RebuildRows();
            },
            stepOverride: (_, delta) =>
            {
                int liveIndex = (int)GameSettings.CurrentQualityPreset;
                if (liveIndex >= 4) return delta > 0 ? 0 : 3;
                return (liveIndex + delta + 4) % 4;
            });

        AddGameSettingRow(GameSettings.LightingTierSetting, refreshOnChange: true, onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.AntiAliasing, lockedText: GameSettings.LockedText(GameSettings.AntiAliasing), onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.ShadowQuality, onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.AmbientOcclusion, onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.GlobalIllumination, onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.WaterTextureQuality, onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.VolumetricClouds, onApplied: RefreshQualityPresetLabel);
        AddGameSettingRow(GameSettings.VolumetricFog, onApplied: RefreshQualityPresetLabel);
        AddModelRow("graphics.view_distance");
        AddModelRow("graphics.workshop_wire_thickness");
        AddModelRow("graphics.workshop_wire_slack");

        AddToggleRow("Show Advanced Graphics", _showAdvancedGraphics, on =>
        {
            _showAdvancedGraphics = on;
            RebuildRows();
        });

        if (_showAdvancedGraphics)
        {
            AddSectionHeader("ADVANCED GRAPHICS  /  ENGINE CONTROLS");
            foreach (var def in GameSettings.AdvancedGraphics)
                AddGameSettingRow(def.Id, onApplied: RefreshQualityPresetLabel);
        }
    }

    private void RefreshQualityPresetLabel()
    {
        if (_qualityPresetValueLabel is not null && IsInstanceValid(_qualityPresetValueLabel))
            _qualityPresetValueLabel.Text = GameSettings.CurrentQualityPreset.ToString().ToUpperInvariant();
    }

    private void AddSectionHeader(string text)
    {
        var label = new Label
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (_uiFont is not null)
            label.AddThemeFontOverride("font", _uiFont);
        label.AddThemeFontSizeOverride("font_size", 13);
        label.AddThemeColorOverride("font_color", GardenMenuTheme.Accent);
        _sectionHeaders.Add(label);
        var pad = new MarginContainer();
        pad.AddThemeConstantOverride("margin_top", 10);
        pad.AddThemeConstantOverride("margin_bottom", 2);
        pad.AddChild(label);
        _rowsBox.AddChild(pad);
    }

    private void BuildDisplayRows()
    {
        AddGameSettingRow(GameSettings.WindowMode);
        AddGameSettingRow(GameSettings.Vsync);
        AddGameSettingRow(GameSettings.FrameRate);
        AddGameSettingRow(GameSettings.FieldOfView);
        AddModelRow("display.ui_scale");
        AddModelRow("display.crosshair");
        AddModelRow("display.hud_opacity");
        AddModelRow("display.floating_markers");
        AddModelRow("access.subtitles");
        AddModelRow("access.subtitle_size");
        AddModelRow("access.full_replies");
        AddSectionHeader("HUD & MENU COLOR");
        AddModelRow("display.hud_color_r");
        AddModelRow("display.hud_color_g");
        AddModelRow("display.hud_color_b");
    }

    private void BuildAudioRows()
    {
        AddGameSettingSliderRow(
            "Master Volume",
            0.0,
            1.0,
            0.05,
            GameSettings.Get(GameSettings.MasterVolume),
            v => $"{Math.Round(v * 100)}%",
            v =>
            {
                GameSettings.Set(GameSettings.MasterVolume, v);
                GameSettings.Save();
                if (HasModelDef("audio.master"))
                {
                    _page.Settings.Set("audio.master", SettingValue.Slider(Math.Round(v * 100)));
                    _page.Settings.Apply();
                }
            });
        AddModelRow("audio.music");
        AddModelRow("audio.effects");
        AddModelRow("audio.voice");
        AddModelRow("audio.mute_unfocused");
        AddGameSettingRow(GameSettings.SpatialAudio);
        AddGameSettingRow(GameSettings.SpatialAudioQualitySetting);
    }

    private void BuildGameplayRows()
    {
        AddGameSettingRow(GameSettings.LookSensitivity);
        AddGameSettingRow(GameSettings.InvertY);
        AddModelRow("gameplay.difficulty");
        AddModelRow("gameplay.autosave");
        AddModelRow("gameplay.autosave_interval");
        AddModelRow("gameplay.hints");
        AddModelRow("gameplay.workshop_power_overload");
        AddModelRow("controls.vibration");
    }

    private void BuildControlRows()
    {
        foreach (var (action, label) in GameSettings.BindableActions)
        {
            var actionName = action;
            var (card, row) = CreateRowShell(label);
            var btn = MakeActionButton(GameSettings.BindingText(actionName), () => StartRebind(actionName));
            btn.CustomMinimumSize = new Vector2(240f, 36f);
            row.AddChild(btn);
            _navRows.Add(new NavRow(card, null, () => StartRebind(actionName)));
        }
    }

    private void AddGameSettingRow(string id, bool refreshOnChange = false, string? lockedText = null, Action? onApplied = null)
    {
        var def = FindGameDef(id);
        if (def is null)
            return;

        switch (def.Kind)
        {
            case OptionKind.Stepper:
            {
                var options = def.Options ?? Array.Empty<string>();
                int current = Math.Clamp((int)Math.Round(GameSettings.Get(id)), 0, Math.Max(0, options.Length - 1));
                AddStepperRow(def.Label, options, current, next =>
                {
                    GameSettings.Set(id, next);
                    GameSettings.Save();
                    UpdateRestartBanner();
                    onApplied?.Invoke();
                    if (refreshOnChange)
                        RebuildRows();
                }, lockedText);
                break;
            }
            case OptionKind.Slider:
            {
                double current = GameSettings.Get(id);
                AddGameSettingSliderRow(
                    def.Label,
                    def.Min,
                    def.Max,
                    def.Step,
                    current,
                    v => def.Readout?.Invoke(v) ?? $"{Math.Round(v * 100)}%",
                    v =>
                    {
                        GameSettings.Set(id, v);
                        GameSettings.Save();
                        onApplied?.Invoke();
                    });
                break;
            }
            case OptionKind.Checkbox:
            {
                bool current = GameSettings.Get(id) > 0.5;
                AddToggleRow(def.Label, current, on =>
                {
                    GameSettings.Set(id, on ? 1.0 : 0.0);
                    GameSettings.Save();
                    onApplied?.Invoke();
                });
                break;
            }
        }
    }

    private void AddModelRow(string id)
    {
        var def = _page.Settings.Definitions.FirstOrDefault(d => d.Id == id);
        if (def is null)
            return;

        var current = _page.Settings.Value(id);
        switch (def.Kind)
        {
            case SettingKind.Toggle:
                AddToggleRow(def.Label, current.Flag, on =>
                {
                    _page.Settings.Set(id, SettingValue.Toggle(on));
                    _page.Settings.Apply();
                });
                break;
            case SettingKind.Choice:
            {
                var labels = def.Choices.Select(c => c.Label.ToUpperInvariant()).ToArray();
                int idx = Math.Max(0, def.Choices.ToList().FindIndex(c => c.Id == current.Text));
                AddStepperRow(def.Label, labels, idx, next =>
                {
                    _page.Settings.Set(id, SettingValue.Choice(def.Choices[next].Id));
                    _page.Settings.Apply();
                });
                break;
            }
            case SettingKind.Slider:
            {
                double step = def.Step > 0 ? def.Step : 0.05;
                AddGameSettingSliderRow(
                    def.Label,
                    def.Min,
                    def.Max,
                    step,
                    current.Number,
                    v => NumberText.Format(v),
                    v =>
                    {
                        _page.Settings.Set(id, SettingValue.Slider(v));
                        _page.Settings.Apply();
                    });
                break;
            }
        }
    }

    private Label? AddStepperRow(string label, IReadOnlyList<string> options, int currentIndex, Action<int> onChanged, string? lockedText = null, Func<int, int, int>? stepOverride = null)
    {
        var (card, row) = CreateRowShell(label);
        if (options.Count == 0)
            return null;

        int index = Math.Clamp(currentIndex, 0, options.Count - 1);
        bool locked = !string.IsNullOrEmpty(lockedText);

        var holder = new HBoxContainer { CustomMinimumSize = new Vector2(340f, 36f) };
        holder.AddThemeConstantOverride("separation", 8);
        row.AddChild(holder);

        var valueLabel = new Label
        {
            Text = locked ? $"LOCKED ({lockedText})" : options[index],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        if (_uiFont is not null)
            valueLabel.AddThemeFontOverride("font", _uiFont);
        valueLabel.AddThemeFontSizeOverride("font_size", 15);
        valueLabel.AddThemeColorOverride("font_color", locked ? GardenMenuTheme.DisabledStone : GardenMenuTheme.Ivory);

        void StepBy(int delta)
        {
            if (locked) return;
            index = stepOverride is not null ? stepOverride(index, delta) : (index + delta + options.Count) % options.Count;
            valueLabel.Text = options[index];
            MenuSounds.Play(this, MainMenuArt.FocusSound);
            onChanged(index);
        }

        var prevBtn = MakeActionButton("<", () => StepBy(-1));
        prevBtn.CustomMinimumSize = new Vector2(40f, 36f);
        prevBtn.Disabled = locked;

        var nextBtn = MakeActionButton(">", () => StepBy(1));
        nextBtn.CustomMinimumSize = new Vector2(40f, 36f);
        nextBtn.Disabled = locked;

        holder.AddChild(prevBtn);
        holder.AddChild(valueLabel);
        holder.AddChild(nextBtn);
        _navRows.Add(new NavRow(card, StepBy, () => StepBy(1)));
        return valueLabel;
    }

    private void AddGameSettingSliderRow(
        string label,
        double min,
        double max,
        double step,
        double initialValue,
        Func<double, string> formatter,
        Action<double> onChanged)
    {
        var (card, row) = CreateRowShell(label);
        var holder = new HBoxContainer { CustomMinimumSize = new Vector2(340f, 36f) };
        holder.AddThemeConstantOverride("separation", 12);
        row.AddChild(holder);

        double safeStep = step > 0 ? step : Math.Max((max - min) / 20.0, 0.01);
        var slider = new HSlider
        {
            MinValue = min,
            MaxValue = max,
            Step = safeStep,
            Value = Math.Clamp(initialValue, min, max),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        var readout = new Label
        {
            Text = formatter(slider.Value),
            CustomMinimumSize = new Vector2(72f, 0f),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (_uiFont is not null)
            readout.AddThemeFontOverride("font", _uiFont);
        readout.AddThemeFontSizeOverride("font_size", 15);
        readout.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);

        slider.ValueChanged += value =>
        {
            readout.Text = formatter(value);
            onChanged(value);
        };

        holder.AddChild(slider);
        holder.AddChild(readout);
        _navRows.Add(new NavRow(card, delta =>
        {
            slider.Value = Math.Clamp(slider.Value + delta * safeStep, min, max);
            MenuSounds.Play(this, MainMenuArt.FocusSound);
        }, null));
    }

    private void AddToggleRow(string label, bool initialValue, Action<bool> onChanged)
    {
        var (card, row) = CreateRowShell(label);
        var toggle = new CheckButton
        {
            ButtonPressed = initialValue,
            Text = initialValue ? "ON" : "OFF",
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(116f, 36f),
        };
        if (_uiFont is not null)
            toggle.AddThemeFontOverride("font", _uiFont);
        toggle.AddThemeFontSizeOverride("font_size", 15);
        toggle.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        toggle.AddThemeColorOverride("font_hover_color", Colors.White);
        toggle.Toggled += pressed =>
        {
            toggle.Text = pressed ? "ON" : "OFF";
            MenuSounds.Play(this, MainMenuArt.OkSound);
            onChanged(pressed);
        };
        row.AddChild(toggle);
        _navRows.Add(new NavRow(
            card,
            delta =>
            {
                bool target = delta > 0;
                if (toggle.ButtonPressed != target)
                    toggle.ButtonPressed = target;
            },
            () => toggle.ButtonPressed = !toggle.ButtonPressed));
    }

    private (PanelContainer Card, HBoxContainer Row) CreateRowShell(string label)
    {
        int rowIndex = _navRows.Count;
        var card = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        card.AddThemeStyleboxOverride("panel", GardenMenuTheme.MakeRowStyle(
            GardenMenuTheme.SurfaceRow,
            GardenMenuTheme.Hairline,
            leftAccent: 0,
            bottomBorder: 1,
            marginH: 18,
            marginV: 10));
        card.MouseEntered += () =>
        {
            if (_selectedRow != rowIndex)
            {
                _selectedRow = rowIndex;
                UpdateRowFocus();
            }
        };
        _rowsBox.AddChild(card);

        var hbox = new HBoxContainer();
        hbox.AddThemeConstantOverride("separation", 16);
        card.AddChild(hbox);

        var title = new Label
        {
            Text = label,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (_uiFont is not null)
            title.AddThemeFontOverride("font", _uiFont);
        title.AddThemeFontSizeOverride("font_size", 16);
        title.AddThemeColorOverride("font_color", GardenMenuTheme.Ivory);
        hbox.AddChild(title);
        return (card, hbox);
    }

    private Button MakeActionButton(string text, Action onPressed, bool emphasized = false)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0f, 36f),
        };
        if (_uiFont is not null)
            btn.AddThemeFontOverride("font", _uiFont);
        btn.AddThemeFontSizeOverride("font_size", 14);
        GardenMenuTheme.StyleActionButton(btn, emphasized: emphasized);
        _footerButtons.RemoveAll(entry => !IsInstanceValid(entry.Button));
        _footerButtons.Add((btn, emphasized));
        btn.Pressed += onPressed;
        return btn;
    }

    private void ResetCurrentTab()
    {
        switch (_activeTab)
        {
            case SettingsTab.Graphics:
                ResetGameSettings(
                    GameSettings.LightingTierSetting,
                    GameSettings.AntiAliasing,
                    GameSettings.ShadowQuality,
                    GameSettings.AmbientOcclusion,
                    GameSettings.GlobalIllumination,
                    GameSettings.WaterTextureQuality,
                    GameSettings.VolumetricClouds,
                    GameSettings.VolumetricFog);
                ResetGameSettings(GameSettings.AdvancedGraphics.Select(d => d.Id).ToArray());
                _page.Settings.ResetToDefaults(SettingCategory.Graphics);
                _page.Settings.Apply();
                break;
            case SettingsTab.Display:
                ResetGameSettings(GameSettings.WindowMode, GameSettings.Vsync, GameSettings.FrameRate, GameSettings.FieldOfView);
                _page.Settings.ResetToDefaults(SettingCategory.Display);
                _page.Settings.ResetToDefaults(SettingCategory.Accessibility);
                _page.Settings.Apply();
                break;
            case SettingsTab.Audio:
                ResetGameSettings(
                    GameSettings.MasterVolume,
                    GameSettings.SpatialAudio,
                    GameSettings.SpatialAudioQualitySetting);
                _page.Settings.ResetToDefaults(SettingCategory.Audio);
                _page.Settings.Set("audio.master", SettingValue.Slider(Math.Round(GameSettings.Get(GameSettings.MasterVolume) * 100)));
                _page.Settings.Apply();
                break;
            case SettingsTab.Gameplay:
                ResetGameSettings(GameSettings.LookSensitivity, GameSettings.InvertY);
                _page.Settings.ResetToDefaults(SettingCategory.Gameplay);
                _page.Settings.Apply();
                break;
            case SettingsTab.Controls:
                GameSettings.ResetBindings();
                GameSettings.Save();
                _page.Keys.ResetAll();
                break;
        }
        RebuildRows();
    }

    private static void ResetGameSettings(params string[] ids)
    {
        foreach (var id in ids)
        {
            if (FindGameDef(id) is { } def)
                GameSettings.Set(id, def.Default);
        }
        GameSettings.Save();
    }

    private static SettingDef? FindGameDef(string id) =>
        GameSettings.Display.Concat(GameSettings.AdvancedGraphics).Concat(GameSettings.Gameplay).Concat(GameSettings.AudioDefs)
            .FirstOrDefault(d => d.Id == id);

    private void UpdateRestartBanner()
    {
        if (_restartBanner is null || _restartLabel is null)
            return;
        var reasons = GameSettings.RestartRequiredReasons;
        _restartBanner.Visible = reasons.Count > 0;
        if (reasons.Count > 0)
            _restartLabel.Text = $"Restart required to fully apply: {string.Join(", ", reasons)}";
    }

    private void OnRestartGamePressed()
    {
        GameSettings.Save();
        _page.Settings.Apply();
        OS.CreateProcess(OS.GetExecutablePath(), OS.GetCmdlineArgs());
        GetTree().Quit();
    }

    private bool HasModelDef(string id) => _page.Settings.Definitions.Any(d => d.Id == id);

    private void UpdateCaptureBanner()
    {
        if (_captureBanner is null)
            return;
        if (_rebindingAction is null)
        {
            _captureBanner.Visible = false;
            return;
        }
        var label = GameSettings.BindableActions.FirstOrDefault(a => a.Action == _rebindingAction).Label ?? _rebindingAction;
        _captureBanner.Text = $"PRESS A KEY, MOUSE BUTTON, OR GAMEPAD BUTTON FOR {label.ToUpperInvariant()} (ESC / B CANCELS)";
        _captureBanner.Visible = true;
    }
}
