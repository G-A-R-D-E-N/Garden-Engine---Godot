using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives.Mcm;

public delegate void McmSettingChangedHandler(string modName, string settingId, string value);

public interface IMcmDiagnosticSink
{
    void Log(string message);
}

public interface IMcmGameSettingResolver
{
    float? TryGetFloat(string name);
    int? TryGetInt(string name);
    string? TryGetString(string name);
}

/// <summary>
/// Lightweight backend contract for Papyrus <c>MCM</c> native calls.
/// Lives in <c>OpenCw.Papyrus</c> so <c>OpenCw.Ui</c> can plug in <c>McmIniStore</c>
/// without introducing a circular project reference.
/// </summary>
public interface IMcmNativeBackend
{
    bool GetModSettingBool(string modName, string settingId);
    int GetModSettingInt(string modName, string settingId);
    float GetModSettingFloat(string modName, string settingId);
    string GetModSettingString(string modName, string settingId);

    void SetModSettingBool(string modName, string settingId, bool value, bool raiseEvent = true);
    void SetModSettingInt(string modName, string settingId, int value, bool raiseEvent = true);
    void SetModSettingFloat(string modName, string settingId, float value, bool raiseEvent = true);
    void SetModSettingString(string modName, string settingId, string value, bool raiseEvent = true);

    int GetKeybind(string modName, string keybindId);
    void SetKeybind(string modName, string keybindId, int keyCode);

    void RefreshMenu();

    event McmSettingChangedHandler? SettingChanged;
    event Action? MenuRefreshRequested;
}

/// <summary>
/// Thread-safe in-memory <see cref="IMcmNativeBackend"/> used as the default fallback
/// for standalone sessions and unit tests.
/// </summary>
public sealed class InMemoryMcmNativeBackend : IMcmNativeBackend
{
    private readonly object _sync = new();
    private readonly Dictionary<(string Mod, string Id), string> _settings = new(KeyComparer.Instance);
    private readonly Dictionary<(string Mod, string Id), int> _keybinds = new(KeyComparer.Instance);
    private int _refreshCount;

    public event McmSettingChangedHandler? SettingChanged;
    public event Action? MenuRefreshRequested;

    public int RefreshCount
    {
        get { lock (_sync) return _refreshCount; }
    }

    public bool GetModSettingBool(string modName, string settingId)
    {
        var raw = GetRaw(modName, settingId);
        return ParseBool(raw);
    }

    public int GetModSettingInt(string modName, string settingId)
    {
        var raw = GetRaw(modName, settingId);
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return (int)Math.Truncate(d);
        return 0;
    }

    public float GetModSettingFloat(string modName, string settingId)
    {
        var raw = GetRaw(modName, settingId);
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f;
    }

    public string GetModSettingString(string modName, string settingId) =>
        GetRaw(modName, settingId) ?? string.Empty;

    public void SetModSettingBool(string modName, string settingId, bool value, bool raiseEvent = true) =>
        SetRaw(modName, settingId, value ? "1" : "0", raiseEvent);

    public void SetModSettingInt(string modName, string settingId, int value, bool raiseEvent = true) =>
        SetRaw(modName, settingId, value.ToString(CultureInfo.InvariantCulture), raiseEvent);

    public void SetModSettingFloat(string modName, string settingId, float value, bool raiseEvent = true) =>
        SetRaw(modName, settingId, value.ToString("R", CultureInfo.InvariantCulture), raiseEvent);

    public void SetModSettingString(string modName, string settingId, string value, bool raiseEvent = true) =>
        SetRaw(modName, settingId, value ?? string.Empty, raiseEvent);

    public int GetKeybind(string modName, string keybindId)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(keybindId)) return 0;
        lock (_sync)
        {
            return _keybinds.TryGetValue((modName, keybindId), out var code) ? code : 0;
        }
    }

    public void SetKeybind(string modName, string keybindId, int keyCode)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(keybindId)) return;
        lock (_sync)
        {
            _keybinds[(modName, keybindId)] = keyCode;
        }
    }

    public void RefreshMenu()
    {
        lock (_sync) _refreshCount++;
        MenuRefreshRequested?.Invoke();
    }

    private string? GetRaw(string modName, string settingId)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(settingId)) return null;
        lock (_sync)
        {
            return _settings.TryGetValue((modName, settingId), out var value) ? value : null;
        }
    }

    private void SetRaw(string modName, string settingId, string value, bool raiseEvent)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(settingId)) return;
        lock (_sync)
        {
            _settings[(modName, settingId)] = value;
        }
        if (raiseEvent)
        {
            SettingChanged?.Invoke(modName, settingId, value);
        }
    }

    internal static bool ParseBool(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        if (trimmed.Equals("1", StringComparison.Ordinal) ||
            trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            return i != 0;
        }
        return false;
    }

    private sealed class KeyComparer : IEqualityComparer<(string Mod, string Id)>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals((string Mod, string Id) x, (string Mod, string Id) y) =>
            string.Equals(x.Mod, y.Mod, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Mod, string Id) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Mod ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id ?? string.Empty));
    }
}

