using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.Mcm;

public sealed class McmUiPrefsAndFoldersTests : IDisposable
{
    private readonly string _tempRoot;

    public McmUiPrefsAndFoldersTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"GardenMcmPrefsTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void PrefsStore_InMemory_DefaultsAndMutationsWork()
    {
        var store = new McmUiPrefsStore();

        Assert.Null(store.SettingsPath);
        Assert.True(store.GroupByFolders);
        Assert.Equal(McmColorTag.None, store.GetColor("MyMod"));
        Assert.False(store.IsPinned("MyMod"));
        Assert.Null(store.GetCategoryOverride("MyMod"));
        Assert.False(store.IsFolderCollapsed("gameplay"));

        store.SetColor("MyMod", McmColorTag.Brass);
        Assert.Equal(McmColorTag.Brass, store.GetColor("mymod"));

        store.SetColor("MYMOD", McmColorTag.None);
        Assert.Equal(McmColorTag.None, store.GetColor("MyMod"));
        Assert.Empty(store.ModColors);

        Assert.True(store.TogglePin("MyMod"));
        Assert.True(store.IsPinned("MYMOD"));
        Assert.False(store.TogglePin("mymod"));
        Assert.False(store.IsPinned("MyMod"));

        store.SetCategoryOverride("MyMod", "ui_audio");
        Assert.Equal("ui_audio", store.GetCategoryOverride("MYMOD"));
        store.SetCategoryOverride("MyMod", "   ");
        Assert.Null(store.GetCategoryOverride("MyMod"));

        Assert.True(store.ToggleFolderCollapsed("gameplay"));
        Assert.True(store.IsFolderCollapsed("GAMEPLAY"));
        store.SetFolderCollapsed("gameplay", false);
        Assert.False(store.IsFolderCollapsed("gameplay"));

        store.SetGroupByFolders(false);
        Assert.False(store.GroupByFolders);

        // Saving in-memory store is a safe no-op.
        store.Save();
    }

    [Fact]
    public void PrefsStore_PersistsAtomicallyWithoutBom_AndRoundTrips()
    {
        var store = new McmUiPrefsStore(_tempRoot);
        store.SetColor("AlphaMod", McmColorTag.Sage);
        store.SetColor("BetaMod", McmColorTag.Rust);
        store.TogglePin("AlphaMod");
        store.SetCategoryOverride("BetaMod", McmCategorizer.WorldQuestsId);
        store.SetFolderCollapsed(McmCategorizer.BaseDlcId, true);
        store.SetGroupByFolders(false);
        store.Save();

        var expectedPath = Path.Combine(_tempRoot, "MCM", "Settings", "McmUiPrefs.json");
        Assert.Equal(expectedPath, store.SettingsPath);
        Assert.True(File.Exists(expectedPath));

        var rawBytes = File.ReadAllBytes(expectedPath);
        Assert.False(
            rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
            "McmUiPrefs.json must be written as UTF-8 without BOM.");

        var reloaded = new McmUiPrefsStore(_tempRoot);
        Assert.Equal(McmColorTag.Sage, reloaded.GetColor("alphamod"));
        Assert.Equal(McmColorTag.Rust, reloaded.GetColor("BETAMOD"));
        Assert.True(reloaded.IsPinned("ALPHAMOD"));
        Assert.Equal(McmCategorizer.WorldQuestsId, reloaded.GetCategoryOverride("betamod"));
        Assert.True(reloaded.IsFolderCollapsed("BASE_DLC"));
        Assert.False(reloaded.GroupByFolders);
    }

    [Fact]
    public void PrefsStore_CorruptJson_FallsBackGracefullyToDefaults()
    {
        var settingsDir = Path.Combine(_tempRoot, "MCM", "Settings");
        Directory.CreateDirectory(settingsDir);
        File.WriteAllText(Path.Combine(settingsDir, "McmUiPrefs.json"), "{ invalid json !!!", Encoding.UTF8);

        var store = new McmUiPrefsStore(_tempRoot);
        Assert.True(store.GroupByFolders);
        Assert.Empty(store.ModColors);
        Assert.Empty(store.PinnedMods);
        Assert.Empty(store.CategoryOverrides);
        Assert.Empty(store.CollapsedFolders);
    }

