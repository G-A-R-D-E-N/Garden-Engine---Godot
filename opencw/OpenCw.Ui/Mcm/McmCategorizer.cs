using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.Ui.Mcm;

/// <summary>
/// Canonical folder category definition for grouping mods in the MCM sidebar.
/// </summary>
public sealed record McmCategoryDef(string Id, string Title, string IconKey, int SortOrder);

/// <summary>
/// Assigns mods to canonical MCM folder categories, respecting user overrides first.
/// </summary>
public static class McmCategorizer
{
    public const string PinnedId = "pinned";
    public const string McmId = "mcm";
    public const string GameplayId = "gameplay";
    public const string UiAudioId = "ui_audio";
    public const string WorldQuestsId = "world_quests";
    public const string AutoExposedId = "auto_exposed";
    public const string GeneralId = "general";
    public const string BaseDlcId = "base_dlc";

    public static readonly McmCategoryDef Pinned = new(PinnedId, "Pinned", "pin", 0);
    public static readonly McmCategoryDef Mcm = new(McmId, "MCM Menus", "sliders", 10);
    public static readonly McmCategoryDef Gameplay = new(GameplayId, "Gameplay & Combat", "shield", 20);
    public static readonly McmCategoryDef UiAudio = new(UiAudioId, "UI & Audio", "volume", 30);
    public static readonly McmCategoryDef WorldQuests = new(WorldQuestsId, "World & Quests", "compass", 40);
    public static readonly McmCategoryDef AutoExposed = new(AutoExposedId, "Auto-Exposed", "wrench", 50);
    public static readonly McmCategoryDef General = new(GeneralId, "General & Assets", "folder", 60);
    public static readonly McmCategoryDef BaseDlc = new(BaseDlcId, "Base Game & DLC", "archive", 70);

    private static readonly McmCategoryDef[] Categories =
    {
        Pinned,
        Mcm,
        Gameplay,
        UiAudio,
        WorldQuests,
        AutoExposed,
        General,
        BaseDlc,
    };

    private static readonly Dictionary<string, McmCategoryDef> CategoriesById =
        Categories.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Regex UiAudioRegex = new(
        @"\b(ui|hud|menu|menus|font|fonts|icon|icons|map|pipboy|pip-boy|def_ui|fallui|looksmenu|f4ee|interface|vis|sorting|audio|sound|sounds|music|radio|voice|voices|ambient|sfx|reverb)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GameplayRegex = new(
        @"\b(combat|weapon|weapons|gun|guns|armor|armour|damage|perk|perks|survival|stealth|sneak|vats|ai|enemy|enemies|npc|npcs|balance|overhaul|loot|craft|crafting|ammo|grenade|grenades|powerarmor|power armor|buffout|xcell|x-cell|scrapheap|f4se)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WorldQuestsRegex = new(
        @"\b(quest|quests|world|settlement|settlements|workshop|weather|lighting|interior|interiors|exterior|exteriors|location|locations|companion|companions|follower|followers|faction|factions|story|lore|boston|commonwealth|sanctuary|diamond city|goodneighbor)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<McmCategoryDef> AllCategories => Categories;

    public static McmCategoryDef GetCategory(string? categoryId)
    {
        if (!string.IsNullOrWhiteSpace(categoryId) && CategoriesById.TryGetValue(categoryId, out var category))
        {
            return category;
        }
        return General;
    }

    public static bool TryGetCategory(string? categoryId, out McmCategoryDef category)
    {
        if (!string.IsNullOrWhiteSpace(categoryId) && CategoriesById.TryGetValue(categoryId, out var found))
        {
            category = found;
            return true;
        }
        category = General;
        return false;
    }

    public static McmCategoryDef Categorize(McmModEntry mod, McmUiPrefsStore? prefs = null)
    {
        ArgumentNullException.ThrowIfNull(mod);

        var overrideId = prefs?.GetCategoryOverride(mod.ModId);
        if (!string.IsNullOrWhiteSpace(overrideId) &&
            !string.Equals(overrideId, PinnedId, StringComparison.OrdinalIgnoreCase) &&
            CategoriesById.TryGetValue(overrideId, out var overrideCategory))
        {
            return overrideCategory;
        }

        if (mod.IsBaseMaster)
        {
            return BaseDlc;
        }

        if (mod.HasMcmJson)
        {
            return Mcm;
        }

        var searchText = BuildHeuristicText(mod);
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            if (UiAudioRegex.IsMatch(searchText)) return UiAudio;
            if (GameplayRegex.IsMatch(searchText)) return Gameplay;
            if (WorldQuestsRegex.IsMatch(searchText)) return WorldQuests;
        }

        if (HasAutoExposedRecords(mod))
        {
            return AutoExposed;
        }

        return General;
    }

    private static string BuildHeuristicText(McmModEntry mod)
    {
        // Replace separators with spaces so plugin names like "Better_HUD_Mod.esp" match word boundaries cleanly.
        var combined = $"{mod.DisplayName} {mod.PluginFileName} {mod.ModId}";
        return combined.Replace('_', ' ').Replace('-', ' ').Replace('.', ' ');
    }

    private static bool HasAutoExposedRecords(McmModEntry mod)
    {
        foreach (var page in mod.Pages)
        {
            foreach (var control in page.Controls)
            {
                if (control.SourceKind is McmValueSourceKind.GlobalValue
                    or McmValueSourceKind.GameSetting
                    or McmValueSourceKind.PropertyValueBool
                    or McmValueSourceKind.PropertyValueInt
                    or McmValueSourceKind.PropertyValueFloat
                    or McmValueSourceKind.PropertyValueString
                    or McmValueSourceKind.ModIni
                    or McmValueSourceKind.ModToml
                    or McmValueSourceKind.ModJson
                    or McmValueSourceKind.ModSettingBool
                    or McmValueSourceKind.ModSettingInt
                    or McmValueSourceKind.ModSettingFloat
                    or McmValueSourceKind.ModSettingString
                    or McmValueSourceKind.Hotkey)
                {
                    return true;
                }
            }
        }
        return false;
    }
}