/// <summary>
/// Registers Fallout 4 Mod Configuration Menu (<c>MCM</c>) static Papyrus natives on an <see cref="IScriptHost"/>.
/// </summary>
public static class McmPapyrusNatives
{
    private delegate PapyrusValue McmNativeHandler(IReadOnlyList<PapyrusValue> args);

    public const string ScriptName = "MCM";
    public const int VersionCode = 9;
    public const string SettingChangeEventPrefix = "OnMCMSettingChange|";
    public const string SettingChangeEventName = "OnMCMSettingChange";
    public const string MenuOpenEventPrefix = "OnMCMMenuOpen|";
    public const string MenuOpenEventName = "OnMCMMenuOpen";
    public const string MenuOpenLegacyEventName = "OnMCMOpen";
    public const string MenuCloseEventPrefix = "OnMCMMenuClose|";
    public const string MenuCloseEventName = "OnMCMMenuClose";
    public const string MenuCloseLegacyEventName = "OnMCMClose";
    public const string ControlDownEventName = "OnControlDown";
    public const string ControlUpEventName = "OnControlUp";

    private static readonly object Sync = new();
    private static IMcmNativeBackend _currentBackend = new InMemoryMcmNativeBackend();
    private static CustomEventRegistry? _currentCustomEvents;
    private static IMcmDiagnosticSink? _diagnosticSink;

    private static readonly PapyrusValue McmSender =
        PapyrusValue.FromObject(new EngineObjectReference(ScriptName) { ScriptType = ScriptName });

    /// <summary>
    /// Thread-safe global backend used by bound <c>MCM</c> natives when no explicit per-session backend was supplied.
    /// Setting this to <c>null</c> resets it to a fresh <see cref="InMemoryMcmNativeBackend"/>.
    /// </summary>
    public static IMcmNativeBackend CurrentBackend
    {
        get { lock (Sync) return _currentBackend; }
        set { lock (Sync) _currentBackend = value ?? new InMemoryMcmNativeBackend(); }
    }

    /// <summary>
    /// Optional thread-safe global <see cref="CustomEventRegistry"/> fallback for dispatching
    /// <c>OnMCMSettingChange|&lt;modName&gt;</c> custom events.
    /// </summary>
    public static CustomEventRegistry? CurrentCustomEvents
    {
        get { lock (Sync) return _currentCustomEvents; }
        set { lock (Sync) _currentCustomEvents = value; }
    }

    /// <summary>
    /// Optional thread-safe diagnostic sink for emitting <c>[MCM-VERIFY]</c> lines from
    /// Papyrus <c>MCM</c> native writes, keybinds, menu refreshes, and event dispatches
    /// without adding a circular dependency on <c>OpenCw.Ui</c>.
    /// </summary>
    public static IMcmDiagnosticSink? DiagnosticSink
    {
        get { lock (Sync) return _diagnosticSink; }
        set { lock (Sync) _diagnosticSink = value; }
    }

    private static void EmitDiagnostic(string message)
    {
        IMcmDiagnosticSink? sink;
        lock (Sync) sink = _diagnosticSink;
        if (sink is null) return;
        sink.Log($"{DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)} [MCM-VERIFY] {message}");
    }

    private static IMcmGameSettingResolver? _gameSettingResolver;

    /// <summary>
    /// Optional runtime resolver for live GMST overrides edited via MCM.
    /// Wired by the host layer to <c>GameSettingOverrides.Current</c>.
    /// </summary>
    public static IMcmGameSettingResolver? GameSettingResolver
    {
        get { lock (Sync) return _gameSettingResolver; }
        set { lock (Sync) _gameSettingResolver = value; }
    }

