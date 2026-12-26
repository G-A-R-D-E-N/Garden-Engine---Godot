using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.F4se;

/// <summary>
/// Lightweight thread-safe key state tracker backing F4SE <c>Input</c> natives.
/// </summary>
public sealed class F4seKeyStateTracker
{
    private readonly object _sync = new();
    private readonly HashSet<int> _heldKeys = new();

    public int LastTappedKey { get; private set; }
    public int TapCount { get; private set; }

    public bool IsKeyPressed(int dxScanCode)
    {
        lock (_sync)
        {
            return _heldKeys.Contains(dxScanCode);
        }
    }

    public void HoldKey(int dxScanCode)
    {
        lock (_sync)
        {
            _heldKeys.Add(dxScanCode);
        }
    }

    public void ReleaseKey(int dxScanCode)
    {
        lock (_sync)
        {
            _heldKeys.Remove(dxScanCode);
        }
    }

    public void TapKey(int dxScanCode)
    {
        lock (_sync)
        {
            LastTappedKey = dxScanCode;
            TapCount++;
            _heldKeys.Remove(dxScanCode);
        }
    }
}

/// <summary>
/// Registers built-in F4SE core Papyrus natives (<c>F4SE</c>, <c>Input</c>, <c>UI</c>)
/// using <see cref="RadicleScriptHost.TryRegisterNative(NativeId, Func{IReadOnlyList{PapyrusValue}, PapyrusValue}, NativeTargetKind, string?)"/>
/// so existing vanilla natives are never clobbered.
/// </summary>
public static class F4seCoreNativeAdapters
{
    public const string F4seScriptName = "F4SE";
    public const string InputScriptName = "Input";
    public const string UiScriptName = "UI";

