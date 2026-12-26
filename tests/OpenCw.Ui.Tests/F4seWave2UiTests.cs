using System;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Ui.DevConsole;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class F4seWave2UiTests
{
    [Fact]
    public void ExtendedDialogue_SupportsMoreThanFourChoicesAndListNavigation()
    {
        var choices = Enumerable.Range(1, 7)
            .Select(i => new DialogueChoice($"Short {i}", FullText: $"Full dialogue reply number {i}"))
            .ToList();
        var node = new DialogueNode("n1", "Codsworth", "", choices);
        var session = new DialogueSession(node, extendedMode: true);

        Assert.True(session.IsExtendedMode);
        Assert.Equal(7, session.ActiveSlotCount);
        Assert.Equal(7, session.AllSlots().Count);
        Assert.Equal("Full dialogue reply number 6", session.Slot(5).Choice!.Label(full: true));

        Assert.Equal(0, session.FocusedSlot);
        Assert.True(session.FocusNext());
        Assert.Equal(1, session.FocusedSlot);
        Assert.True(session.FocusPrevious());
        Assert.Equal(0, session.FocusedSlot);

        int chosenSlot = -1;
        session.ChoiceSelected += (_, slot) => chosenSlot = slot;
        Assert.True(session.Choose(6));
        session.Tick(DialogueSession.OthersFadeOutSeconds + 0.01);
        Assert.Equal(6, chosenSlot);
    }

    [Fact]
    public void FallSouls_UnpausedMenuPolicy_RespectsSettingAndKeepsPauseMenusPaused()
    {
        var store = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());

        Assert.False(UnpausedMenuPolicy.IsEnabled(store));
        Assert.False(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("pipboy", store));

        store.Adopt(UnpausedMenuPolicy.SettingId, SettingValue.Toggle(true));
        Assert.True(UnpausedMenuPolicy.IsEnabled(store));
        Assert.True(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("pipboy", store));
        Assert.True(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("container", store));
        Assert.True(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("lockpicking", store));

        // Safety: pause/main/console/settings menus must ALWAYS remain paused
        Assert.False(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("pause_menu", store));
        Assert.False(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("main_menu", store));
        Assert.False(UnpausedMenuPolicy.ShouldKeepWorldUnpaused("console_menu", store));
    }

    [Fact]
    public void UnlimitedSurvivalMode_TogglesSaveFastTravelAndConsoleRules()
    {
        var store = new SettingsModel(DefaultSettingDefs.All, new InMemoryFileStore());

        Assert.False(SurvivalRulesPolicy.CanManualSave("survival", store));
        Assert.False(SurvivalRulesPolicy.CanFastTravel("survival", store));
        Assert.True(SurvivalRulesPolicy.CanOpenConsole("survival", store));

        store.Adopt(SurvivalRulesPolicy.AllowSavesSettingId, SettingValue.Toggle(true));
        store.Adopt(SurvivalRulesPolicy.AllowFastTravelSettingId, SettingValue.Toggle(true));
        store.Adopt(SurvivalRulesPolicy.AllowConsoleSettingId, SettingValue.Toggle(false));

        Assert.True(SurvivalRulesPolicy.CanManualSave("survival", store));
        Assert.True(SurvivalRulesPolicy.CanFastTravel("survival", store));
        Assert.False(SurvivalRulesPolicy.CanOpenConsole("survival", store));

        var restrictedRows = SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, true, "survival", true, allowSurvivalSaves: false);
        var unlockedRows = SettingsPanelRows.Rows(SettingsPanelRows.GameplayCategory, true, "survival", true, allowSurvivalSaves: true);
        Assert.True(unlockedRows.Count > restrictedRows.Count);
    }

    [Fact]
    public void BetterConsole_TargetInspector_FormatsSelectedReferenceMetadata()
    {
        var emptyText = ConsoleTargetInspector.Format(null);
        Assert.Contains("No reference selected", emptyText, StringComparison.OrdinalIgnoreCase);

        var target = new ConsoleTarget(
            Id: "0001A4D7",
            Name: "Codsworth",
            BaseFormId: "0001CA7D",
            EditorId: "CompanionCodsworth",
            PluginName: "Fallout4.esm",
            RecordType: "NPC_");

        var text = ConsoleTargetInspector.Format(target);
        Assert.Contains("Codsworth", text);
        Assert.Contains("0001A4D7", text);
        Assert.Contains("0001CA7D", text);
        Assert.Contains("CompanionCodsworth", text);
        Assert.Contains("Fallout4.esm", text);
        Assert.Contains("NPC_", text);
    }

    [Fact]
    public void Catalog_ClassifiesWave2PluginsAsEmulateBuiltIn()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? catalogPath = null;
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "data", "mod_compat_catalog.json");
            if (File.Exists(candidate))
            {
                catalogPath = candidate;
                break;
            }
        }
        var catalog = catalogPath is not null && File.Exists(catalogPath)
            ? ModCompatibilityCatalog.LoadFromFile(catalogPath)
            : ModCompatibilityCatalog.BuiltIn();

        string[] wave2Ids = { "extended-dialogue-interface", "fallsouls", "unlimited-survival-mode", "better-console" };
        foreach (var id in wave2Ids)
        {
            var rule = Assert.Single(catalog.Rules, r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ModCompatibilityAction.EmulateBuiltIn, rule.Action);
        }
    }
}