    /// <summary>
    /// Dispatches both scoped <c>OnMCMSettingChange|&lt;modName&gt;</c> (<c>[settingId]</c>) and
    /// unscoped <c>OnMCMSettingChange</c> (<c>[modName, settingId]</c>) to listening Papyrus scripts.
    /// </summary>
    public static bool DispatchSettingChanged(string modName, string settingId, CustomEventRegistry? customEvents = null)
    {
        if (string.IsNullOrEmpty(modName))
        {
            EmitDiagnostic($"EVENT SKIPPED origin=Papyrus target=EVENT:{SettingChangeEventPrefix} setting={settingId} dispatched=false detail=empty-mod-name");
            return false;
        }
        var scoped = DispatchCustomEvent(SettingChangeEventPrefix + modName, new[] { PapyrusValue.FromString(settingId) }, customEvents);
        var unscoped = DispatchCustomEvent(SettingChangeEventName, new[] { PapyrusValue.FromString(modName), PapyrusValue.FromString(settingId) }, customEvents);
        return scoped || unscoped;
    }

    /// <summary>
    /// Dispatches <c>OnMCMMenuOpen|&lt;modName&gt;</c>, <c>OnMCMMenuOpen</c>, and legacy <c>OnMCMOpen</c>.
    /// </summary>
    public static bool DispatchMenuOpen(string modName, CustomEventRegistry? customEvents = null)
    {
        if (string.IsNullOrEmpty(modName))
        {
            EmitDiagnostic($"EVENT SKIPPED origin=Papyrus target=EVENT:{MenuOpenEventPrefix} dispatched=false detail=empty-mod-name");
            return false;
        }
        var args = new[] { PapyrusValue.FromString(modName) };
        var scoped = DispatchCustomEvent(MenuOpenEventPrefix + modName, args, customEvents);
        var unscoped = DispatchCustomEvent(MenuOpenEventName, args, customEvents);
        var legacy = DispatchCustomEvent(MenuOpenLegacyEventName, args, customEvents);
        return scoped || unscoped || legacy;
    }

    /// <summary>
    /// Dispatches <c>OnMCMMenuClose|&lt;modName&gt;</c>, <c>OnMCMMenuClose</c>, and legacy <c>OnMCMClose</c>.
    /// </summary>
    public static bool DispatchMenuClose(string modName, CustomEventRegistry? customEvents = null)
    {
        if (string.IsNullOrEmpty(modName))
        {
            EmitDiagnostic($"EVENT SKIPPED origin=Papyrus target=EVENT:{MenuCloseEventPrefix} dispatched=false detail=empty-mod-name");
            return false;
        }
        var args = new[] { PapyrusValue.FromString(modName) };
        var scoped = DispatchCustomEvent(MenuCloseEventPrefix + modName, args, customEvents);
        var unscoped = DispatchCustomEvent(MenuCloseEventName, args, customEvents);
        var legacy = DispatchCustomEvent(MenuCloseLegacyEventName, args, customEvents);
        return scoped || unscoped || legacy;
    }