    [Fact]
    public void Categorizer_AssignsCanonicalCategoriesAndRespectsOverrides()
    {
        var baseMaster = MakeMod("Fallout4", "Fallout 4", "Fallout4.esm", isBaseMaster: true);
        var mcmMod = MakeMod("McmTool", "Custom MCM Tool", "McmTool.esp", hasMcmJson: true);
        var gameplayMod = MakeMod("BetterCombat", "Better Combat Overhaul", "BetterCombat.esp");
        var uiAudioMod = MakeMod("CleanHud", "Clean HUD & Radio", "CleanHud.esp");
        var worldMod = MakeMod("DiamondQuest", "Diamond City Questline", "DiamondQuest.esp");
        var autoExposedMod = MakeMod(
            "TweaksMod",
            "Misc Tweaks",
            "TweaksMod.esp",
            controls: new[]
            {
                new McmControl
                {
                    Id = "gSpeed",
                    Text = "Walk Speed",
                    Kind = McmControlKind.Slider,
                    SourceKind = McmValueSourceKind.GlobalValue,
                    SourceForm = "TweaksMod.esp|000800",
                },
            });
        var generalMod = MakeMod("SomeContainerPack", "Some Container Pack", "SomeContainerPack.esp");

        Assert.Equal(McmCategorizer.BaseDlcId, McmCategorizer.Categorize(baseMaster).Id);
        Assert.Equal(McmCategorizer.McmId, McmCategorizer.Categorize(mcmMod).Id);
        Assert.Equal(McmCategorizer.GameplayId, McmCategorizer.Categorize(gameplayMod).Id);
        Assert.Equal(McmCategorizer.UiAudioId, McmCategorizer.Categorize(uiAudioMod).Id);
        Assert.Equal(McmCategorizer.WorldQuestsId, McmCategorizer.Categorize(worldMod).Id);
        Assert.Equal(McmCategorizer.AutoExposedId, McmCategorizer.Categorize(autoExposedMod).Id);
        // Ensures substring "ai" inside "Container" does not false-positive as Gameplay.
        Assert.Equal(McmCategorizer.GeneralId, McmCategorizer.Categorize(generalMod).Id);

        var prefs = new McmUiPrefsStore();
        prefs.SetCategoryOverride(generalMod.ModId, McmCategorizer.UiAudioId);
        Assert.Equal(McmCategorizer.UiAudioId, McmCategorizer.Categorize(generalMod, prefs).Id);

        // "pinned" is not a valid category override target; falls back to normal categorization.
        prefs.SetCategoryOverride(gameplayMod.ModId, McmCategorizer.PinnedId);
        Assert.Equal(McmCategorizer.GameplayId, McmCategorizer.Categorize(gameplayMod, prefs).Id);

        Assert.True(McmCategorizer.AllCategories.Count >= 8);
        Assert.Equal(McmCategorizer.PinnedId, McmCategorizer.AllCategories[0].Id);
    }

    [Fact]
    public void Model_FolderGroups_Pinning_AndColorAndCategoryFiltersWork()
    {
        var mods = new[]
        {
            MakeMod("Fallout4", "Fallout 4", "Fallout4.esm", isBaseMaster: true),
            MakeMod("McmTool", "MCM Tool", "McmTool.esp", hasMcmJson: true),
            MakeMod("CombatPlus", "Combat Plus", "CombatPlus.esp"),
            MakeMod("SoundFix", "Sound Fix", "SoundFix.esp"),
            MakeMod("QuestExt", "Quest Extension", "QuestExt.esp"),
        };

        var prefs = new McmUiPrefsStore(_tempRoot);
        var model = new McmModel(mods, bridge: null, prefs: prefs);
        var stateChanges = 0;
        model.StateChanged += () => stateChanges++;

        // Pinned folder hidden until >= 1 mod is pinned.
        Assert.DoesNotContain(model.FolderGroups, g => g.Id == McmCategorizer.PinnedId);
        Assert.Contains(model.FolderGroups, g => g.Id == McmCategorizer.McmId);
        Assert.Contains(model.FolderGroups, g => g.Id == McmCategorizer.GameplayId);
        Assert.Contains(model.FolderGroups, g => g.Id == McmCategorizer.UiAudioId);
        Assert.Contains(model.FolderGroups, g => g.Id == McmCategorizer.WorldQuestsId);

        // Pin a mod and verify it moves to the top Pinned group and persists.
        Assert.True(model.ToggleModPin("CombatPlus"));
        Assert.True(model.IsModPinned("CombatPlus"));
        Assert.Equal(McmCategorizer.PinnedId, model.FolderGroups[0].Id);
        Assert.Single(model.FolderGroups[0].Mods);
        Assert.Equal("CombatPlus", model.FolderGroups[0].Mods[0].ModId);
        Assert.DoesNotContain(model.FolderGroups, g => g.Id == McmCategorizer.GameplayId);

        // Color tag filtering.
        model.SetModColor("SoundFix", McmColorTag.Slate);
        model.SetModColor("QuestExt", McmColorTag.Slate);
        Assert.Equal(McmColorTag.Slate, model.GetModColor("SoundFix"));

        model.ColorFilter = McmColorTag.Slate;
        Assert.Equal(2, model.FilteredMods.Count);
        Assert.All(model.FilteredMods, m => Assert.Equal(McmColorTag.Slate, model.GetModColor(m.ModId)));

        // Category filter combined with color filter.
        model.CategoryFilter = McmCategorizer.UiAudioId;
        Assert.Single(model.FilteredMods);
        Assert.Equal("SoundFix", model.FilteredMods[0].ModId);

        // Pinned category filter.
        model.ColorFilter = null;
        model.CategoryFilter = McmCategorizer.PinnedId;
        Assert.Single(model.FilteredMods);
        Assert.Equal("CombatPlus", model.FilteredMods[0].ModId);

        // ClearFilters resets SearchQuery, ColorFilter, and CategoryFilter.
        model.SearchQuery = "Sound";
        model.ClearFilters();
        Assert.Equal(string.Empty, model.SearchQuery);
        Assert.Null(model.ColorFilter);
        Assert.Null(model.CategoryFilter);
        Assert.Equal(4, model.FilteredMods.Count);

        // Persisted prefs survive reload.
        var reloaded = new McmUiPrefsStore(_tempRoot);
        Assert.True(reloaded.IsPinned("CombatPlus"));
        Assert.Equal(McmColorTag.Slate, reloaded.GetColor("SoundFix"));
        Assert.True(stateChanges > 0);
    }

