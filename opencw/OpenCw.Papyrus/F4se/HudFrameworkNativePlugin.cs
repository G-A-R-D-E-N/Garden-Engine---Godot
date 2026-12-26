using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.F4se;

public sealed record HudFrameworkWidgetState(
    string WidgetPath,
    bool Loaded,
    double X = 0.0,
    double Y = 0.0,
    double Opacity = 1.0,
    double ScaleX = 1.0,
    double ScaleY = 1.0);

/// <summary>
/// Thread-safe widget registry bridging emulated <c>HUDFramework</c> Papyrus calls
/// to Garden Engine's native SWF HUD layer (<c>SwfStageView</c>).
/// </summary>
public static class F4seHudFrameworkBridge
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, HudFrameworkWidgetState> Widgets = new(StringComparer.OrdinalIgnoreCase);

    public static event Action<HudFrameworkWidgetState>? WidgetLoaded;
    public static event Action<string>? WidgetUnloaded;
    public static event Action<string, string>? WidgetMessageSent;
    public static event Action<HudFrameworkWidgetState>? WidgetTransformUpdated;

    public static bool RegisterWidget(string widgetPath, double x = 0.0, double y = 0.0, bool loadNow = false)
    {
        if (string.IsNullOrWhiteSpace(widgetPath))
            return false;

        HudFrameworkWidgetState state;
        lock (Sync)
        {
            state = new HudFrameworkWidgetState(widgetPath.Trim(), loadNow, x, y);
            Widgets[state.WidgetPath] = state;
        }

        if (loadNow)
            SafeRaise(() => WidgetLoaded?.Invoke(state), "WidgetLoaded");
        return true;
    }

    public static bool LoadWidget(string widgetPath)
    {
        if (string.IsNullOrWhiteSpace(widgetPath))
            return false;

        HudFrameworkWidgetState state;
        lock (Sync)
        {
            var key = widgetPath.Trim();
            state = Widgets.TryGetValue(key, out var existing)
                ? existing with { Loaded = true }
                : new HudFrameworkWidgetState(key, true);
            Widgets[key] = state;
        }

        SafeRaise(() => WidgetLoaded?.Invoke(state), "WidgetLoaded");
        return true;
    }

    public static bool UnloadWidget(string widgetPath)
    {
        if (string.IsNullOrWhiteSpace(widgetPath))
            return false;

        string key;
        lock (Sync)
        {
            key = widgetPath.Trim();
            if (!Widgets.TryGetValue(key, out var existing))
                return false;
            Widgets[key] = existing with { Loaded = false };
        }

        SafeRaise(() => WidgetUnloaded?.Invoke(key), "WidgetUnloaded");
        return true;
    }

    public static bool IsWidgetRegistered(string widgetPath)
    {
        if (string.IsNullOrWhiteSpace(widgetPath)) return false;
        lock (Sync) return Widgets.ContainsKey(widgetPath.Trim());
    }

    public static bool IsWidgetLoaded(string widgetPath)
    {
        if (string.IsNullOrWhiteSpace(widgetPath)) return false;
        lock (Sync) return Widgets.TryGetValue(widgetPath.Trim(), out var s) && s.Loaded;
    }

    public static bool SendMessage(string widgetPath, string message)
    {
        if (string.IsNullOrWhiteSpace(widgetPath)) return false;
        var key = widgetPath.Trim();
        lock (Sync)
        {
            if (!Widgets.ContainsKey(key)) return false;
        }
        SafeRaise(() => WidgetMessageSent?.Invoke(key, message ?? string.Empty), "WidgetMessageSent");
        return true;
    }

    public static bool SetTransform(string widgetPath, double? x = null, double? y = null, double? opacity = null, double? scaleX = null, double? scaleY = null)
    {
        if (string.IsNullOrWhiteSpace(widgetPath)) return false;
        HudFrameworkWidgetState updated;
        lock (Sync)
        {
            var key = widgetPath.Trim();
            if (!Widgets.TryGetValue(key, out var existing))
                return false;
            updated = existing with
            {
                X = x ?? existing.X,
                Y = y ?? existing.Y,
                Opacity = opacity is { } op ? Math.Clamp(op, 0.0, 1.0) : existing.Opacity,
                ScaleX = scaleX ?? existing.ScaleX,
                ScaleY = scaleY ?? existing.ScaleY,
            };
            Widgets[key] = updated;
        }

        SafeRaise(() => WidgetTransformUpdated?.Invoke(updated), "WidgetTransformUpdated");
        return true;
    }

    public static IReadOnlyList<HudFrameworkWidgetState> Snapshot()
    {
        lock (Sync) return new List<HudFrameworkWidgetState>(Widgets.Values);
    }

    public static void Reset()
    {
        lock (Sync) Widgets.Clear();
    }

    private static void SafeRaise(Action invoke, string eventName)
    {
        try { invoke(); }
        catch (Exception ex) { Trace.TraceWarning($"[HUDFramework] {eventName} handler failed: {ex.Message}"); }
    }
}