    /// <summary>
    /// Dispatches <c>OnControlDown</c> or <c>OnControlUp</c> for an MCM keybind control
    /// to both matching scripts on <paramref name="targetForm"/> (when <paramref name="host"/> is provided)
    /// and any listeners registered on the synthetic <c>MCM</c> custom-event sender.
    /// </summary>
    public static bool DispatchControlEvent(
        string targetForm,
        string controlId,
        bool isDown,
        CustomEventRegistry? customEvents = null,
        IScriptHost? host = null)
    {
        var eventName = isDown ? ControlDownEventName : ControlUpEventName;
        if (string.IsNullOrEmpty(controlId))
        {
            EmitDiagnostic($"EVENT SKIPPED origin=Papyrus target=EVENT:{eventName} form={targetForm} control={controlId} dispatched=false detail=empty-control-id");
            return false;
        }
        var arg = PapyrusValue.FromString(controlId);
        var deliveredToForm = false;
        if (host is not null && !string.IsNullOrWhiteSpace(targetForm))
        {
            foreach (var inst in host.Instances)
            {
                if (inst.Detached || inst.Owner is not { } owner) continue;
                var ownerMatches = string.Equals(owner.Key, targetForm, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(owner.BaseFormKey, targetForm, StringComparison.OrdinalIgnoreCase);
                if (!ownerMatches || !inst.DefinesFunction(eventName)) continue;
                host.RunEvent(inst, eventName, arg);
                deliveredToForm = true;
            }
        }
        var registryDispatched = DispatchCustomEvent(eventName, new[] { arg }, customEvents);
        var dispatched = deliveredToForm || registryDispatched;
        EmitDiagnostic($"CONTROL {(dispatched ? "OK" : "SKIPPED")} event={eventName} form={targetForm} control={controlId} isDown={(isDown ? "true" : "false")} formDelivered={(deliveredToForm ? "true" : "false")}");
        return dispatched;
    }

    /// <summary>
    /// Dispatches a custom event from the <c>MCM</c> sender object via
    /// <paramref name="customEvents"/> or <see cref="CurrentCustomEvents"/>.
    /// </summary>
    public static bool DispatchCustomEvent(string eventName, IReadOnlyList<PapyrusValue> args, CustomEventRegistry? customEvents = null)
    {
        var usingCurrent = customEvents is null;
        var registry = customEvents ?? CurrentCustomEvents;
        var registryAttached = registry is not null;
        if (registry is null || string.IsNullOrEmpty(eventName))
        {
            EmitDiagnostic($"EVENT SKIPPED origin=Papyrus target=EVENT:{eventName} dispatched=false registryAttached={(registryAttached ? "true" : "false")} source={(usingCurrent ? "CurrentCustomEvents" : "explicit")}");
            return false;
        }

        var dispatched = registry.SendCustom(McmSender, eventName, PapyrusValue.FromArray(args));
        EmitDiagnostic($"EVENT {(dispatched ? "OK" : "SKIPPED")} origin=Papyrus target=EVENT:{eventName} dispatched={(dispatched ? "true" : "false")} registryAttached=true source={(usingCurrent ? "CurrentCustomEvents" : "explicit")}");
        return dispatched;
    }

    /// <summary>
    /// Registers live <c>Game.GetGameSettingFloat/Int/String</c> natives backed by the
    /// configured GMST override hooks when the <c>Game</c> script is loaded.
    /// Must run before generated fallback stubs bind with <c>TryRegisterNative</c>.
    /// </summary>
    public static void BindGameSettingOverrides(IScriptHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.HasScript("Game")) return;

        host.RegisterNative(new NativeId("Game", "GetGameSettingFloat"), args =>
        {
            var name = args.Count > 0 ? ReadString(args[0]) : string.Empty;
            var value = GameSettingResolver?.TryGetFloat(name);
            return PapyrusValue.FromFloat(value ?? 0f);
        }, NativeTargetKind.Static);

        host.RegisterNative(new NativeId("Game", "GetGameSettingInt"), args =>
        {
            var name = args.Count > 0 ? ReadString(args[0]) : string.Empty;
            var value = GameSettingResolver?.TryGetInt(name);
            return PapyrusValue.FromInt(value ?? 0);
        }, NativeTargetKind.Static);

        host.RegisterNative(new NativeId("Game", "GetGameSettingString"), args =>
        {
            var name = args.Count > 0 ? ReadString(args[0]) : string.Empty;
            var value = GameSettingResolver?.TryGetString(name);
            return PapyrusValue.FromString(value ?? string.Empty);
        }, NativeTargetKind.Static);
    }

