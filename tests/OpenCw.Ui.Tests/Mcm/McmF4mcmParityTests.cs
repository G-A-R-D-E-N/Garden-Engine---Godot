using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmF4mcmParityTests : IDisposable
{
    private readonly string _tempRoot;

    public McmF4mcmParityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "OpenCwMcmParity_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void ParseKeybinds_ParsesAllActionTypesAndTranslations()
    {
        const string json = """
        {
          "modName": "DemoMod",
          "keybinds": [
            {
              "id": "toggle_ui",
              "desc": "$ToggleDesc",
              "action": {
                "type": "CallFunction",
                "form": "DemoMod.esp|000800",
                "script": "DemoScript",
                "function": "Toggle",
                "params": [true, 42]
              }
            },
            {
              "id": "run_cmd",
              "desc": "Run God Mode",
              "action": {
                "type": "RunConsoleCommand",
                "command": "tgm"
              }
            },
            {
              "id": "hold_sprint",
              "desc": "Hold Sprint",
              "action": {
                "type": "SendEvent",
                "eventName": "OnCustomSprint"
              }
            }
          ]
        }
        """;

        var translations = McmConfigParser.ParseTranslations("$ToggleDesc\tToggle Interface");
        var parsed = McmConfigParser.ParseKeybinds(json, translations);

        Assert.Equal("DemoMod", parsed.ModName);
        Assert.Equal(3, parsed.Keybinds.Count);

        Assert.Equal("toggle_ui", parsed.Keybinds[0].Id);
        Assert.Equal("Toggle Interface", parsed.Keybinds[0].Description);
        Assert.Equal(McmActionType.CallFunction, parsed.Keybinds[0].Action.Type);
        Assert.Equal("DemoMod.esp|000800", parsed.Keybinds[0].Action.Form);
        Assert.Equal("DemoScript", parsed.Keybinds[0].Action.Script);
        Assert.Equal("Toggle", parsed.Keybinds[0].Action.Function);
        Assert.Equal(2, parsed.Keybinds[0].Action.Params.Count);

        Assert.Equal("run_cmd", parsed.Keybinds[1].Id);
        Assert.Equal(McmActionType.RunConsoleCommand, parsed.Keybinds[1].Action.Type);
        Assert.Equal("tgm", parsed.Keybinds[1].Action.Command);

        Assert.Equal("hold_sprint", parsed.Keybinds[2].Id);
        Assert.Equal(McmActionType.SendEvent, parsed.Keybinds[2].Action.Type);
        Assert.Equal("OnCustomSprint", parsed.Keybinds[2].Action.EventName);
    }

    [Fact]
    public void ParseConfig_ParsesRunConsoleCommandAndOptionsFormList()
    {
        const string json = """
        {
          "modName": "FormListMod",
          "displayName": "FormList Mod",
          "content": [
            {
              "id": "dd_choice",
              "text": "Preset",
              "type": "dropdown",
              "valueOptions": {
                "sourceType": "ModSettingInt",
                "formList": "FormListMod.esp|001234",
                "defaultValue": 0
              }
            },
            {
              "id": "btn_cmd",
              "text": "Toggle Collisions",
              "type": "button",
              "action": {
                "type": "RunConsoleCommand",
                "command": "tcl"
              }
            }
          ]
        }
        """;

        var mod = McmConfigParser.Parse(json);
        var controls = mod.Pages[0].Controls;

        Assert.Equal("FormListMod.esp|001234", controls[0].OptionsFormList);
        Assert.Equal(McmActionType.RunConsoleCommand, controls[1].ActionDef?.Type);
        Assert.Equal("tcl", controls[1].ActionDef?.Command);
    }

    [Fact]
    public void McmIniStore_PersistsModifierKeybindsAndReadsLegacyKeyField()
    {
        var store = new McmIniStore(_tempRoot);
        var binding = new McmKeybindBinding(4194337, McmKeyModifiers.Ctrl | McmKeyModifiers.Shift);

        store.SetKeybindBinding("DemoMod", "QuickSave", binding);
        Assert.Equal(4194337, store.GetKeybind("DemoMod", "QuickSave"));
        Assert.Equal(binding, store.GetKeybindBinding("DemoMod", "QuickSave"));

        // Verify persisted JSON structure uses keycode + modifiers
        using (var jsonStream = File.OpenRead(store.KeybindsFilePath))
        using (var doc = JsonDocument.Parse(jsonStream))
        {
            var entry = doc.RootElement.GetProperty("keybinds")[0];
            Assert.Equal(4194337, entry.GetProperty("keycode").GetInt32());
            Assert.Equal((int)(McmKeyModifiers.Ctrl | McmKeyModifiers.Shift), entry.GetProperty("modifiers").GetInt32());
        }

        // Verify reload from disk
        var reloaded = new McmIniStore(_tempRoot);
        Assert.Equal(binding, reloaded.GetKeybindBinding("DemoMod", "QuickSave"));

        // Verify backward compatibility with legacy { "key": ... } entries
        var legacyJson = """
        {
          "keybinds": [
            { "key": 65, "modName": "LegacyMod", "id": "OldBind" }
          ]
        }
        """;
        File.WriteAllText(store.KeybindsFilePath, legacyJson);
        reloaded.Reload();
        Assert.Equal(new McmKeybindBinding(65, McmKeyModifiers.None), reloaded.GetKeybindBinding("LegacyMod", "OldBind"));
    }

    [Fact]
    public void McmModel_HotkeyConflicts_AreModifierAware()
    {
        var store = new McmIniStore(_tempRoot);
        var hkPlain = new McmControl { Id = "hk_plain", Text = "Plain F6", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey };
        var hkCtrl1 = new McmControl { Id = "hk_ctrl1", Text = "Ctrl+F6 A", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey };
        var hkCtrl2 = new McmControl { Id = "hk_ctrl2", Text = "Ctrl+F6 B", Kind = McmControlKind.Hotkey, SourceKind = McmValueSourceKind.Hotkey };

        var mod = new McmModEntry
        {
            ModId = "ConflictMod",
            DisplayName = "Conflict Mod",
            Pages = new[] { new McmPage { Id = "main", Title = "Main", Controls = new[] { hkPlain, hkCtrl1, hkCtrl2 } } },
        };

        var model = new McmModel(new[] { mod }, bridge: null);
        model.SelectMod(mod);

        model.SelectControl(hkPlain);
        model.BeginHotkeyCapture();
        Assert.True(model.CommitHotkey(65, McmKeyModifiers.None));

        model.SelectControl(hkCtrl1);
        model.BeginHotkeyCapture();
        Assert.True(model.CommitHotkey(65, McmKeyModifiers.Ctrl));

        // Plain F6 and Ctrl+F6 must NOT conflict
        Assert.False(model.HasHotkeyConflict(hkPlain));
        Assert.False(model.HasHotkeyConflict(hkCtrl1));

        // Second Ctrl+F6 MUST conflict with first Ctrl+F6, and still NOT with plain F6
        model.SelectControl(hkCtrl2);
        model.BeginHotkeyCapture();
        Assert.True(model.CommitHotkey(65, McmKeyModifiers.Ctrl));

        Assert.False(model.HasHotkeyConflict(hkPlain));
        var conflicts = model.GetHotkeyConflicts(hkCtrl1);
        Assert.Single(conflicts);
        Assert.Same(hkCtrl2, conflicts[0].Control);
        Assert.Equal(McmKeyModifiers.Ctrl, conflicts[0].Modifiers);

        // Encoding round-trip sanity check
        Assert.Equal("65|2", new McmKeybindBinding(65, McmKeyModifiers.Ctrl).Encode());
        Assert.Equal(new McmKeybindBinding(65, McmKeyModifiers.Ctrl), McmKeybindBinding.Decode("65|2"));
        Assert.Equal(McmKeybindBinding.Empty, McmKeybindBinding.Decode(0));
        _ = store;
    }

    [Fact]
    public void ModDetectionService_DetectsMcmKeybindsJson()
    {
        var modRoot = Path.Combine(_tempRoot, "Data");
        var cfgDir = Path.Combine(modRoot, "MCM", "Config", "DemoMod");
        Directory.CreateDirectory(cfgDir);
        File.WriteAllText(Path.Combine(cfgDir, "config.json"), "{\"modName\":\"DemoMod\"}");
        File.WriteAllText(Path.Combine(cfgDir, "keybinds.json"), "{\"modName\":\"DemoMod\",\"keybinds\":[]}");

        var snapshot = ModDetectionService.BuildSnapshot(
            dataRoots: new[] { modRoot },
            gameDataFolder: modRoot);

        var allConfigs = snapshot.Mods.SelectMany(m => m.ConfigFiles).ToList();
        Assert.Contains(allConfigs, c => c.Kind == DetectedConfigKind.McmJson && c.RelativePath.EndsWith("config.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allConfigs, c => c.Kind == DetectedConfigKind.McmKeybinds && c.RelativePath.EndsWith("keybinds.json", StringComparison.OrdinalIgnoreCase));
    }
}
