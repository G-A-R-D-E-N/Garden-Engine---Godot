using System;
using System.IO;
using System.Text;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmConfigParserTests
{
    [Fact]
    public void Parse_V1SinglePageConfig_WithCommentsAndTrailingCommas()
    {
        const string json = """
        {
          // V1 Fallout 4 MCM config
          "modName": "SimSettlements",
          "displayName": "Sim Settlements",
          "minMcmVersion": 2,
          "pluginRequirements": ["SimSettlements.esm",],
          "content": [
            {
              "text": "General",
              "type": "section",
            },
            {
              "id": "bEnableAutoUpgrade:Main",
              "text": "Auto Upgrade",
              "type": "switcher",
              "help": "Automatically upgrade plots.",
              "groupControl": 1,
              "valueOptions": {
                "sourceType": "ModSettingBool",
                "defaultValue": true,
              },
            },
            {
              "id": "fTaxRate:Economy",
              "text": "Tax Rate",
              "type": "slider",
              "groupCondition": 1,
              "valueOptions": {
                "sourceType": "ModSettingFloat",
                "min": 0.0,
                "max": 25.0,
                "step": 0.5,
                "formatString": "{1}%",
                "defaultValue": 5.0,
              },
            },
          ],
        }
        """;

        var entry = McmConfigParser.Parse(json, loadOrderIndex: 7, pluginKind: McmPluginKind.Esm);

        Assert.Equal("SimSettlements", entry.ModId);
        Assert.Equal("Sim Settlements", entry.DisplayName);
        Assert.Equal("SimSettlements.esm", entry.PluginFileName);
        Assert.Equal(2, entry.MinMcmVersion);
        Assert.Equal(7, entry.LoadOrderIndex);
        Assert.Equal(McmPluginKind.Esm, entry.PluginKind);
        Assert.True(entry.HasMcmJson);
        Assert.Single(entry.Pages);

        var page = entry.Pages[0];
        Assert.Equal("main", page.Id);
        Assert.Equal(3, page.Controls.Count);

        Assert.Equal(McmControlKind.Header, page.Controls[0].Kind);
        Assert.False(page.Controls[0].IsInteractive);

        var toggle = page.Controls[1];
        Assert.Equal("bEnableAutoUpgrade:Main", toggle.Id);
        Assert.Equal(McmControlKind.Switcher, toggle.Kind);
        Assert.Equal(McmValueSourceKind.ModSettingBool, toggle.SourceKind);
        Assert.Equal(1, toggle.GroupControl);
        Assert.Equal(true, toggle.DefaultValue);

        var slider = page.Controls[2];
        Assert.Equal(McmControlKind.Slider, slider.Kind);
        Assert.Equal(1, slider.GroupCondition);
        Assert.Equal(0.0, slider.Min);
        Assert.Equal(25.0, slider.Max);
        Assert.Equal(0.5, slider.Step);
        Assert.Equal("{1}%", slider.ValueFormat);
        Assert.Equal(5.0, slider.DefaultValue);
    }

    [Fact]
    public void Parse_V2MultiPageConfig_WithActionsDropdownHotkeyAndTranslations()
    {
        var translations = McmConfigParser.ParseTranslations(
            "$MOD_TITLE\tTactical Reload\n" +
            "$PAGE_KEYS\tKeybinds\n" +
            "$OPT_LOW\tLow\n" +
            "$OPT_HIGH\tHigh\n" +
            "$BTN_RESET\tReset Now\n" +
            "$HELP_RESET\tResets all runtime state.\n");

        const string json = """
        {
          "modName": "TacticalReload",
          "displayName": "$MOD_TITLE",
          "minMcmVersion": 4,
          "pages": [
            {
              "id": "general",
              "pageDisplayName": "General",
              "content": [
                {
                  "id": "iQuality:Display",
                  "text": "Quality",
                  "type": "dropdown",
                  "valueOptions": {
                    "sourceType": "GlobalValue",
                    "sourceForm": "TacticalReload.esp|000801",
                    "options": ["$OPT_LOW", "$OPT_HIGH"],
                    "defaultValue": 1
                  }
                },
                {
                  "id": "resetBtn",
                  "text": "$BTN_RESET",
                  "help": "$HELP_RESET",
                  "type": "button",
                  "action": {
                    "type": "CallFunction",
                    "form": "TacticalReload.esp|000800",
                    "script": "TR_MainQuest",
                    "function": "ResetAll",
                    "params": [true, 42]
                  }
                }
              ]
            },
            {
              "id": "keys",
              "pageDisplayName": "$PAGE_KEYS",
              "content": [
                {
                  "id": "QuickReload",
                  "text": "Quick Reload",
                  "type": "hotkey"
                }
              ]
            }
          ]
        }
        """;

        var entry = McmConfigParser.Parse(json, translations);

        Assert.Equal("Tactical Reload", entry.DisplayName);
        Assert.Equal(2, entry.Pages.Count);
        Assert.Equal("General", entry.Pages[0].Title);
        Assert.Equal("Keybinds", entry.Pages[1].Title);

        var dropdown = entry.Pages[0].Controls[0];
        Assert.Equal(McmControlKind.Dropdown, dropdown.Kind);
        Assert.Equal(McmValueSourceKind.GlobalValue, dropdown.SourceKind);
        Assert.Equal("TacticalReload.esp|000801", dropdown.SourceForm);
        Assert.Equal(new[] { "Low", "High" }, dropdown.Options);
        Assert.Equal(1, dropdown.DefaultValue);

        var button = entry.Pages[0].Controls[1];
        Assert.Equal("Reset Now", button.Text);
        Assert.Equal("Resets all runtime state.", button.HelpText);
        Assert.NotNull(button.ActionDef);
        Assert.Equal(McmActionType.CallFunction, button.ActionDef!.Type);
        Assert.Equal("TR_MainQuest", button.ActionDef.Script);
        Assert.Equal("ResetAll", button.ActionDef.Function);
        Assert.Equal(2, button.ActionDef.Params.Count);
        Assert.Equal(true, button.ActionDef.Params[0]);
        Assert.Equal(42, button.ActionDef.Params[1]);

        var hotkey = entry.Pages[1].Controls[0];
        Assert.Equal(McmControlKind.Hotkey, hotkey.Kind);
        Assert.Equal(McmValueSourceKind.Hotkey, hotkey.SourceKind);
    }

    [Fact]
    public void ParseTranslationsFile_ReadsUtf16LeWithBom()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mcm_trans_{Guid.NewGuid():N}.txt");
        try
        {
            var content = "; comment\r\n$HELLO\tHello Wasteland\r\n$BYE\tGoodbye\r\n";
            File.WriteAllText(tempFile, content, Encoding.Unicode);

            var map = McmConfigParser.ParseTranslationsFile(tempFile);
            Assert.Equal("Hello Wasteland", map["$HELLO"]);
            Assert.Equal("Goodbye", map["$bye"]);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void Parse_GroupControlAndGroupCondition_SupportsNumericStringBoolAndArrays()
    {
        var json = """
        {
          "modName": "GroupEdgeMod",
          "content": [
            { "id": "toggleA", "type": "switcher", "text": "A", "groupControl": "alpha" },
            { "id": "toggleB", "type": "switcher", "text": "B", "groupControl": 2 },
            { "id": "depNamed", "type": "slider", "text": "Named", "groupCondition": "alpha" },
            { "id": "depInverted", "type": "slider", "text": "Inverted", "groupCondition": "!alpha" },
            { "id": "depArray", "type": "slider", "text": "Multi", "groupCondition": ["alpha", -2] },
            { "id": "depBool", "type": "slider", "text": "BoolFalse", "groupCondition": false }
          ]
        }
        """;

        var entry = McmConfigParser.Parse(json);
        var controls = entry.Pages[0].Controls;

        Assert.Equal("alpha", controls[0].GroupControlKey);
        Assert.Equal(2, controls[1].GroupControl);
        Assert.Equal("2", controls[1].GroupControlKey);
        Assert.Equal(new[] { "alpha" }, controls[2].GroupConditions);
        Assert.Equal(new[] { "!alpha" }, controls[3].GroupConditions);
        Assert.Equal(new[] { "alpha", "-2" }, controls[4].GroupConditions);
        Assert.Equal(-2, controls[4].GroupCondition);
        Assert.Equal(new[] { "false" }, controls[5].GroupConditions);
    }
}
