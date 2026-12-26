using System;

namespace OpenCommonwealth.Services.Ui.Settings;

/// <summary>
/// Native Unlimited Survival Mode policy controlling which Survival difficulty
/// restrictions (manual saves, fast travel, developer console) are lifted.
/// </summary>
public static class SurvivalRulesPolicy
{
    public const string AllowSavesSettingId = "gameplay.survival_allow_saves";
    public const string AllowFastTravelSettingId = "gameplay.survival_allow_fast_travel";
    public const string AllowConsoleSettingId = "gameplay.survival_allow_console";

    public static bool IsSurvival(string? difficulty) =>
        string.Equals(difficulty, SettingsPanelRows.SurvivalChoice, StringComparison.OrdinalIgnoreCase);

    public static bool IsSurvival(SettingsModel? settings) =>
        settings is not null && IsSurvival(settings.AppliedValue("gameplay.difficulty").Text);

    public static bool CanManualSave(string? difficulty, SettingsModel? settings) =>
        !IsSurvival(difficulty) || (settings is not null && settings.AppliedValue(AllowSavesSettingId).Flag);

    public static bool CanFastTravel(string? difficulty, SettingsModel? settings) =>
        !IsSurvival(difficulty) || (settings is not null && settings.AppliedValue(AllowFastTravelSettingId).Flag);

    public static bool CanOpenConsole(string? difficulty, SettingsModel? settings) =>
        !IsSurvival(difficulty) || settings is null || settings.AppliedValue(AllowConsoleSettingId).Flag;
}