/// <summary>
/// Clean-room Papyrus compatibility shim for <c>HUDFramework</c> so mods like
/// Sim Settlements 2 can register and drive their own SWF widgets natively.
/// </summary>
public sealed class HudFrameworkNativePlugin : IF4seEmulatedPlugin
{
    public const string ScriptName = "HUDFramework";
    public string PluginName => "HUDFramework";
    public int EmulatedVersion => 1;

    public void RegisterPapyrusNatives(RadicleScriptHost host, IEngineServices services)
        => Bind(host, onlyIfScriptLoaded: false);

    public static int Bind(RadicleScriptHost host, bool onlyIfScriptLoaded = false)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (onlyIfScriptLoaded && !host.HasScript(ScriptName))
            return 0;

        var count = 0;
        void TryBind(string fn, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body)
        {
            if (host.TryRegisterNative(new NativeId(ScriptName, fn), body, NativeTargetKind.Static))
                count++;
        }

        TryBind("GetInstance", _ => PapyrusValue.FromObject("HUDFramework:Instance"));
        TryBind("RegisterWidget", args => PapyrusValue.FromBool(
            F4seHudFrameworkBridge.RegisterWidget(
                Str(args, 0),
                Float(args, 1),
                Float(args, 2),
                Bool(args, 3))));
        TryBind("LoadWidget", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.LoadWidget(Str(args, 0))));
        TryBind("UnloadWidget", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.UnloadWidget(Str(args, 0))));
        TryBind("IsWidgetRegistered", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.IsWidgetRegistered(Str(args, 0))));
        TryBind("IsWidgetLoaded", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.IsWidgetLoaded(Str(args, 0))));
        TryBind("SendMessageString", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.SendMessage(Str(args, 0), Str(args, 1))));
        TryBind("SetWidgetPosition", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.SetTransform(Str(args, 0), x: Float(args, 1), y: Float(args, 2))));
        TryBind("SetWidgetOpacity", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.SetTransform(Str(args, 0), opacity: Float(args, 1))));
        TryBind("SetWidgetScale", args => PapyrusValue.FromBool(F4seHudFrameworkBridge.SetTransform(Str(args, 0), scaleX: Float(args, 1), scaleY: Float(args, 2))));

        return count;
    }

    private static string Str(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.String ? args[index].Text ?? string.Empty : string.Empty;

    private static double Float(IReadOnlyList<PapyrusValue> args, int index)
    {
        if (index >= args.Count) return 0.0;
        return args[index].Kind switch
        {
            PapyrusValueKind.Float => args[index].Real,
            PapyrusValueKind.Int => args[index].Integer,
            _ => 0.0,
        };
    }

    private static bool Bool(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.Bool && args[index].Flag;
}
