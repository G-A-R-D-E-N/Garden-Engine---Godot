using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Settings;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Settings;

internal static class SettingsMenuHelpers
{
    public static string NavHintText(bool usingController) =>
        usingController
            ? "D-PAD / STICK  ROW     LEFT / RIGHT  ADJUST     LB / RB  CATEGORY     B  BACK"
            : "UP / DOWN  ROW     LEFT / RIGHT  ADJUST     PAGE UP / DOWN  CATEGORY     ESC  BACK";

    public static bool IsWheelButton(MouseButton button) => button is
        MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight;

    public static Dictionary<string, string> KeyTexts()
    {
        var texts = new Dictionary<string, string>();
        foreach (var action in DefaultBindableActions.All)
            if (GameSettings.KeyText(KeyBindingInputMap.ActionNameFor(action.Id)) is { } text)
                texts[action.Id] = text;
        return texts;
    }

    public static SettingDef? FindGameDef(string id) =>
        GameSettings.Display.Concat(GameSettings.AdvancedGraphics).Concat(GameSettings.Gameplay).Concat(GameSettings.AudioDefs)
            .FirstOrDefault(d => d.Id == id);

    public static void ResetGameSettings(params string[] ids)
    {
        foreach (var id in ids)
        {
            if (FindGameDef(id) is { } def)
                GameSettings.Set(id, def.Default);
        }
        GameSettings.Save();
    }

    public static IReadOnlyList<SettingChoice> ChoicesFor(OpenCommonwealth.Services.Ui.Settings.SettingDef def, bool pause) =>
        def.Id == SurvivalDifficultyPolicy.DifficultySettingId
            ? SurvivalDifficultyPolicy.AvailableChoices(def.Choices, pause, GameDifficulty.SurvivalOptedOut)
            : def.Choices;

    public static void ApplyDifficultyStep(GameUI ui, SettingsPageModel page, bool pause, string targetId, Action rebuildRows)
    {
        var current = page.Settings.AppliedValue(SurvivalDifficultyPolicy.DifficultySettingId).Text;
        var kind = SurvivalDifficultyPolicy.ClassifyTransition(current, targetId, pause, GameDifficulty.SurvivalOptedOut);
        if (kind == SurvivalTransitionKind.BlockedOptedOut)
        {
            rebuildRows();
            return;
        }
        if (kind == SurvivalTransitionKind.None)
        {
            CommitDifficulty(page, targetId);
            return;
        }
        var words = SwfMovieSource.Translations();
        var spec = SurvivalDifficultyPolicy.ConfirmationFor(kind, key => words.TryResolve(key, out var text) ? text : key);
        if (spec is null || !ui.OpenConfirmation(spec.Title, spec.Body, spec.ConfirmLabel, spec.CancelLabel, confirmed =>
            ConfirmDifficulty(page, kind, targetId, confirmed, rebuildRows)))
        {
            rebuildRows();
        }
    }

    public static void ResetGameplayTab(GameUI ui, SettingsPageModel page, bool pause, Action rebuildRows)
    {
        ResetGameSettings(GameSettings.LookSensitivity, GameSettings.InvertY);
        var currentDifficulty = page.Settings.AppliedValue(SurvivalDifficultyPolicy.DifficultySettingId);
        page.Settings.ResetToDefaults(SettingCategory.Gameplay);
        var defaultDifficulty = page.Settings.Value(SurvivalDifficultyPolicy.DifficultySettingId).Text;
        var kind = SurvivalDifficultyPolicy.ClassifyTransition(currentDifficulty.Text, defaultDifficulty, pause, GameDifficulty.SurvivalOptedOut);
        if (kind == SurvivalTransitionKind.None)
        {
            page.Settings.Apply();
            rebuildRows();
            return;
        }
        page.Settings.Set(SurvivalDifficultyPolicy.DifficultySettingId, currentDifficulty);
        page.Settings.Apply();
        ApplyDifficultyStep(ui, page, pause, defaultDifficulty, rebuildRows);
    }

    private static void ConfirmDifficulty(SettingsPageModel page, SurvivalTransitionKind kind, string targetId, bool confirmed, Action rebuildRows)
    {
        if (confirmed && CommitDifficulty(page, targetId) && SurvivalDifficultyPolicy.ShouldLockOutOnExit(kind, true))
            GameDifficulty.SetSurvivalOptedOut(true);
        rebuildRows();
    }

    private static bool CommitDifficulty(SettingsPageModel page, string choiceId)
    {
        page.Settings.Set(SurvivalDifficultyPolicy.DifficultySettingId, SettingValue.Choice(choiceId));
        page.Settings.Apply();
        return string.Equals(page.Settings.AppliedValue(SurvivalDifficultyPolicy.DifficultySettingId).Text, choiceId, StringComparison.Ordinal);
    }
}