    [Fact]
    public void Model_CollapseExpandFolders_AndSearchAutoExpandsWithoutMutatingPrefs()
    {
        var mods = new[]
        {
            MakeMod(
                "CombatPlus",
                "Combat Plus",
                "CombatPlus.esp",
                controls: new[]
                {
                    new McmControl
                    {
                        Id = "fCritMult",
                        Text = "Critical Multiplier",
                        HelpText = "Scales stealth crit damage",
                        Kind = McmControlKind.Slider,
                        SourceKind = McmValueSourceKind.GlobalValue,
                    },
                }),
            MakeMod("SoundFix", "Sound Fix", "SoundFix.esp"),
        };

        var prefs = new McmUiPrefsStore();
        var model = new McmModel(mods, bridge: null, prefs: prefs);

        model.CollapseAllFolders();
        Assert.All(model.FolderGroups, g => Assert.True(g.IsCollapsed));

        // Search by category title matches UI & Audio and auto-expands the folder.
        model.SearchQuery = "UI & Audio";
        Assert.Single(model.FilteredMods);
        Assert.Equal("SoundFix", model.FilteredMods[0].ModId);
        Assert.False(model.FolderGroups[0].IsCollapsed);
        Assert.True(prefs.IsFolderCollapsed(McmCategorizer.UiAudioId));

        // Search by control HelpText matches CombatPlus and auto-expands.
        model.SearchQuery = "stealth crit";
        Assert.Single(model.FilteredMods);
        Assert.Equal("CombatPlus", model.FilteredMods[0].ModId);
        Assert.False(model.FolderGroups[0].IsCollapsed);

        // Clearing search restores collapsed preference.
        model.SearchQuery = string.Empty;
        Assert.All(model.FolderGroups, g => Assert.True(g.IsCollapsed));

        // Toggling one folder expands only that folder.
        model.ToggleFolderCollapsed(McmCategorizer.GameplayId);
        Assert.False(model.FolderGroups.Single(g => g.Id == McmCategorizer.GameplayId).IsCollapsed);
        Assert.True(model.FolderGroups.Single(g => g.Id == McmCategorizer.UiAudioId).IsCollapsed);

        // ExpandAllFolders clears all collapsed state.
        model.ExpandAllFolders();
        Assert.All(model.FolderGroups, g => Assert.False(g.IsCollapsed));

        // GroupByFolders toggle produces a single flat group.
        model.GroupByFolders = false;
        Assert.Single(model.FolderGroups);
        Assert.Equal("all", model.FolderGroups[0].Id);
        Assert.Equal(2, model.FolderGroups[0].Mods.Count);
    }

    [Fact]
    public void Model_SetModCategory_UpdatesCategoryAndRebuildsFolders()
    {
        var mods = new[]
        {
            MakeMod("PackA", "Pack A", "PackA.esp"),
        };

        var model = new McmModel(mods);
        Assert.Equal(McmCategorizer.GeneralId, model.GetModCategory(mods[0]).Id);
        Assert.Equal(McmCategorizer.GeneralId, model.FolderGroups[0].Id);

        model.SetModCategory("PackA", McmCategorizer.WorldQuestsId);
        Assert.Equal(McmCategorizer.WorldQuestsId, model.GetModCategory(mods[0]).Id);
        Assert.Equal(McmCategorizer.WorldQuestsId, model.FolderGroups[0].Id);

        model.SetModCategory("PackA", null);
        Assert.Equal(McmCategorizer.GeneralId, model.GetModCategory(mods[0]).Id);
    }

    private static McmModEntry MakeMod(
        string modId,
        string displayName,
        string pluginFileName,
        bool isBaseMaster = false,
        bool hasMcmJson = false,
        McmControl[]? controls = null)
    {
        var pages = controls is { Length: > 0 }
            ? new[]
            {
                new McmPage
                {
                    Id = "main",
                    Title = "Main",
                    Controls = controls,
                },
            }
            : Array.Empty<McmPage>();

        return new McmModEntry
        {
            ModId = modId,
            DisplayName = displayName,
            PluginFileName = pluginFileName,
            IsBaseMaster = isBaseMaster,
            HasMcmJson = hasMcmJson,
            PluginKind = isBaseMaster ? McmPluginKind.Esm : McmPluginKind.Esp,
            Pages = pages,
        };
    }
}
