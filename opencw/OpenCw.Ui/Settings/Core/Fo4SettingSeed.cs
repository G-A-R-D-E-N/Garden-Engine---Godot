namespace OpenCommonwealth.Services.Ui.Settings
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Core;

public static class Fo4SettingSeed
{
    private const string DifficultyId = "gameplay.difficulty";
    private const string AutosaveId = "gameplay.autosave";
    private const string AutosaveIntervalId = "gameplay.autosave_interval";

    private static readonly Dictionary<string, string[]> Names = new(StringComparer.Ordinal)
    {
        [DifficultyId] = new[] { "iDifficulty:GamePlay" },
        [AutosaveId] = new[] { "bDisableAutoSave:SaveGame" },
        [AutosaveIntervalId] = new[] { "fAutosaveEveryXMins:SaveGame" },
        ["gameplay.save_on_rest"] = SaveOn("bSaveOnRest"),
        ["gameplay.save_on_wait"] = SaveOn("bSaveOnWait"),
        ["gameplay.save_on_travel"] = SaveOn("bSaveOnTravel"),
        ["gameplay.controller"] = new[] { "bGamepadEnable:General" },
        ["controls.vibration"] = new[] { "bGamePadRumble:Controls" },
        ["access.subtitles"] = new[] { "bDialogueSubtitles:Interface" },
        ["display.general_subtitles"] = new[] { "bGeneralSubtitles:Interface" },
        ["display.floating_markers"] = new[] { "bShowFloatingQuestMarkers:GamePlay" },
        ["display.dialogue_camera"] = new[] { "bDialogueCameraEnable:Interface" },
    };

    private static string[] SaveOn(string key) => new[] { key + ":MainMenu", key + ":SaveGame", key + ":GamePlay" };

    public static bool Covers(string id) => Names.ContainsKey(id);

    public static SettingValue? Value(SettingDef def, Func<string, object?> read)
    {
        if (!Names.TryGetValue(def.Id, out var names)) return null;
        var raw = names.Select(read).FirstOrDefault(found => found is not null);
        return def.Id switch
        {
            DifficultyId => raw is long index ? Difficulty(def, index) : null,
            AutosaveId => raw is long disabled ? SettingValue.Toggle(disabled == 0) : null,
            AutosaveIntervalId => raw is double minutes ? SettingValue.Choice(minutes.ToString(CultureInfo.InvariantCulture)) : null,
            _ => raw is long flag ? SettingValue.Toggle(flag != 0) : null,
        };
    }

    private static SettingValue? Difficulty(SettingDef def, long index)
    {
        if (index == GameDifficulty.ScriptSurvival) return SettingValue.Choice("survival");
        return index >= 0 && index < def.Choices.Count ? SettingValue.Choice(def.Choices[(int)index].Id) : null;
    }
}
}
