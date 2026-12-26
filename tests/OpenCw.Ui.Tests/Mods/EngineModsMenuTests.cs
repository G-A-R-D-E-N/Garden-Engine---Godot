using System;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services.Ui.Flow;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Mcm;
using OpenCommonwealth.Services.Ui.Mods;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests.Mods;

public sealed class EngineModsMenuTests
{
    private sealed class TestModProvider : IEngineModProvider
    {
        public void RegisterMods(EngineModRegistry registry)
        {
            registry.Register(new EngineModEntry(
                id: "test.custom.provider",
                name: "Custom Multiplayer Test Mod",
                category: EngineModCategory.Engine,
                summary: "Injected by an external provider.",
                defaultEnabled: false,
                statusBadge: "CUSTOM",
                source: "TestProvider",
                settings: new[]
                {
                    EngineModSetting.Slider("max_players", "Max players", "Session cap.", 4, 2, 16, 2),
                }));
        }
    }

    [Fact]
    public void MainMenu_IncludesModsEntryAndActivatesIt_WhenEnabled()
    {
        var model = new MainMenuModel(new InMemorySaveStore(), extrasLabel: null, showCredits: true, showMods: true);

        var mods = model.Entries.FirstOrDefault(e => e.Action == MainMenuAction.Mods);
        Assert.NotNull(mods);
        Assert.Equal("MODS", mods!.Label);
        Assert.True(mods.Enabled);

        Assert.True(model.Select(MainMenuAction.Mods));
        var activated = model.Activate();
        Assert.NotNull(activated);
        Assert.Equal(MainMenuAction.Mods, activated!.Action);
    }

    [Fact]
    public void PauseMenu_IncludesModsEntryAndTransitionsToModsState()
    {
        var model = new PauseFlowModel(includeGallery: false, includeServices: false, includeCharacter: false)
        {
            ModsAvailable = true,
            LoadOrderAvailable = true,
        };

        Assert.True(model.Open(hasSaves: false));
        var mods = model.Entries.FirstOrDefault(e => e.Action == PauseAction.Mods);
        Assert.NotNull(mods);
        Assert.Equal("MODS", mods!.Label);
        Assert.True(mods.Enabled);

        Assert.True(model.Select(PauseAction.Mods));
        var activated = model.Activate();
        Assert.NotNull(activated);
        Assert.Equal(PauseAction.Mods, activated!.Action);
        Assert.Equal(PauseFlowState.Mods, model.State);

        Assert.True(model.Back());
        Assert.Equal(PauseFlowState.Pause, model.State);
    }

    [Fact]
    public void DefaultRegistry_ContainsAllCoreCategoriesAndSupportsExternalProvider()
    {
        var registry = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
        {
            LegacyMcmDetected = true,
            LoadedPluginCount = 12,
            IncludeSharedExtensions = false,
        });

        Assert.NotEmpty(registry.InCategory(EngineModCategory.Workshop));
        Assert.NotEmpty(registry.InCategory(EngineModCategory.Vehicles));
        Assert.NotEmpty(registry.InCategory(EngineModCategory.F4se));
        Assert.NotEmpty(registry.InCategory(EngineModCategory.Engine));
        Assert.NotEmpty(registry.InCategory(EngineModCategory.InstalledMods));

        var f4se = registry.FindById("garden.f4se.native_compat");
        Assert.NotNull(f4se);
        Assert.Equal("LEGACY MCM SUPPRESSED", f4se!.StatusBadge);

        registry.RegisterProvider(new TestModProvider());
        var custom = registry.FindById("test.custom.provider");
        Assert.NotNull(custom);
        Assert.Equal("CUSTOM", custom!.StatusBadge);
        Assert.False(custom.Enabled);
    }

    [Fact]
    public void MenuModel_FiltersSearchesTogglesStepsAndPersistsRoundTrip()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"garden-engine-mods-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var prefsPath = EngineModsBuiltins.DefaultPrefsPath(tempDir);
        try
        {
            var settingsModel = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());
            var mcmPrefs = new McmUiPrefsStore(tempDir);
            var prefs1 = new EngineModsPrefStore(prefsPath);
            var registry1 = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
            {
                Prefs = prefs1,
                Settings = settingsModel,
                McmPrefs = mcmPrefs,
                IncludeSharedExtensions = false,
            });
            var menu1 = new EngineModsMenuModel(registry1, prefs1);

            Assert.True(menu1.SelectCategory(EngineModCategory.Vehicles));
            Assert.Single(menu1.FilteredEntries);
            Assert.True(menu1.ToggleSelectedEntry());
            Assert.False(registry1.FindById("garden.vehicles.drivables")!.Enabled);

            Assert.True(menu1.StepSetting("garden.vehicles.drivables", "camera_mode", 1));
            Assert.True(menu1.StepSetting("garden.vehicles.drivables", "steering_sensitivity", 1));
            Assert.True(menu1.StepSetting("garden.vehicles.drivables", "steering_sensitivity", 1));
            Assert.True(menu1.SetSettingValue(
                "garden.workshop.enhancements",
                "gameplay.workshop_power_overload",
                EngineModValue.FromBool(false)));
            Assert.False(settingsModel.Value("gameplay.workshop_power_overload").Flag);

            menu1.SetSearchQuery("steering");
            Assert.Single(menu1.FilteredEntries);
            Assert.Equal("garden.vehicles.drivables", menu1.SelectedEntry!.Id);

            // Reload from disk and verify round-trip persistence.
            var prefs2 = new EngineModsPrefStore(prefsPath);
            var registry2 = EngineModsBuiltins.CreateDefaultRegistry(new EngineModsRuntimeContext
            {
                Prefs = prefs2,
                IncludeSharedExtensions = false,
            });
            var vehicles2 = registry2.FindById("garden.vehicles.drivables")!;
            Assert.False(vehicles2.Enabled);
            Assert.Equal("first_person", vehicles2.Settings.Single(s => s.Id == "camera_mode").Value.TextValue);
            Assert.Equal(1.1, vehicles2.Settings.Single(s => s.Id == "steering_sensitivity").Value.NumberValue, precision: 3);

            var menu2 = new EngineModsMenuModel(registry2, prefs2);
            menu2.ResetAll();
            Assert.True(vehicles2.Enabled);
            Assert.Equal("chase", vehicles2.Settings.Single(s => s.Id == "camera_mode").Value.TextValue);
            Assert.Equal(1.0, vehicles2.Settings.Single(s => s.Id == "steering_sensitivity").Value.NumberValue, precision: 3);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
