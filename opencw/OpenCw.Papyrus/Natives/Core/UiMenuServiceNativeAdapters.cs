using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class UiMenuServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Debug", "Notification"),
        new("Debug", "MessageBox"),
        new("UI", "OpenMenu"),
        new("UI", "CloseMenu"),
        new("UI", "IsMenuOpen"),
        new("UI", "Get"),
        new("UI", "Set"),
        new("UI", "Invoke"),
    };

    [PapyrusNative("Debug", "Notification", IsGlobal = true)]
    public static void Notification(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.ShowNotification(Text(arguments, 0));

    [PapyrusNative("Debug", "MessageBox", IsGlobal = true)]
    public static void MessageBox(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.ShowMessageBox(Text(arguments, 0));

    [PapyrusNative("UI", "OpenMenu", IsGlobal = true)]
    public static void OpenMenu(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.OpenMenu(Text(arguments, 0));

    [PapyrusNative("UI", "CloseMenu", IsGlobal = true)]
    public static bool CloseMenu(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.CloseMenu(Text(arguments, 0));

    [PapyrusNative("UI", "IsMenuOpen", IsGlobal = true)]
    public static bool IsMenuOpen(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.IsMenuOpen(Text(arguments, 0));

    [PapyrusNative("UI", "Get", IsGlobal = true)]
    public static EngineValue Get(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.GetMenuValue(Text(arguments, 0), Text(arguments, 1));

    [PapyrusNative("UI", "Set", IsGlobal = true)]
    public static void Set(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments) =>
        uiMenus.SetMenuValue(Text(arguments, 0), Text(arguments, 1), Arg(arguments, 2));

    [PapyrusNative("UI", "Invoke", IsGlobal = true)]
    public static EngineValue Invoke(IUiMenuService uiMenus, IReadOnlyList<EngineValue> arguments)
    {
        var menu = Text(arguments, 0);
        var path = Text(arguments, 1);
        var rest = arguments.Count <= 2 ? Array.Empty<EngineValue>() : arguments.Skip(2).ToArray();
        return uiMenus.InvokeMenuMember(menu, path, rest);
    }

    private static string Text(IReadOnlyList<EngineValue> arguments, int index) =>
        arguments.Count > index && arguments[index].Kind is EngineValueKind.String or EngineValueKind.None
            ? (arguments[index].Text ?? string.Empty)
            : throw new InvalidOperationException($"native argument {index} must be a string");

    private static EngineValue Arg(IReadOnlyList<EngineValue> arguments, int index) =>
        arguments.Count > index ? arguments[index] : throw new InvalidOperationException($"native argument {index} is missing");
}
