using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Settings;

namespace OpenCommonwealth.Services.Ui.Menus;

/// <summary>
/// Native FallSouls-compatible policy determining whether an open gameplay menu
/// should keep the live game world unpaused.
/// </summary>
public static class UnpausedMenuPolicy
{
    public const string SettingId = "gameplay.unpaused_menus";

    private static readonly HashSet<string> AlwaysPauseMenuIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "pause",
        "pause_menu",
        "main_menu",
        "loading",
        "loading_menu",
        "settings",
        "save_load",
        "console_menu",
        "looks",
        "chargen",
        "game_editor",
    };

    private static readonly HashSet<string> UnpausableMenuIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "pipboy",
        "pipboy_menu",
        "container",
        "container_menu",
        "barter",
        "barter_menu",
        "trade",
        "lockpicking",
        "lockpick",
        "terminal",
        "terminal_menu",
        "book",
        "book_menu",
        "favorites",
        "wheel_menu",
        "workshop",
        "workbench",
        "dialogue",
    };

    public static bool IsEnabled(SettingsModel? settings) =>
        settings is not null && settings.AppliedValue(SettingId).Flag;

    public static bool ShouldKeepWorldUnpaused(string? menuId, SettingsModel? settings)
    {
        if (!IsEnabled(settings) || string.IsNullOrWhiteSpace(menuId))
            return false;

        if (AlwaysPauseMenuIds.Contains(menuId))
            return false;

        return UnpausableMenuIds.Contains(menuId);
    }
}
