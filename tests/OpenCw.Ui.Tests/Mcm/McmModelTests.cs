using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmModelTests
{
    private sealed class FakeBridge : IMcmValueBridge
    {
        public Dictionary<(string Mod, string Id), object?> ModSettings { get; } = new();
        public Dictionary<string, object?> GameSettings { get; } = new();
        public Dictionary<(string Mod, string Id), int> Keybinds { get; } = new();
        public List<McmActionDef> InvokedActions { get; } = new();

        public object? ReadModSetting(string modId, string settingId, McmValueSourceKind kind) =>
            ModSettings.TryGetValue((modId, settingId), out var val) ? val : null;

        public void WriteModSetting(string modId, string settingId, McmValueSourceKind kind, object? value) =>
            ModSettings[(modId, settingId)] = value;

        public float? ReadGlobalValue(string sourceForm) => null;
        public bool WriteGlobalValue(string sourceForm, float value) => true;
        public object? ReadGameSetting(string settingName) =>
            GameSettings.TryGetValue(settingName, out var val) ? val : null;
        public bool WriteGameSetting(string settingName, object? value)
        {
            GameSettings[settingName] = value;
            return true;
        }
        public object? ReadPropertyValue(string sourceForm, string? scriptName, string propertyName, McmValueSourceKind kind) => null;
        public bool WritePropertyValue(string sourceForm, string? scriptName, string propertyName, McmValueSourceKind kind, object? value) => true;
        public string? ReadModIni(string modId, string settingId) => null;
        public void WriteModIni(string modId, string settingId, string value) { }
        public int ReadKeybind(string modId, string keybindId) => Keybinds.TryGetValue((modId, keybindId), out var k) ? k : 0;
        public void WriteKeybind(string modId, string keybindId, int keyCode) => Keybinds[(modId, keybindId)] = keyCode;

        public bool InvokeAction(McmModEntry mod, McmControl control, McmActionDef action)
        {
            InvokedActions.Add(action);
            return true;
        }
    }

    private static List<McmModEntry> CreateSampleMods()
    {
        var baseMaster = new McmModEntry
        {
            ModId = "Fallout4",
            DisplayName = "Fallout 4",
            PluginFileName = "Fallout4.esm",
            IsBaseMaster = true,
            HasMcmJson = false,
            PluginKind = McmPluginKind.Esm,
            Pages = Array.Empty<McmPage>(),
        };

        var mcmMod = new McmModEntry
        {
            ModId = "AwesomeMod",
            DisplayName = "Awesome Mod",
            PluginFileName = "AwesomeMod.esp",
            IsBaseMaster = false,
            HasMcmJson = true,
            PluginKind = McmPluginKind.Esp,
            Pages = new[]
            {
                new McmPage
                {
                    Id = "main",
                    Title = "Main",
                    Controls = new[]
                    {
                        new McmControl
                        {
                            Id = "bMasterEnable:Main",
                            Text = "Enable Feature",
                            Kind = McmControlKind.Switcher,
                            SourceKind = McmValueSourceKind.ModSettingBool,
                            GroupControl = 1,
                            DefaultValue = true,
                            CurrentValue = true,
                        },
                        new McmControl
                        {
                            Id = "fStrength:Main",
                            Text = "Effect Strength",
                            Kind = McmControlKind.Slider,
                            SourceKind = McmValueSourceKind.ModSettingFloat,
                            GroupCondition = 1,
                            Min = 0.0,
                            Max = 10.0,
                            Step = 0.5,
                            DefaultValue = 2.0,
                            CurrentValue = 2.0,
                        },
                        new McmControl
                        {
                            Id = "sFallbackMode:Main",
                            Text = "Fallback Mode",
                            Kind = McmControlKind.Dropdown,
                            SourceKind = McmValueSourceKind.ModSettingInt,
                            GroupCondition = -1,
                            Options = new[] { "Off", "Passive", "Aggressive" },
                            DefaultValue = 0,
                            CurrentValue = 0,
                        },
                        new McmControl
                        {
                            Id = "QuickKey",
                            Text = "Quick Key",
                            Kind = McmControlKind.Hotkey,
                            SourceKind = McmValueSourceKind.Hotkey,
                            DefaultValue = 0,
                            CurrentValue = 0,
                        },
                        new McmControl
                        {
                            Id = "RunReset",
                            Text = "Run Reset",
                            Kind = McmControlKind.Button,
                            SourceKind = McmValueSourceKind.Action,
                            ActionDef = new McmActionDef { Type = McmActionType.CallGlobalFunction, Script = "AwesomeUtil", Function = "Reset" },
                        },
                    },
                },
            },
        };

        var autoMod = new McmModEntry
        {
            ModId = "SimpleEsp",
            DisplayName = "Simple Plugin",
            PluginFileName = "SimpleEsp.esp",
            IsBaseMaster = false,
            HasMcmJson = false,
            PluginKind = McmPluginKind.Esp,
            Pages = new[]
            {
                new McmPage
                {
                    Id = "globals",
                    Title = "Globals",
                    Controls = new[]
                    {
                        new McmControl
                        {
                            Id = "gMultiplier",
                            Text = "Loot Multiplier",
                            Kind = McmControlKind.Slider,
                            SourceKind = McmValueSourceKind.GlobalValue,
                            SourceForm = "SimpleEsp.esp|000800",
                            Min = 1.0,
                            Max = 5.0,
                            Step = 1.0,
                            DefaultValue = 1.0,
                            CurrentValue = 1.0,
                        },
                    },
                },
            },
        };

        return new List<McmModEntry> { baseMaster, mcmMod, autoMod };
    }

    [Fact]
    public void FilterModes_AndSearchQuery_FilterModsByNameAndControlText()
    {
        var model = new McmModel(CreateSampleMods());

        // Default is AllUserMods (hides Fallout4.esm)
        Assert.Equal(McmFilterMode.AllUserMods, model.FilterMode);
        Assert.Equal(2, model.FilteredMods.Count);
        Assert.DoesNotContain(model.FilteredMods, m => m.IsBaseMaster);

        model.FilterMode = McmFilterMode.AllIncludingBase;
        Assert.Equal(3, model.FilteredMods.Count);

        model.FilterMode = McmFilterMode.McmConfigs;
        Assert.Single(model.FilteredMods);
        Assert.Equal("AwesomeMod", model.FilteredMods[0].ModId);

        model.FilterMode = McmFilterMode.AutoExposed;
        Assert.Single(model.FilteredMods);
        Assert.Equal("SimpleEsp", model.FilteredMods[0].ModId);

        // Search by control text across all user mods
        model.FilterMode = McmFilterMode.AllUserMods;
        model.SearchQuery = "Loot Multiplier";
        Assert.Single(model.FilteredMods);
        Assert.Equal("SimpleEsp", model.FilteredMods[0].ModId);
    }

    [Fact]
    public void GroupControl_AndGroupCondition_GatePositiveAndNegativeControls()
    {
        var model = new McmModel(CreateSampleMods());
        model.SelectMod("AwesomeMod");
        var controls = model.SelectedPage!.Controls;
        var master = controls[0];
        var slider = controls[1];
        var fallback = controls[2];

        // Master is true -> slider (+1) enabled, fallback (-1) disabled
        Assert.True(model.IsControlEnabled(slider));
        Assert.False(model.IsControlEnabled(fallback));

        // Attempting to edit disabled control is refused
        model.SelectControl(fallback);
        Assert.False(model.StepValue(1));
        Assert.Equal(0, fallback.CurrentValue);

        // Toggle master off -> slider disabled, fallback enabled
        model.SelectControl(master);
        Assert.True(model.ToggleSelected());
        Assert.Equal(false, master.CurrentValue);
        Assert.False(model.IsControlEnabled(slider));
        Assert.True(model.IsControlEnabled(fallback));

        model.SelectControl(fallback);
        Assert.True(model.StepValue(1));
        Assert.Equal(1, fallback.CurrentValue);
    }

    [Fact]
    public void StepValue_HotkeyCapture_Action_ApplyAll_Discard_AndReset()
    {
        var bridge = new FakeBridge();
        var model = new McmModel(CreateSampleMods(), bridge);
        model.SelectMod("AwesomeMod");

        // Step slider
        model.SelectControl("fStrength:Main");
        Assert.True(model.StepValue(3)); // 2.0 + 1.5 = 3.5
        Assert.Equal(3.5, model.SelectedControl!.CurrentValue);
        Assert.True(model.SelectedControl.IsModified);
        Assert.True(model.HasPendingChanges);

        // Discard reverts to snapshot (2.0)
        Assert.Equal(1, model.DiscardChanges());
        Assert.Equal(2.0, model.SelectedControl.CurrentValue);
        Assert.False(model.SelectedControl.IsModified);
        Assert.False(model.HasPendingChanges);

        // Edit again and ApplyAll writes through bridge
        Assert.True(model.StepValue(2)); // 3.0
        Assert.Equal(1, model.ApplyAll());
        Assert.False(model.HasPendingChanges);
        Assert.Equal(3.0, bridge.ModSettings[("AwesomeMod", "fStrength:Main")]);

        // Hotkey capture
        model.SelectControl("QuickKey");
        model.BeginHotkeyCapture();
        Assert.True(model.IsCapturingHotkey);
        Assert.True(model.CommitHotkey(65));
        Assert.False(model.IsCapturingHotkey);
        Assert.Equal(65, model.SelectedControl!.CurrentValue);
        model.ApplyAll();
        Assert.Equal(65, bridge.Keybinds[("AwesomeMod", "QuickKey")]);

        // Button action
        model.SelectControl("RunReset");
        Assert.True(model.TriggerSelectedAction());
        Assert.Single(bridge.InvokedActions);
        Assert.Equal("Reset", bridge.InvokedActions[0].Function);

        // ResetSelectedMod resets modified controls back to defaults
        Assert.Equal(2, model.ResetSelectedMod());
        Assert.Equal(2.0, model.SelectedPage!.Controls[1].CurrentValue);
        Assert.Equal(0, model.SelectedPage.Controls[3].CurrentValue);
    }

    [Fact]
    public void GameSetting_ResolvesPropertyNameThenSourceFormThenId()
    {
        var bridge = new FakeBridge();
        bridge.GameSettings["fPropKey"] = 4.0;
        bridge.GameSettings["fFormKey"] = 6.0;
        bridge.GameSettings["gmst_fallback"] = 8.0;

        var mod = new McmModEntry
        {
            ModId = "GmstMod",
            DisplayName = "GMST Mod",
            Pages = new[]
            {
                new McmPage
                {
                    Id = "gmst",
                    Title = "Game Settings",
                    Controls = new[]
                    {
                        new McmControl
                        {
                            Id = "gmst_a",
                            Text = "Prop Priority",
                            Kind = McmControlKind.Slider,
                            SourceKind = McmValueSourceKind.GameSetting,
                            PropertyName = "fPropKey",
                            SourceForm = "fIgnoredForm",
                            Min = 0.0,
                            Max = 10.0,
                            Step = 1.0,
                            DefaultValue = 1.0,
                        },
                        new McmControl
                        {
                            Id = "gmst_b",
                            Text = "SourceForm Fallback",
                            Kind = McmControlKind.Slider,
                            SourceKind = McmValueSourceKind.GameSetting,
                            PropertyName = " ",
                            SourceForm = "fFormKey",
                            Min = 0.0,
                            Max = 10.0,
                            Step = 1.0,
                            DefaultValue = 1.0,
                        },
                        new McmControl
                        {
                            Id = "gmst_fallback",
                            Text = "Id Fallback",
                            Kind = McmControlKind.Slider,
                            SourceKind = McmValueSourceKind.GameSetting,
                            PropertyName = null,
                            SourceForm = "",
                            Min = 0.0,
                            Max = 10.0,
                            Step = 1.0,
                            DefaultValue = 1.0,
                        },
                    },
                },
            },
        };

        var model = new McmModel(new[] { mod }, bridge);
        var controls = model.SelectedPage!.Controls;

        Assert.Equal(4.0, controls[0].CurrentValue);
        Assert.Equal(6.0, controls[1].CurrentValue);
        Assert.Equal(8.0, controls[2].CurrentValue);

        Assert.True(model.SetControlValue(controls[0], 5.0));
        Assert.True(model.SetControlValue(controls[1], 7.0));
        Assert.True(model.SetControlValue(controls[2], 9.0));
        Assert.Equal(3, model.ApplyAll());

        Assert.Equal(5.0, bridge.GameSettings["fPropKey"]);
        Assert.Equal(7.0, bridge.GameSettings["fFormKey"]);
        Assert.Equal(9.0, bridge.GameSettings["gmst_fallback"]);
        Assert.False(bridge.GameSettings.ContainsKey("gmst_b"));
    }

    [Fact]
    public void FormatSliderValue_HandlesFallout4AndPrintfFormatsSafely()
    {
        static McmControl Slider(string? fmt) => new()
        {
            Id = "s",
            Text = "Slider",
            Kind = McmControlKind.Slider,
            ValueFormat = fmt,
        };

        Assert.Equal("75%", McmModel.FormatSliderValue(Slider("{0}%"), 75.0));
        Assert.Equal("1.5x", McmModel.FormatSliderValue(Slider("{0}x"), 1.5));
        Assert.Equal("12 sec", McmModel.FormatSliderValue(Slider("{0} sec"), 12.0));
        Assert.Equal("2.5", McmModel.FormatSliderValue(Slider("{0:F1}"), 2.5));
        Assert.Equal("3.25", McmModel.FormatSliderValue(Slider("{0:.2f}"), 3.25));
        Assert.Equal("42%", McmModel.FormatSliderValue(Slider("%d%%"), 42.0));
        Assert.Equal("1.5x", McmModel.FormatSliderValue(Slider("%.1fx"), 1.5));
        // Malformed format strings must never throw FormatException
        Assert.Equal("12.5", McmModel.FormatSliderValue(Slider("{0"), 12.5));
        Assert.Equal("10", McmModel.FormatSliderValue(Slider("{invalid}"), 10.0));
    }

    [Fact]
    public void GroupCondition_SupportsNamedInvertedBoolAndMultiConditions()
    {
        var json = """
        {
          "modName": "GroupTest",
          "content": [
            { "id": "toggleA", "type": "switcher", "text": "A", "groupControl": "alpha", "defaultValue": false },
            { "id": "toggleB", "type": "switcher", "text": "B", "groupControl": 2, "defaultValue": true },
            { "id": "depNamed", "type": "slider", "text": "Named", "groupCondition": "alpha" },
            { "id": "depInverted", "type": "slider", "text": "Inverted", "groupCondition": "!alpha" },
            { "id": "depMulti", "type": "slider", "text": "Multi", "groupCondition": ["alpha", -2] },
            { "id": "depBoolFalse", "type": "slider", "text": "BoolFalse", "groupCondition": false }
          ]
        }
        """;

        var mod = McmConfigParser.Parse(json);
        var model = new McmModel(new[] { mod });
        var c = mod.Pages[0].Controls;

        Assert.False(model.IsControlEnabled(c[2])); // alpha is false
        Assert.True(model.IsControlEnabled(c[3]));  // !alpha is true
        Assert.False(model.IsControlEnabled(c[4])); // alpha=false, -2=false
        Assert.False(model.IsControlEnabled(c[5])); // literal false

        model.SetControlValue(c[0], true);
        Assert.True(model.IsControlEnabled(c[2]));
        Assert.False(model.IsControlEnabled(c[3]));
        Assert.False(model.IsControlEnabled(c[4])); // 2 is still true

        model.SetControlValue(c[1], false);
        Assert.True(model.IsControlEnabled(c[4]));  // alpha=true AND !2=true
    }

    [Fact]
    public void HotkeyConflicts_DetectsDuplicateBindingsAcrossModsAndIgnoresUnbound()
    {
        var modA = new McmModEntry
        {
            ModId = "ModA",
            DisplayName = "Mod A",
            Pages = new[]
            {
                new McmPage
                {
                    Id = "p1",
                    Title = "Keys",
                    Controls = new[]
                    {
                        new McmControl { Id = "k1", Text = "Action A", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey, DefaultValue = 65 },
                        new McmControl { Id = "k2", Text = "Unbound A", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey, DefaultValue = 0 },
                    },
                },
            },
        };
        var modB = new McmModEntry
        {
            ModId = "ModB",
            DisplayName = "Mod B",
            Pages = new[]
            {
                new McmPage
                {
                    Id = "p1",
                    Title = "Keys",
                    Controls = new[]
                    {
                        new McmControl { Id = "k1", Text = "Action B", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey, DefaultValue = 65 },
                        new McmControl { Id = "k2", Text = "Unbound B", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey, DefaultValue = 0 },
                    },
                },
            },
        };

        var model = new McmModel(new[] { modA, modB });
        var keyA = modA.Pages[0].Controls[0];
        var unboundA = modA.Pages[0].Controls[1];
        var keyB = modB.Pages[0].Controls[0];

        Assert.True(model.HasHotkeyConflict(keyA));
        var conflicts = model.GetHotkeyConflicts(keyA);
        Assert.Single(conflicts);
        Assert.Same(modB, conflicts[0].Mod);
        Assert.Same(keyB, conflicts[0].Control);
        Assert.Equal(65, conflicts[0].KeyCode);

        // Unbound (0) must never report conflicts
        Assert.False(model.HasHotkeyConflict(unboundA));
    }

    [Fact]
    public void RefreshFromBridge_UpdatesNonPendingControlsAndPreservesPendingEdits()
    {
        var bridge = new FakeBridge();
        bridge.ModSettings[("RefreshMod", "iFirst:Main")] = 10;
        bridge.ModSettings[("RefreshMod", "iSecond:Main")] = 20;

        var mod = new McmModEntry
        {
            ModId = "RefreshMod",
            DisplayName = "Refresh Mod",
            Pages = new[]
            {
                new McmPage
                {
                    Id = "main",
                    Title = "Main",
                    Controls = new[]
                    {
                        new McmControl { Id = "iFirst:Main", Text = "First", Kind = McmControlKind.Slider, SourceKind = McmValueSourceKind.ModSettingInt, Min = 0, Max = 100, DefaultValue = 1 },
                        new McmControl { Id = "iSecond:Main", Text = "Second", Kind = McmControlKind.Slider, SourceKind = McmValueSourceKind.ModSettingInt, Min = 0, Max = 100, DefaultValue = 2 },
                    },
                },
            },
        };

        var model = new McmModel(new[] { mod }, bridge);
        var first = mod.Pages[0].Controls[0];
        var second = mod.Pages[0].Controls[1];

        // Make a pending edit on first, leave second untouched
        model.SetControlValue(first, 55);

        // Simulate Papyrus changing both values externally
        bridge.ModSettings[("RefreshMod", "iFirst:Main")] = 77;
        bridge.ModSettings[("RefreshMod", "iSecond:Main")] = 88;
        model.RefreshFromBridge();

        Assert.Equal(55, first.CurrentValue);  // pending user edit preserved
        Assert.Equal(88, second.CurrentValue); // external change picked up live
    }

    [Fact]
    public void GmstSettings_HonorsLiveGameSettingOverrides()
    {
        var overrides = OpenCommonwealth.Services.Ui.Character.GameSettingOverrides.Current;
        const string fKey = "fMcmTestFloatOverride";
        const string iKey = "iMcmTestIntOverride";
        const string sKey = "sMcmTestStringOverride";
        try
        {
            overrides.Set(fKey, 3.75f);
            overrides.Set(iKey, 42);
            overrides.Set(sKey, "Custom Text");

            Assert.Equal(3.75f, OpenCommonwealth.Services.Ui.Records.GmstSettings.Float(null!, fKey, 1.0f));
            Assert.Equal(42, OpenCommonwealth.Services.Ui.Records.GmstSettings.Int(null!, iKey));
            Assert.Equal("Custom Text", OpenCommonwealth.Services.Ui.Records.GmstSettings.Text(null!, sKey));
        }
        finally
        {
            overrides.Reset(fKey);
            overrides.Reset(iKey);
            overrides.Reset(sKey);
        }
    }
}
