namespace OpenCommonwealth.Services.Ui.Menus
{
using global::System;
using global::System.Collections.Generic;
public static class MenuSoundMap
{
    public static readonly IReadOnlyDictionary<string, string> Mapped = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["password_good"] = "UITerminalPasswordGood",
        ["password_bad"] = "UITerminalPasswordBad",
        ["help_attempts"] = "UITerminalPasswordHelpAttempts",
        ["help_dud"] = "UITerminalPasswordHelpDud",
        ["hover_word"] = "UITerminalCharMultiple",
        ["build.pickup"] = "UIWorkshopModeItemPickUpGeneric",
        ["build.place"] = "UIWorkshopModeItemPutDownGeneric",
        ["build.fail"] = "UIWorkshopModeItemPutDownFail",
        ["build.store"] = "UIWorkshopModeItemStore",
        ["build.scrap"] = "UIWorkshopModeItemScrapGeneric",
        ["build.exit"] = "UIWorkshopModeExit",
        ["Transition"] = "UIPipBoyScreenBurstStatic",
        ["perk.first"] = "UIPerkMenuChoosePerkFirstRank",
        ["perk.rank"] = "UIPerkMenuChoosePerk",
        ["levelup.zoom"] = "UIPipBoyMapZoom",
        ["menu.close"] = "UIMenuCancel",
        ["terminal.accept"] = "UITerminalCharEnter",
        ["store_a"] = "UITerminalHardDriveA",
        ["store_b"] = "UITerminalHardDriveB",
        ["trade.commit"] = "ITMBarter",
        ["bench.build_fail"] = "UIMenuCancel",
        ["accept"] = "UIMenuOK",
        ["cancel"] = "UIMenuCancel",
        ["ok"] = "UIMenuOK",
        ["select_move"] = "UIMenuFocus",
        ["focus.move"] = "UIMenuFocus",
        ["menu.back"] = "UIMenuCancel",
        ["menu.confirm"] = "UIMenuOK",
        ["menu.forward"] = "UIMenuOK",
        ["menu.tab"] = "UIMenuPrevNext",
        ["ui.accept"] = "UIMenuOK",
        ["ui.open"] = "UIMenuOK",
        ["Focus"] = "UIMenuFocus",
        ["Confirm"] = "UIMenuOK",
        ["Cancel"] = "UIMenuCancel",
    };

    public static readonly IReadOnlyList<string> Unmapped = new[]
    {
        "type_loop_start", "type_loop_stop", "type_skip",
        "perk.preview", "rank.view", "settler.assign", "special.up",
        "ui.error", "ui.warn",
        "menu.blocked", "MapRollover",
        "abort", "critical_fire", "denied", "enter", "exit", "queue", "select", "unqueue",
    };

    public static string? EditorId(string name) => Mapped.TryGetValue(name, out var id) ? id : null;
}
}
