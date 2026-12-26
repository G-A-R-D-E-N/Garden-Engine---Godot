using System.Text;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Swf;

namespace OpenCommonwealth;

internal sealed class LiveUiMenuService(Func<IUiRuntimeHost?> bootstrap, PapyrusRuntime runtime) : IUiMenuService
{
    private IUiRuntimeHost? Host
    {
        get
        {
            var host = bootstrap();
            return host is not null && host.IsPapyrusAttached(runtime.Session) ? host : null;
        }
    }

    private static readonly Dictionary<string, string> MenuAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PipboyMenu"] = "pipboy",
        ["PauseMenu"] = "pause_menu",
        ["Console"] = "console_menu",
        ["WorkshopMenu"] = "workshop_build_menu",
        ["LooksMenu"] = "looks_menu",
        ["SPECIALMenu"] = "special_menu",
        ["CharGenMenu"] = "chargen_menu",
        ["FavoritesMenu"] = "favourites_cross_menu",
        ["FavouritesMenu"] = "favourites_cross_menu",
        ["DialogueMenu"] = "dialogue",
        ["BarterMenu"] = "barter_menu",
        ["ContainerMenu"] = "container_menu",
        ["LockpickingMenu"] = "lockpick_menu",
        ["TerminalMenu"] = "terminal_menu",
        ["LevelUpMenu"] = "level_up_session_menu",
        ["VATSMenu"] = "vats_menu",
        ["BookMenu"] = "book_menu",
        ["MainMenu"] = "main_menu",
        ["CreditsMenu"] = "credits_menu",
        ["SettingsMenu"] = "settings",
        ["DeathMenu"] = "death",
        ["ExamineMenu"] = "workbench_menu",
        ["CookingMenu"] = "workbench_menu",
        ["PowerArmorModMenu"] = "workbench_menu",
        ["RobotModMenu"] = "workbench_menu",
    };

    private static string MenuId(string name) =>
        MenuAliases.TryGetValue(name, out var mapped) ? mapped : name;

    private static bool MatchesMenu(string openId, string requestedName) =>
        string.Equals(openId, requestedName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(openId, MenuId(requestedName), StringComparison.OrdinalIgnoreCase);

    public bool IsInMenuMode() => Host is { UiGame: { } ui } && (ui.IsAnyMenuOpen || ui.IsModalOverlayOpen);

    public bool IsMenuOpen(string menuName)
    {
        if (string.IsNullOrWhiteSpace(menuName) || Host is not { UiGame: { } ui }) return false;
        if (string.Equals(menuName, "SleepWaitMenu", StringComparison.OrdinalIgnoreCase))
            return ui.Wait is { IsOpen: true };
        if (string.Equals(menuName, "MessageBoxMenu", StringComparison.OrdinalIgnoreCase))
            return ui.MessageBox is { IsOpen: true };
        if (string.Equals(menuName, "LoadingMenu", StringComparison.OrdinalIgnoreCase))
            return ui.Loading is { Model.IsVisible: true };
        return ui.Menus.Stack.Menus.Any(menu => MatchesMenu(menu.Id, menuName));
    }

    private static readonly Dictionary<string, Func<IUiRuntimeHost, bool>> DirectOpeners = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pipboy"] = static host => host.OpenPipBoy(),
        ["pause_menu"] = static host => host.OpenPauseMenu(),
        ["console_menu"] = static host => host.OpenConsole(),
        ["looks_menu"] = static host => host.OpenLooks(() => { }),
        ["special_menu"] = static host => host.OpenSpecialMenu(null, _ => { }),
        ["chargen_menu"] = static host => host.OpenCharGen(_ => { }),
        ["favourites_cross_menu"] = static host => host.OpenFavourites(),
        ["level_up_session_menu"] = static host => host.OpenLevelUp(),
    };

    private static readonly HashSet<string> WarnedMissingBridges = new(StringComparer.OrdinalIgnoreCase);

    public bool OpenMenu(string menuName)
    {
        if (string.IsNullOrWhiteSpace(menuName) || Host is not { } host || IsMenuOpen(menuName)) return false;
        var id = MenuId(menuName);
        if (DirectOpeners.TryGetValue(id, out var open))
            return open(host);
        return host.OpenNamedMenu(id);
    }

    public bool CloseMenu(string menuName)
    {
        var host = Host;
        if (host is null || string.IsNullOrWhiteSpace(menuName)) return false;
        var ui = host.UiGame;
        if (string.Equals(menuName, "SleepWaitMenu", StringComparison.OrdinalIgnoreCase))
        {
            if (ui.Wait is not { IsOpen: true }) return false;
            ui.Wait.Cancel();
            return true;
        }
        if (string.Equals(menuName, "MessageBoxMenu", StringComparison.OrdinalIgnoreCase))
        {
            if (ui.MessageBox is not { IsOpen: true }) return false;
            ui.MessageBox.Close();
            return true;
        }
        var found = ui.Menus.Stack.Menus.LastOrDefault(menu => MatchesMenu(menu.Id, menuName));
        if (found is null) return false;
        if (ReferenceEquals(found, ui.Menus.Stack.Top))
        {
            if (found is OpenCommonwealth.UI.PipBoy.PipBoyMenu pipboy)
            {
                pipboy.RequestClose();
                return true;
            }
            return ui.CloseMenu();
        }
        return ui.Menus.Stack.Remove(found);
    }
    public MenuModalMode GetActiveModalMode() => IsInMenuMode() ? MenuModalMode.PauseWorld : MenuModalMode.None;
    private static void WarnMissingBridge(string menuName, string memberPath)
    {
        var key = $"{menuName}.{memberPath}";
        lock (WarnedMissingBridges)
        {
            if (WarnedMissingBridges.Count >= 256 || !WarnedMissingBridges.Add(key)) return;
        }
        GD.PushWarning($"UI.{key}: no menu member bridge is registered");
    }
    private IUiService RequireUi(string operation) =>
        Host?.PapyrusUiService ?? runtime.Flow.HeadlessUiService
        ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, "no message UI is attached", RefusalReason.MissingService);
    public void ShowNotification(string text) => RequireUi(nameof(ShowNotification)).Notify(text);
    public void ShowMessageBox(string text) => RequireUi(nameof(ShowMessageBox)).MessageBox(text);
    public void ShowTerminalText(string text) => RequireUi(nameof(ShowTerminalText)).Terminal(text);
    public bool ShowPipboyPlugin()
    {
        if (Host is not { } host) return false;
        host.UiGame.Hud?.Toasts.Post("Pip-Boy 3000 Mark IV connected.", ToastKind.Info);
        return true;
    }
    public bool ShowPipboyBootSequence()
    {
        if (Host is not { } host) return false;
        return IsMenuOpen("PipboyMenu") || host.OpenPipBoy();
    }
    public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onAnswered);
        RequireUi(nameof(ShowInteractiveMessage)).ShowMessage(text, onAnswered, cancellationToken);
    }
    public EngineValue GetMenuValue(string menuName, string memberPath)
    {
        if (SwfGfxLive.Registry.TryGet(menuName, memberPath, out var value))
            return value;
        if (!SwfGfxLive.Registry.TryGetBridge(menuName, out _))
            WarnMissingBridge(menuName, memberPath);
        return EngineValue.None;
    }
    public void SetMenuValue(string menuName, string memberPath, EngineValue value)
    {
        if (SwfGfxLive.Registry.TrySet(menuName, memberPath, value))
            return;
        if (!SwfGfxLive.Registry.TryGetBridge(menuName, out _))
            WarnMissingBridge(menuName, memberPath);
    }
    public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments)
    {
        if (SwfGfxLive.Registry.TryInvoke(menuName, memberPath, arguments, out var result))
            return result;
        if (!SwfGfxLive.Registry.TryGetBridge(menuName, out _))
            WarnMissingBridge(menuName, memberPath);
        return EngineValue.None;
    }
}
