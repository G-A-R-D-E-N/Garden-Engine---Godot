using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Audio;

public enum CategoryPause { None, Immediate, Fade }

public readonly record struct MenuAudioPause(bool StartMenu, bool Voice, bool Effects)
{
    public const uint ImmediateFlag = 1u << 3;
    public const uint FadeFlag = 1u << 4;
    public const uint StartMenuFlag = 1u << 6;

    private static readonly HashSet<string> WorldKeepsRunning = new(StringComparer.Ordinal)
    {
        "dialogue", "vats_menu", "workshop_build_menu", "favourites_cross_menu", "death", "main_menu",
    };

    private static readonly HashSet<string> PlayerVoiceContinues = new(StringComparer.Ordinal)
    {
        "barter_menu", "book_menu", "container_menu", "workbench_menu", "level_up_session_menu", "lockpick_menu",
        "special_menu", "terminal_menu", "wait",
    };

    public bool Any => StartMenu || Voice || Effects;

    public static MenuAudioPause From(IEnumerable<string> openMenus)
    {
        bool start = false, voice = false, effects = false;
        foreach (var id in openMenus)
        {
            start |= id is "pause_menu" or "console_menu";
            if (WorldKeepsRunning.Contains(id)) continue;
            effects = true;
            voice |= !PlayerVoiceContinues.Contains(id);
        }
        return new MenuAudioPause(start, voice, effects);
    }

    public CategoryPause Rule(uint categoryFlags, bool playerVoice)
    {
        bool startMenuOnly = (categoryFlags & StartMenuFlag) != 0;
        if (StartMenu && startMenuOnly) return CategoryPause.Immediate;
        if (playerVoice) return Voice ? CategoryPause.Immediate : CategoryPause.None;
        if (!Effects || startMenuOnly) return CategoryPause.None;
        if ((categoryFlags & ImmediateFlag) != 0) return CategoryPause.Immediate;
        return (categoryFlags & FadeFlag) != 0 ? CategoryPause.Fade : CategoryPause.None;
    }
}