    /// <summary>
    /// Binds all <c>MCM</c> static Papyrus natives onto <paramref name="host"/>.
    /// </summary>
    /// <returns>The number of native functions registered.</returns>
    public static int Bind(
        IScriptHost host,
        IMcmNativeBackend? backend = null,
        CustomEventRegistry? customEvents = null,
        bool onlyIfScriptLoaded = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (onlyIfScriptLoaded && !host.HasScript(ScriptName))
        {
            return 0;
        }

        IMcmNativeBackend ResolveBackend() => backend ?? CurrentBackend;

        void NotifySettingChanged(string modName, string settingId) =>
            DispatchSettingChanged(modName, settingId, customEvents);

        var count = 0;

        void Register(string function, McmNativeHandler body)
        {
            host.RegisterNative(new NativeId(ScriptName, function), args => body(args), NativeTargetKind.Static);
            count++;
        }

        Register("GetVersionCode", _ => PapyrusValue.FromInt(VersionCode));
        Register("IsInstalled", _ => PapyrusValue.FromBool(true));

        Register("GetModSettingBool", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "GetModSettingBool");
            return PapyrusValue.FromBool(ResolveBackend().GetModSettingBool(modName, settingId));
        });

        Register("GetModSettingInt", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "GetModSettingInt");
            return PapyrusValue.FromInt(ResolveBackend().GetModSettingInt(modName, settingId));
        });

        Register("GetModSettingFloat", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "GetModSettingFloat");
            return PapyrusValue.FromFloat(ResolveBackend().GetModSettingFloat(modName, settingId));
        });

        Register("GetModSettingString", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "GetModSettingString");
            return PapyrusValue.FromString(ResolveBackend().GetModSettingString(modName, settingId));
        });

        Register("SetModSettingBool", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingBool", expectedCount: 3);
            var value = ReadBool(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingBool(modName, settingId).ToString() : string.Empty;
            resolved.SetModSettingBool(modName, settingId, value, raiseEvent: true);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingBool(modName, settingId);
                EmitDiagnostic($"{(readBack == value ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusBool target={settingId} old={oldValue} requested={value} readback={readBack} event=true");
            }
            NotifySettingChanged(modName, settingId);
            return PapyrusValue.None;
        });

        Register("SetModSettingBoolNoEvent", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingBoolNoEvent", expectedCount: 3);
            var value = ReadBool(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingBool(modName, settingId).ToString() : string.Empty;
            resolved.SetModSettingBool(modName, settingId, value, raiseEvent: false);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingBool(modName, settingId);
                EmitDiagnostic($"{(readBack == value ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusBool target={settingId} old={oldValue} requested={value} readback={readBack} event=false");
            }
            return PapyrusValue.None;
        });

        Register("SetModSettingInt", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingInt", expectedCount: 3);
            var value = ReadInt(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingInt(modName, settingId).ToString(CultureInfo.InvariantCulture) : string.Empty;
            resolved.SetModSettingInt(modName, settingId, value, raiseEvent: true);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingInt(modName, settingId);
                EmitDiagnostic($"{(readBack == value ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusInt target={settingId} old={oldValue} requested={value.ToString(CultureInfo.InvariantCulture)} readback={readBack.ToString(CultureInfo.InvariantCulture)} event=true");
            }
            NotifySettingChanged(modName, settingId);
            return PapyrusValue.None;
        });

        Register("SetModSettingIntNoEvent", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingIntNoEvent", expectedCount: 3);
            var value = ReadInt(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingInt(modName, settingId).ToString(CultureInfo.InvariantCulture) : string.Empty;
            resolved.SetModSettingInt(modName, settingId, value, raiseEvent: false);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingInt(modName, settingId);
                EmitDiagnostic($"{(readBack == value ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusInt target={settingId} old={oldValue} requested={value.ToString(CultureInfo.InvariantCulture)} readback={readBack.ToString(CultureInfo.InvariantCulture)} event=false");
            }
            return PapyrusValue.None;
        });

        Register("SetModSettingFloat", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingFloat", expectedCount: 3);
            var value = ReadFloat(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingFloat(modName, settingId).ToString("G", CultureInfo.InvariantCulture) : string.Empty;
            resolved.SetModSettingFloat(modName, settingId, value, raiseEvent: true);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingFloat(modName, settingId);
                var matched = Math.Abs(readBack - value) <= 1e-5f * Math.Max(1f, Math.Max(Math.Abs(readBack), Math.Abs(value)));
                EmitDiagnostic($"{(matched ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusFloat target={settingId} old={oldValue} requested={value.ToString("G", CultureInfo.InvariantCulture)} readback={readBack.ToString("G", CultureInfo.InvariantCulture)} event=true");
            }
            NotifySettingChanged(modName, settingId);
            return PapyrusValue.None;
        });

        Register("SetModSettingFloatNoEvent", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingFloatNoEvent", expectedCount: 3);
            var value = ReadFloat(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingFloat(modName, settingId).ToString("G", CultureInfo.InvariantCulture) : string.Empty;
            resolved.SetModSettingFloat(modName, settingId, value, raiseEvent: false);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingFloat(modName, settingId);
                var matched = Math.Abs(readBack - value) <= 1e-5f * Math.Max(1f, Math.Max(Math.Abs(readBack), Math.Abs(value)));
                EmitDiagnostic($"{(matched ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusFloat target={settingId} old={oldValue} requested={value.ToString("G", CultureInfo.InvariantCulture)} readback={readBack.ToString("G", CultureInfo.InvariantCulture)} event=false");
            }
            return PapyrusValue.None;
        });

        Register("SetModSettingString", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingString", expectedCount: 3);
            var value = ReadString(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingString(modName, settingId) : string.Empty;
            resolved.SetModSettingString(modName, settingId, value, raiseEvent: true);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingString(modName, settingId);
                var matched = string.Equals(readBack, value, StringComparison.Ordinal);
                EmitDiagnostic($"{(matched ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusString target={settingId} old={oldValue} requested={value} readback={readBack} event=true");
            }
            NotifySettingChanged(modName, settingId);
            return PapyrusValue.None;
        });

        Register("SetModSettingStringNoEvent", args =>
        {
            var (modName, settingId) = ReadModAndId(args, "SetModSettingStringNoEvent", expectedCount: 3);
            var value = ReadString(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldValue = hasSink ? resolved.GetModSettingString(modName, settingId) : string.Empty;
            resolved.SetModSettingString(modName, settingId, value, raiseEvent: false);
            if (hasSink)
            {
                var readBack = resolved.GetModSettingString(modName, settingId);
                var matched = string.Equals(readBack, value, StringComparison.Ordinal);
                EmitDiagnostic($"{(matched ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=PapyrusString target={settingId} old={oldValue} requested={value} readback={readBack} event=false");
            }
            return PapyrusValue.None;
        });

        Register("GetKeybind", args =>
        {
            var (modName, id) = ReadModAndId(args, "GetKeybind");
            return PapyrusValue.FromInt(ResolveBackend().GetKeybind(modName, id));
        });

        Register("SetKeybind", args =>
        {
            var (modName, id) = ReadModAndId(args, "SetKeybind", expectedCount: 3);
            var keyCode = ReadInt(args[2]);
            var resolved = ResolveBackend();
            var hasSink = DiagnosticSink is not null;
            var oldKeyCode = hasSink ? resolved.GetKeybind(modName, id) : 0;
            resolved.SetKeybind(modName, id, keyCode);
            if (hasSink)
            {
                var readBack = resolved.GetKeybind(modName, id);
                EmitDiagnostic($"{(readBack == keyCode ? "OK" : "MISMATCH")} origin=Papyrus mod={modName} kind=Keybind target={id} old={oldKeyCode.ToString(CultureInfo.InvariantCulture)} requested={keyCode.ToString(CultureInfo.InvariantCulture)} readback={readBack.ToString(CultureInfo.InvariantCulture)}");
            }
            return PapyrusValue.None;
        });

        Register("RefreshMenu", _ =>
        {
            ResolveBackend().RefreshMenu();
            EmitDiagnostic("ACTION OK origin=Papyrus target=MCM.RefreshMenu");
            return PapyrusValue.None;
        });

        return count;
    }

    private static (string ModName, string SettingId) ReadModAndId(
        IReadOnlyList<PapyrusValue> args,
        string functionName,
        int expectedCount = 2)
    {
        if (args.Count < expectedCount)
        {
            throw new InvalidOperationException($"MCM.{functionName} requires {expectedCount} arguments");
        }
        return (ReadString(args[0]), ReadString(args[1]));
    }

    private static string ReadString(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.String => value.Text ?? string.Empty,
        PapyrusValueKind.None => string.Empty,
        _ => value.ToString(),
    };

    private static bool ReadBool(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Bool => value.Flag,
        PapyrusValueKind.Int => value.Integer != 0,
        PapyrusValueKind.Float => Math.Abs(value.Real) > double.Epsilon,
        PapyrusValueKind.String => InMemoryMcmNativeBackend.ParseBool(value.Text),
        _ => false,
    };

    private static int ReadInt(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Int => unchecked((int)value.Integer),
        PapyrusValueKind.Float => (int)Math.Truncate(value.Real),
        PapyrusValueKind.Bool => value.Flag ? 1 : 0,
        PapyrusValueKind.String => int.TryParse(value.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0,
        _ => 0,
    };

    private static float ReadFloat(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Float => (float)value.Real,
        PapyrusValueKind.Int => value.Integer,
        PapyrusValueKind.Bool => value.Flag ? 1f : 0f,
        PapyrusValueKind.String => float.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f,
        _ => 0f,
    };
}
