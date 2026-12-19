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

    private static string MenuId(string name) => name.Equals("PipboyMenu", StringComparison.OrdinalIgnoreCase) ? "pipboy" : name;
    public bool IsInMenuMode() => Host?.UiGame.IsAnyMenuOpen ?? false;
    public bool IsMenuOpen(string menuName) => !string.IsNullOrWhiteSpace(menuName) && (Host?.UiGame.Menus.Stack.Menus.Any(menu => string.Equals(menu.Id, MenuId(menuName), StringComparison.OrdinalIgnoreCase)) ?? false);
    public bool OpenMenu(string menuName) => string.Equals(menuName, "PipboyMenu", StringComparison.OrdinalIgnoreCase) && (Host?.OpenPipBoy() ?? false);
    public bool CloseMenu(string menuName)
    {
        var host = Host;
        if (host is null || string.IsNullOrWhiteSpace(menuName) || !string.Equals(host.UiGame.Menus.Stack.Top?.Id, MenuId(menuName), StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(menuName, "PipboyMenu", StringComparison.OrdinalIgnoreCase) && host.UiGame.Menus.TopView is OpenCommonwealth.UI.PipBoy.PipBoyMenu pipboy)
        {
            pipboy.RequestClose();
            return true;
        }
        return host.UiGame.CloseMenu();
    }
    public MenuModalMode GetActiveModalMode() => IsInMenuMode() ? MenuModalMode.PauseWorld : MenuModalMode.None;
    private static UnimplementedNativeException NoMemberAccess(string menuName, string memberPath) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, $"{menuName}.{memberPath}", "no menu member access is connected", RefusalReason.MissingService);
    private IUiService RequireUi(string operation) =>
        Host?.PapyrusUiService ?? runtime.Flow.HeadlessUiService
        ?? throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, operation, "no message UI is attached", RefusalReason.MissingService);
    public void ShowNotification(string text) => RequireUi(nameof(ShowNotification)).Notify(text);
    public void ShowMessageBox(string text) => RequireUi(nameof(ShowMessageBox)).MessageBox(text);
    public void ShowTerminalText(string text) => RequireUi(nameof(ShowTerminalText)).Terminal(text);
    public void ShowInteractiveMessage(string text, Action<int> onAnswered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onAnswered);
        RequireUi(nameof(ShowInteractiveMessage)).ShowMessage(text, onAnswered, cancellationToken);
    }
    public EngineValue GetMenuValue(string menuName, string memberPath)
    {
        if (SwfGfxLive.Registry.TryGet(menuName, memberPath, out var value))
            return value;
        if (SwfGfxLive.Registry.TryGetBridge(menuName, out _))
            return EngineValue.None;
        throw NoMemberAccess(menuName, memberPath);
    }
    public void SetMenuValue(string menuName, string memberPath, EngineValue value)
    {
        if (SwfGfxLive.Registry.TrySet(menuName, memberPath, value))
            return;
        if (SwfGfxLive.Registry.TryGetBridge(menuName, out _))
            return;
        throw NoMemberAccess(menuName, memberPath);
    }
    public EngineValue InvokeMenuMember(string menuName, string memberPath, IReadOnlyList<EngineValue> arguments)
    {
        if (SwfGfxLive.Registry.TryInvoke(menuName, memberPath, arguments, out var result))
            return result;
        if (SwfGfxLive.Registry.TryGetBridge(menuName, out _))
            return EngineValue.None;
        throw NoMemberAccess(menuName, memberPath);
    }
}
