using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmConfigFileParserTests : IDisposable
{
    private readonly string _tempRoot;

    public McmConfigFileParserTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"GardenMcmCfgTests_{Guid.NewGuid():N}");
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
    public void ParseIni_ParsesSectionsTypedValuesAndSkipsComments()
    {
        const string ini = """
            ; top comment
            # hash comment
            [General]
            bEnabled=1
            iMaxCount = 25
            fScale = 1.5
            sMode = Tactical

            [Debug]
            Verbose=false
            """;

        var entries = McmConfigFileParser.ParseIni(ini);
        Assert.Equal(5, entries.Count);

        Assert.Equal(new McmConfigEntry("General", "bEnabled", "1", McmConfigValueKind.Bool, true), entries[0]);
        Assert.Equal(new McmConfigEntry("General", "iMaxCount", "25", McmConfigValueKind.Int, 25L), entries[1]);
        Assert.Equal(new McmConfigEntry("General", "fScale", "1.5", McmConfigValueKind.Float, 1.5), entries[2]);
        Assert.Equal(new McmConfigEntry("General", "sMode", "Tactical", McmConfigValueKind.String, "Tactical"), entries[3]);
        Assert.Equal(new McmConfigEntry("Debug", "Verbose", "false", McmConfigValueKind.Bool, false), entries[4]);

        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var page = McmConfigFileParser.BuildPage("ini", "INI", "MyMod.ini", McmConfigFileFormat.Ini, entries, defaults);
        Assert.NotNull(page);
        Assert.Equal(5, defaults.Count);
        Assert.Equal(3, page!.Controls.Count(c => c.Kind is McmControlKind.Slider or McmControlKind.Switcher && c.Text is "bEnabled" or "iMaxCount" or "fScale"));
        Assert.Equal(McmControlKind.Switcher, page.Controls.First(c => c.Text == "bEnabled").Kind);
        Assert.Equal(McmControlKind.Slider, page.Controls.First(c => c.Text == "iMaxCount").Kind);
        Assert.Equal(McmControlKind.Text, page.Controls.First(c => c.Text.StartsWith("sMode", StringComparison.Ordinal)).Kind);
    }

    [Fact]
    public void ParseToml_Buffout4Style_ParsesPatchesFixesCompatibilityAndInlineComments()
    {
        const string toml = """
            # Buffout 4 style configuration
            [Patches]
            Achievements = true # re-enable achievements
            BSMTAManager = false
            MemoryManager = true
            MaxStdIO = 2_048
            HavokMemorySystem = true
            ScaleformAllocator = true

            [Fixes]
            ActorIsHostileToActor = true
            CellInit = true
            SafeExit = true
            SpeedMultiplier = 1.25 # floating point

            [Compatibility]
            F4EE = false
            LogPath = "My Games\\Fallout4\\F4SE" # keep escaped slash and # in quotes
            """;

        var entries = McmConfigFileParser.ParseToml(toml);
        Assert.True(entries.Count >= 12);

        var ach = entries.Single(e => e.Section == "Patches" && e.Key == "Achievements");
        Assert.Equal(McmConfigValueKind.Bool, ach.Kind);
        Assert.Equal(true, ach.TypedValue);

        var maxStdIo = entries.Single(e => e.Section == "Patches" && e.Key == "MaxStdIO");
        Assert.Equal(McmConfigValueKind.Int, maxStdIo.Kind);
        Assert.Equal(2048L, maxStdIo.TypedValue);
        Assert.Equal("2048", maxStdIo.RawValue);

        var speed = entries.Single(e => e.Section == "Fixes" && e.Key == "SpeedMultiplier");
        Assert.Equal(McmConfigValueKind.Float, speed.Kind);
        Assert.Equal(1.25, speed.TypedValue);

        var logPath = entries.Single(e => e.Section == "Compatibility" && e.Key == "LogPath");
        Assert.Equal(McmConfigValueKind.String, logPath.Kind);
        Assert.Equal(@"My Games\Fallout4\F4SE", logPath.TypedValue);

        var page = McmConfigFileParser.BuildPage("cfg_toml", "TOML", "Buffout4.toml", McmConfigFileFormat.Toml, entries);
        Assert.NotNull(page);
        Assert.All(page!.Controls.Where(c => c.IsInteractive), c =>
        {
            Assert.Equal(McmValueSourceKind.ModToml, c.SourceKind);
            Assert.Equal("Buffout4.toml", c.SourceForm);
        });
    }

    [Fact]
    public void ParseJson_NestedScalarSettings_FlattensAndAllowsCommentsTrailingCommas()
    {
        const string json = """
            {
              // FallUI-style config
              "General": {
                "bEnabled": true,
                "fOpacity": 0.85,
                "iRows": 12,
                "sTheme": "Amber",
              },
              "HUD": {
                "ShowCompass": false,
                "Tags": ["a", "b", "c"],
              },
              "Complex": {
                "Items": [ { "id": 1 }, { "id": 2 } ]
              }
            }
            """;

        var entries = McmConfigFileParser.ParseJson(json);
        Assert.Equal(6, entries.Count);

        var enabled = entries.Single(e => e.Section == "General" && e.Key == "bEnabled");
        Assert.Equal(McmConfigValueKind.Bool, enabled.Kind);
        Assert.Equal(true, enabled.TypedValue);

        var opacity = entries.Single(e => e.Section == "General" && e.Key == "fOpacity");
        Assert.Equal(McmConfigValueKind.Float, opacity.Kind);
        Assert.Equal(0.85, opacity.TypedValue);

        var rows = entries.Single(e => e.Section == "General" && e.Key == "iRows");
        Assert.Equal(McmConfigValueKind.Int, rows.Kind);
        Assert.Equal(12L, rows.TypedValue);

        var showCompass = entries.Single(e => e.Section == "HUD" && e.Key == "ShowCompass");
        Assert.Equal(McmConfigValueKind.Bool, showCompass.Kind);
        Assert.Equal(false, showCompass.TypedValue);

        // Object arrays are skipped.
        Assert.DoesNotContain(entries, e => e.Key == "Items");
    }

    [Fact]
    public void ParseJson_SkipGuards_RejectLargeFilesAndExcessiveSettings()
    {
        // 1. > 256 KB file guard
        var hugePath = Path.Combine(_tempRoot, "huge.json");
        var padding = new string('x', (int)McmConfigFileParser.MaxJsonFileBytes + 64);
        File.WriteAllText(hugePath, $"{{\"big\":\"{padding}\"}}", new UTF8Encoding(false));
        Assert.Empty(McmConfigFileParser.ParseFile(hugePath, McmConfigFileFormat.Json));

        // 2. > 200 scalar settings guard
        var sb = new StringBuilder();
        sb.Append('{');
        for (var i = 0; i < McmConfigFileParser.MaxJsonSettings + 10; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($"\"k{i}\":{i}");
        }
        sb.Append('}');
        Assert.Empty(McmConfigFileParser.ParseJson(sb.ToString()));
    }

    [Theory]
    [InlineData(McmConfigFileFormat.Ini, "test.ini")]
    [InlineData(McmConfigFileFormat.Toml, "test.toml")]
    [InlineData(McmConfigFileFormat.Json, "test.json")]
    public void OverrideSaveAndLoad_RoundTripsAtomicallyWithoutBom(McmConfigFileFormat format, string fileName)
    {
        var path = Path.Combine(_tempRoot, "overrides", fileName);
        var original = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Enabled:General"] = "true",
            ["Count:General"] = "42",
            ["Scale:Display"] = "1.5",
        };

        McmConfigFileParser.SaveOverridesAtomic(path, original, format);
        Assert.True(File.Exists(path));

        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "Override file must be UTF-8 without BOM.");

        var loaded = McmConfigFileParser.LoadOverrides(path, format);
        Assert.Equal("true", loaded["Enabled:General"]);
        Assert.Equal("42", loaded["Count:General"]);
        Assert.Equal("1.5", loaded["Scale:Display"]);
    }

    [Fact]
    public void SkippedIniFilter_RejectsMetaAndLegacyMcmFiles()
    {
        Assert.True(McmConfigFileParser.IsSkippedIniFile("meta.ini"));
        Assert.True(McmConfigFileParser.IsSkippedIniFile(@"C:\Mods\Foo\META.INI"));
        Assert.True(McmConfigFileParser.IsSkippedIniFile("mcm.ini"));
        Assert.True(McmConfigFileParser.IsSkippedIniFile("ModConfigurationMenu.ini"));
        Assert.False(McmConfigFileParser.IsSkippedIniFile("Buffout4.ini"));
    }

    [Fact]
    public void Categorizer_AndModel_HandlePluginlessTomlJsonAndAssetMods()
    {
        var tomlEntries = McmConfigFileParser.ParseToml("[Patches]\nAchievements = true\nMaxStdIO = 2048\n");
        var tomlPage = McmConfigFileParser.BuildPage("cfg_toml", "TOML", "Buffout4.toml", McmConfigFileFormat.Toml, tomlEntries)!;
        var buffout = new McmModEntry
        {
            ModId = "Buffout4",
            DisplayName = "Buffout 4",
            PluginKind = McmPluginKind.Virtual,
            SourceBadge = "F4SE",
            Pages = new[] { tomlPage },
        };

        var texturePack = new McmModEntry
        {
            ModId = "FlaconOil4K",
            DisplayName = "FlaconOil 4K Textures",
            PluginKind = McmPluginKind.Virtual,
            SourceBadge = "ASSETS",
            AssetSummary = "Textures: 1200",
        };

        var hudJsonEntries = McmConfigFileParser.ParseJson("{\"HUD\":{\"Opacity\":0.75}}");
        var hudPage = McmConfigFileParser.BuildPage("cfg_json", "JSON", "HudConfig.json", McmConfigFileFormat.Json, hudJsonEntries)!;
        var customHud = new McmModEntry
        {
            ModId = "CustomPanel",
            DisplayName = "Custom Panel",
            PluginKind = McmPluginKind.Virtual,
            SourceBadge = "JSON",
            Pages = new[] { hudPage },
        };

        Assert.Equal(McmCategorizer.GameplayId, McmCategorizer.Categorize(buffout).Id);
        Assert.Equal(McmCategorizer.GeneralId, McmCategorizer.Categorize(texturePack).Id);
        Assert.Equal(McmCategorizer.AutoExposedId, McmCategorizer.Categorize(customHud).Id);

        var bridge = new FakeConfigBridge();
        var model = new McmModel(new[] { buffout, customHud }, bridge);
        model.SelectMod(buffout);
        var achCtrl = buffout.Pages[0].Controls.Single(c => c.Text == "Achievements");
        Assert.True(model.SetControlValue(achCtrl, false));
        Assert.Equal(1, model.ApplyAll());
        Assert.Equal("False", bridge.ConfigValues["Buffout4|Buffout4.toml|Achievements:Patches"]);

        // One-click reset restores default value.
        model.SelectControl(achCtrl);
        Assert.True(model.ResetSelectedControl());
        Assert.Equal(1, model.ApplyAll());
        Assert.Equal("True", bridge.ConfigValues["Buffout4|Buffout4.toml|Achievements:Patches"]);
    }

    private sealed class FakeConfigBridge : IMcmValueBridge
    {
        public Dictionary<string, string> ConfigValues { get; } = new(StringComparer.OrdinalIgnoreCase);

        public object? ReadModSetting(string modId, string settingId, McmValueSourceKind kind) => null;
        public void WriteModSetting(string modId, string settingId, McmValueSourceKind kind, object? value) { }
        public float? ReadGlobalValue(string sourceForm) => null;
        public bool WriteGlobalValue(string sourceForm, float value) => false;
        public object? ReadGameSetting(string settingName) => null;
        public bool WriteGameSetting(string settingName, object? value) => false;
        public object? ReadPropertyValue(string sourceForm, string? scriptName, string propertyName, McmValueSourceKind kind) => null;
        public bool WritePropertyValue(string sourceForm, string? scriptName, string propertyName, McmValueSourceKind kind, object? value) => false;
        public string? ReadModIni(string modId, string settingId) => null;
        public void WriteModIni(string modId, string settingId, string value) { }
        public int ReadKeybind(string modId, string keybindId) => 0;
        public void WriteKeybind(string modId, string keybindId, int keyCode) { }
        public bool InvokeAction(McmModEntry mod, McmControl control, McmActionDef action) => false;

        public string? ReadModConfig(string modId, string fileName, string settingId, McmValueSourceKind kind) =>
            ConfigValues.TryGetValue($"{modId}|{fileName}|{settingId}", out var val) ? val : null;

        public void WriteModConfig(string modId, string fileName, string settingId, McmValueSourceKind kind, string value) =>
            ConfigValues[$"{modId}|{fileName}|{settingId}"] = value;
    }
}