    private static readonly Dictionary<string, int> DefaultControlKeyCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Activate"] = 18,     // E
        ["Jump"] = 57,         // Space
        ["Sprint"] = 56,       // LAlt
        ["Sneak"] = 29,        // LCtrl
        ["ReadyWeapon"] = 19,  // R
        ["Pipboy"] = 15,       // Tab
        ["Pause"] = 1,         // Esc
        ["QuickSave"] = 63,    // F5
        ["QuickLoad"] = 67,    // F9
        ["Forward"] = 17,      // W
        ["Back"] = 31,         // S
        ["StrafeLeft"] = 30,   // A
        ["StrafeRight"] = 32,  // D
        ["ToggleRun"] = 58,    // CapsLock
        ["AutoMove"] = 45,     // X
        ["TogglePOV"] = 47,    // V
        ["Favorites"] = 33,    // F
        ["Wait"] = 20,         // T
        ["VATS"] = 16,         // Q
    };

    private static readonly Dictionary<int, string> DefaultKeyCodeControls =
        DefaultControlKeyCodes.ToDictionary(kvp => kvp.Value, kvp => kvp.Key);

    private static readonly HashSet<string> KnownVanillaMenus = new(StringComparer.OrdinalIgnoreCase)
    {
        "PipboyMenu",
        "PauseMenu",
        "MainMenu",
        "HUDMenu",
        "DialogueMenu",
        "BarterMenu",
        "ContainerMenu",
        "LockpickingMenu",
        "MapMenu",
        "FavoritesMenu",
        "InventoryMenu",
        "WorkshopMenu",
        "LooksMenu",
        "MessageBoxMenu",
        "LoadingMenu",
        "Console",
        "TerminalMenu",
        "BookMenu",
        "ExamineMenu",
        "SleepWaitMenu",
        "LevelUpMenu",
    };

    private static readonly object Sync = new();
    private static F4seCompatibilityHost _currentHost = new();
    private static F4seKeyStateTracker _currentKeyTracker = new();

    public static F4seCompatibilityHost CurrentHost
    {
        get { lock (Sync) return _currentHost; }
        set { lock (Sync) _currentHost = value ?? new F4seCompatibilityHost(); }
    }

    public static F4seKeyStateTracker CurrentKeyTracker
    {
        get { lock (Sync) return _currentKeyTracker; }
        set { lock (Sync) _currentKeyTracker = value ?? new F4seKeyStateTracker(); }
    }

    /// <summary>
    /// Registers F4SE, Input, and UI Papyrus natives onto <paramref name="host"/> without
    /// clobbering existing registrations.
    /// </summary>
    /// <returns>The number of native functions newly registered.</returns>
    public static int Enable(
        RadicleScriptHost host,
        IEngineServices? services = null,
        F4seCompatibilityHost? compatHost = null,
        F4seKeyStateTracker? keyTracker = null,
        bool onlyIfScriptLoaded = false)
    {
        ArgumentNullException.ThrowIfNull(host);

        var compat = compatHost ?? CurrentHost;
        var keys = keyTracker ?? CurrentKeyTracker;
        var registered = 0;

        bool ShouldBind(string script) => !onlyIfScriptLoaded || host.HasScript(script);

        void TryBind(string script, string function, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body)
        {
            if (host.TryRegisterNative(new NativeId(script, function), body, NativeTargetKind.Static))
            {
                registered++;
            }
        }

        if (ShouldBind(F4seScriptName))
        {
            TryBind(F4seScriptName, "GetVersion", _ => PapyrusValue.FromInt(compat.Version.Major));
            TryBind(F4seScriptName, "GetVersionMinor", _ => PapyrusValue.FromInt(compat.Version.Minor));
            TryBind(F4seScriptName, "GetVersionBeta", _ => PapyrusValue.FromInt(compat.Version.Beta));
            TryBind(F4seScriptName, "GetVersionRelease", _ => PapyrusValue.FromInt(compat.Version.Release));
            TryBind(F4seScriptName, "GetPluginVersion", args =>
                PapyrusValue.FromInt(compat.GetPluginVersion(ArgString(args, 0))));
        }

        if (ShouldBind(InputScriptName))
        {
            TryBind(InputScriptName, "IsKeyPressed", args =>
                PapyrusValue.FromBool(keys.IsKeyPressed(ArgInt(args, 0))));
            TryBind(InputScriptName, "TapKey", args =>
            {
                keys.TapKey(ArgInt(args, 0));
                return PapyrusValue.None;
            });
            TryBind(InputScriptName, "HoldKey", args =>
            {
                keys.HoldKey(ArgInt(args, 0));
                return PapyrusValue.None;
            });
            TryBind(InputScriptName, "ReleaseKey", args =>
            {
                keys.ReleaseKey(ArgInt(args, 0));
                return PapyrusValue.None;
            });
            TryBind(InputScriptName, "GetMappedKey", args =>
            {
                var control = ArgString(args, 0);
                var deviceType = ArgInt(args, 1);
                if ((deviceType == 0 || deviceType < 0 || deviceType == 0xFF) &&
                    !string.IsNullOrWhiteSpace(control) &&
                    DefaultControlKeyCodes.TryGetValue(control, out var keyCode))
                {
                    return PapyrusValue.FromInt(keyCode);
                }
                return PapyrusValue.FromInt(-1);
            });
            TryBind(InputScriptName, "GetMappedControl", args =>
            {
                var keyCode = ArgInt(args, 0);
                return PapyrusValue.FromString(
                    DefaultKeyCodeControls.TryGetValue(keyCode, out var control) ? control : string.Empty);
            });
        }

        if (ShouldBind(UiScriptName))
        {
            TryBind(UiScriptName, "IsMenuOpen", args =>
            {
                var menuName = ArgString(args, 0);
                return PapyrusValue.FromBool(SafeIsMenuOpen(services, menuName));
            });
            TryBind(UiScriptName, "OpenMenu", args =>
            {
                var menuName = ArgString(args, 0);
                if (services is null || string.IsNullOrWhiteSpace(menuName))
                {
                    return PapyrusValue.FromBool(false);
                }
                try
                {
                    return PapyrusValue.FromBool(services.UiMenus.OpenMenu(menuName));
                }
                catch
                {
                    return PapyrusValue.FromBool(false);
                }
            });
            TryBind(UiScriptName, "CloseMenu", args =>
            {
                var menuName = ArgString(args, 0);
                if (services is null || string.IsNullOrWhiteSpace(menuName))
                {
                    return PapyrusValue.FromBool(false);
                }
                try
                {
                    return PapyrusValue.FromBool(services.UiMenus.CloseMenu(menuName));
                }
                catch
                {
                    return PapyrusValue.FromBool(false);
                }
            });
            TryBind(UiScriptName, "IsMenuRegistered", args =>
            {
                var menuName = ArgString(args, 0);
                return PapyrusValue.FromBool(
                    !string.IsNullOrWhiteSpace(menuName)
                    && (KnownVanillaMenus.Contains(menuName) || SafeIsMenuOpen(services, menuName)));
            });
            TryBind(UiScriptName, "Get", args =>
            {
                if (services is null) return PapyrusValue.None;
                try
                {
                    var menuName = ArgString(args, 0);
                    var memberPath = ArgString(args, 1);
                    return NativeReferenceKeys.FromEngineValue(services.UiMenus.GetMenuValue(menuName, memberPath));
                }
                catch
                {
                    return PapyrusValue.None;
                }
            });
            TryBind(UiScriptName, "Set", args =>
            {
                if (services is null) return PapyrusValue.None;
                try
                {
                    var menuName = ArgString(args, 0);
                    var memberPath = ArgString(args, 1);
                    var value = args.Count > 2
                        ? RadicleNativeRegistry.ToEngineValue(args[2], services)
                        : EngineValue.None;
                    services.UiMenus.SetMenuValue(menuName, memberPath, value);
                }
                catch
                {
                    // Safe fallback: ignore unsupported menu member writes.
                }

                return PapyrusValue.None;
            });
            TryBind(UiScriptName, "Invoke", args =>
            {
                if (services is null) return PapyrusValue.None;
                try
                {
                    var menuName = ArgString(args, 0);
                    var memberPath = ArgString(args, 1);
                    var invokeArgs = args.Count > 2
                        ? args.Skip(2).Select(a => RadicleNativeRegistry.ToEngineValue(a, services)).ToArray()
                        : Array.Empty<EngineValue>();
                    return NativeReferenceKeys.FromEngineValue(
                        services.UiMenus.InvokeMenuMember(menuName, memberPath, invokeArgs));
                }
                catch
                {
                    return PapyrusValue.None;
                }
            });
        }

        if (!compat.IsPluginSuppressed("ConsoleUtilF4"))
        {
            registered += ConsoleUtilNativePlugin.Bind(host, onlyIfScriptLoaded);
        }

        if (!compat.IsPluginSuppressed("SUP_F4SE"))
        {
            registered += SupF4seNativePlugin.Bind(host, services, onlyIfScriptLoaded);
        }

        if (!compat.IsPluginSuppressed("Lighthouse"))
        {
            registered += LighthouseNativePlugin.Bind(host, onlyIfScriptLoaded);
        }

        if (!compat.IsPluginSuppressed("HUDFramework"))
        {
            registered += HudFrameworkNativePlugin.Bind(host, onlyIfScriptLoaded);
        }

        if (!compat.IsPluginSuppressed("PowerGridTools"))
        {
            registered += PowerGridToolsNativePlugin.Bind(host, onlyIfScriptLoaded);
        }

        if (!compat.IsPluginSuppressed("wsfw_identifier"))
        {
            registered += WsfwIdentifierNativePlugin.Bind(host, onlyIfScriptLoaded);
        }

        if (services is not null)
        {
            compat.RegisterPluginNatives(host, services);
        }

        return registered;
    }

    /// <summary>
    /// Registers a safe stub for an unbound unknown-DLL native that logs a warning
    /// once per <c>Script.Function</c> and returns a safe typed default value.
    /// </summary>
    public static bool TryRegisterSafeStub(
        IScriptHost host,
        string scriptName,
        string functionName,
        PapyrusValueKind returnKind = PapyrusValueKind.None,
        NativeTargetKind targetKind = NativeTargetKind.Static,
        F4seCompatibilityHost? compatHost = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptName);
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);

        var compat = compatHost ?? CurrentHost;
        var defaultValue = DefaultValueFor(returnKind);
        return host.TryRegisterNative(
            new NativeId(scriptName, functionName),
            _ =>
            {
                compat.RecordStubCall(scriptName, functionName);
                return defaultValue;
            },
            targetKind);
    }

    public static PapyrusValue DefaultValueFor(PapyrusValueKind kind) => kind switch
    {
        PapyrusValueKind.Int => PapyrusValue.FromInt(0),
        PapyrusValueKind.Float => PapyrusValue.FromFloat(0.0),
        PapyrusValueKind.Bool => PapyrusValue.FromBool(false),
        PapyrusValueKind.String => PapyrusValue.FromString(string.Empty),
        _ => PapyrusValue.None,
    };

    private static bool SafeIsMenuOpen(IEngineServices? services, string menuName)
    {
        if (services is null || string.IsNullOrWhiteSpace(menuName))
        {
            return false;
        }

        try
        {
            return services.UiMenus.IsMenuOpen(menuName);
        }
        catch
        {
            return false;
        }
    }

    private static string ArgString(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.String
            ? args[index].Text ?? string.Empty
            : string.Empty;

    private static int ArgInt(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.Int
            ? unchecked((int)args[index].Integer)
            : 0;
}
