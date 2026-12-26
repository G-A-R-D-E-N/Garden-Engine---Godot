using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.F4se;

/// <summary>
/// Thread-safe bridge connecting the emulated <c>ConsoleUtilF4</c> Papyrus natives
/// to Garden Engine's live in-game developer console.
/// </summary>
public static class F4seConsoleBridge
{
    private static readonly object Sync = new();
    private static Func<string, string>? _commandExecutor;
    private static Action<string>? _messagePrinter;
    private static Func<string?>? _selectedRefGetter;
    private static Action<string?>? _selectedRefSetter;
    private static string _lastMessage = string.Empty;
    private static string? _fallbackSelectedRef;

    public static void Attach(
        Func<string, string>? commandExecutor,
        Action<string>? messagePrinter = null,
        Func<string?>? selectedReferenceGetter = null,
        Action<string?>? selectedReferenceSetter = null)
    {
        lock (Sync)
        {
            _commandExecutor = commandExecutor;
            _messagePrinter = messagePrinter;
            _selectedRefGetter = selectedReferenceGetter;
            _selectedRefSetter = selectedReferenceSetter;
        }
    }

    public static void Reset()
    {
        lock (Sync)
        {
            _commandExecutor = null;
            _messagePrinter = null;
            _selectedRefGetter = null;
            _selectedRefSetter = null;
            _lastMessage = string.Empty;
            _fallbackSelectedRef = null;
        }
    }

    public static string ExecuteCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return string.Empty;

        Func<string, string>? exec;
        lock (Sync)
            exec = _commandExecutor;

        if (exec is null)
            return string.Empty;

        try
        {
            var output = exec(command) ?? string.Empty;
            lock (Sync)
                _lastMessage = output;
            return output;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ConsoleUtil] ExecuteCommand('{command}') failed: {ex.Message}");
            return string.Empty;
        }
    }

    public static void PrintMessage(string message)
    {
        var text = message ?? string.Empty;
        Action<string>? printer;
        lock (Sync)
        {
            _lastMessage = text;
            printer = _messagePrinter;
        }

        if (printer is null)
            return;

        try
        {
            printer(text);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ConsoleUtil] PrintMessage failed: {ex.Message}");
        }
    }

    public static string ReadMessage()
    {
        lock (Sync)
            return _lastMessage;
    }

    public static string? GetSelectedReference()
    {
        Func<string?>? getter;
        lock (Sync)
            getter = _selectedRefGetter;

        if (getter is not null)
        {
            try
            {
                return getter();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[ConsoleUtil] GetSelectedReference failed: {ex.Message}");
            }
        }

        lock (Sync)
            return _fallbackSelectedRef;
    }

    public static void SetSelectedReference(string? referenceKey)
    {
        Action<string?>? setter;
        lock (Sync)
        {
            _fallbackSelectedRef = string.IsNullOrWhiteSpace(referenceKey) ? null : referenceKey;
            setter = _selectedRefSetter;
        }

        if (setter is null)
            return;

        try
        {
            setter(string.IsNullOrWhiteSpace(referenceKey) ? null : referenceKey);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"[ConsoleUtil] SetSelectedReference failed: {ex.Message}");
        }
    }
}

/// <summary>
/// Emulates the <c>ConsoleUtilF4</c> F4SE plugin natively in Papyrus.
/// </summary>
public sealed class ConsoleUtilNativePlugin : IF4seEmulatedPlugin
{
    public const string ScriptName = "ConsoleUtil";
    public string PluginName => "ConsoleUtilF4";
    public int EmulatedVersion => 4;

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

        TryBind("GetVersion", _ => PapyrusValue.FromInt(4));
        TryBind("ExecuteCommand", args =>
        {
            F4seConsoleBridge.ExecuteCommand(F4seArgHelpers.Str(args, 0));
            return PapyrusValue.None;
        });
        TryBind("PrintMessage", args =>
        {
            F4seConsoleBridge.PrintMessage(F4seArgHelpers.Str(args, 0));
            return PapyrusValue.None;
        });
        TryBind("ReadMessage", _ => PapyrusValue.FromString(F4seConsoleBridge.ReadMessage()));
        TryBind("GetSelectedReference", _ =>
        {
            var selected = F4seConsoleBridge.GetSelectedReference();
            return string.IsNullOrWhiteSpace(selected)
                ? PapyrusValue.None
                : PapyrusValue.FromObject(selected);
        });
        TryBind("SetSelectedReference", args =>
        {
            var key = F4seArgHelpers.ObjectOrString(args, 0);
            F4seConsoleBridge.SetSelectedReference(key);
            return PapyrusValue.None;
        });

        return count;
    }
}

/// <summary>
/// Emulates core string, math, utility, and sandboxed file natives from <c>SUP_F4SE</c>.
/// </summary>
public sealed class SupF4seNativePlugin : IF4seEmulatedPlugin
{
    public const string ScriptName = "SUP_F4SE";
    public string PluginName => "SUP_F4SE";
    public int EmulatedVersion => 1000;

    /// <summary>Optional sandbox root directory for safe file I/O natives.</summary>
    public static string? FileSandboxRoot { get; set; }

    public void RegisterPapyrusNatives(RadicleScriptHost host, IEngineServices services)
        => Bind(host, services, onlyIfScriptLoaded: false);

    public static int Bind(RadicleScriptHost host, IEngineServices? services = null, bool onlyIfScriptLoaded = false)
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

        TryBind("GetSUPF4SEVersion", _ => PapyrusValue.FromFloat(10.0));
        TryBind("GetF4SEVersion", _ => PapyrusValue.FromInt(F4seCoreNativeAdapters.CurrentHost.Version.Release));
        TryBind("GetTimeStamp", _ => PapyrusValue.FromString(DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        TryBind("IsGamePaused", _ =>
        {
            if (services is null) return PapyrusValue.FromBool(false);
            try { return PapyrusValue.FromBool(services.UiMenus.IsMenuOpen("PauseMenu")); }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[SUP_F4SE] IsGamePaused failed: {ex.Message}");
                return PapyrusValue.FromBool(false);
            }
        });

        // String utilities
        TryBind("StringFind", args =>
        {
            var haystack = F4seArgHelpers.Str(args, 0);
            var needle = F4seArgHelpers.Str(args, 1);
            var startIndex = Math.Max(0, F4seArgHelpers.Int(args, 2));
            if (startIndex >= haystack.Length || needle.Length == 0)
                return PapyrusValue.FromInt(-1);
            return PapyrusValue.FromInt(haystack.IndexOf(needle, startIndex, StringComparison.OrdinalIgnoreCase));
        });
        TryBind("StringFindSubString", args =>
        {
            var haystack = F4seArgHelpers.Str(args, 0);
            var needle = F4seArgHelpers.Str(args, 1);
            return PapyrusValue.FromInt(haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase));
        });
        TryBind("StringReplace", args =>
        {
            var text = F4seArgHelpers.Str(args, 0);
            var oldVal = F4seArgHelpers.Str(args, 1);
            var newVal = F4seArgHelpers.Str(args, 2);
            if (string.IsNullOrEmpty(oldVal)) return PapyrusValue.FromString(text);
            return PapyrusValue.FromString(text.Replace(oldVal, newVal, StringComparison.OrdinalIgnoreCase));
        });
        TryBind("StringToLower", args => PapyrusValue.FromString(F4seArgHelpers.Str(args, 0).ToLowerInvariant()));
        TryBind("StringToUpper", args => PapyrusValue.FromString(F4seArgHelpers.Str(args, 0).ToUpperInvariant()));
        TryBind("StringTrim", args => PapyrusValue.FromString(F4seArgHelpers.Str(args, 0).Trim()));
        TryBind("StringGetLength", args => PapyrusValue.FromInt(F4seArgHelpers.Str(args, 0).Length));
        TryBind("StringSubstring", args =>
        {
            var text = F4seArgHelpers.Str(args, 0);
            var start = Math.Clamp(F4seArgHelpers.Int(args, 1), 0, text.Length);
            var length = args.Count > 2 ? F4seArgHelpers.Int(args, 2) : text.Length - start;
            if (length <= 0 || start >= text.Length) return PapyrusValue.FromString(string.Empty);
            length = Math.Min(length, text.Length - start);
            return PapyrusValue.FromString(text.Substring(start, length));
        });

        // Math utilities
        TryBind("MathClamp", args =>
        {
            var val = F4seArgHelpers.Float(args, 0);
            var min = F4seArgHelpers.Float(args, 1);
            var max = F4seArgHelpers.Float(args, 2);
            return PapyrusValue.FromFloat(Math.Clamp(val, Math.Min(min, max), Math.Max(min, max)));
        });
        TryBind("MathLerp", args =>
        {
            var a = F4seArgHelpers.Float(args, 0);
            var b = F4seArgHelpers.Float(args, 1);
            var t = F4seArgHelpers.Float(args, 2);
            return PapyrusValue.FromFloat(a + (b - a) * t);
        });
        TryBind("MathRound", args => PapyrusValue.FromInt((int)Math.Round(F4seArgHelpers.Float(args, 0))));
        TryBind("MathFloor", args => PapyrusValue.FromInt((int)Math.Floor(F4seArgHelpers.Float(args, 0))));
        TryBind("MathCeil", args => PapyrusValue.FromInt((int)Math.Ceiling(F4seArgHelpers.Float(args, 0))));
        TryBind("GetDistanceBetweenPoints", args =>
        {
            var dx = F4seArgHelpers.Float(args, 0) - F4seArgHelpers.Float(args, 3);
            var dy = F4seArgHelpers.Float(args, 1) - F4seArgHelpers.Float(args, 4);
            var dz = F4seArgHelpers.Float(args, 2) - F4seArgHelpers.Float(args, 5);
            return PapyrusValue.FromFloat(Math.Sqrt(dx * dx + dy * dy + dz * dz));
        });

        // Sandboxed file utilities
        TryBind("FileExists", args =>
        {
            var resolved = ResolveSandboxedPath(F4seArgHelpers.Str(args, 0));
            return PapyrusValue.FromBool(resolved is not null && File.Exists(resolved));
        });
        TryBind("ReadStringFromFile", args =>
        {
            var resolved = ResolveSandboxedPath(F4seArgHelpers.Str(args, 0));
            if (resolved is null || !File.Exists(resolved))
                return PapyrusValue.FromString(string.Empty);
            try
            {
                return PapyrusValue.FromString(File.ReadAllText(resolved));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"[SUP_F4SE] ReadStringFromFile('{resolved}') failed: {ex.Message}");
                return PapyrusValue.FromString(string.Empty);
            }
        });
        TryBind("WriteStringToFile", args =>
        {
            var resolved = ResolveSandboxedPath(F4seArgHelpers.Str(args, 0));
            if (resolved is null)
                return PapyrusValue.FromBool(false);
            var content = F4seArgHelpers.Str(args, 1);
            var appendMode = args.Count > 2 && args[2].Kind == PapyrusValueKind.Bool
                ? (F4seArgHelpers.Bool(args, 2) ? 1 : 0)
                : F4seArgHelpers.Int(args, 2);
            try
            {
                var dir = Path.GetDirectoryName(resolved);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                if (appendMode == 2)
                {
                    var prefix = File.Exists(resolved) && new FileInfo(resolved).Length > 0 ? Environment.NewLine : string.Empty;
                    File.AppendAllText(resolved, prefix + content);
                }
                else if (appendMode != 0)
                {
                    File.AppendAllText(resolved, content);
                }
                else
                {
                    File.WriteAllText(resolved, content);
                }
                return PapyrusValue.FromBool(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"[SUP_F4SE] WriteStringToFile('{resolved}') failed: {ex.Message}");
                return PapyrusValue.FromBool(false);
            }
        });

        return count;
    }

    internal static string? ResolveSandboxedPath(string relativePath)
    {
        var root = FileSandboxRoot;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relativePath))
            return null;
        if (relativePath.IndexOf('\0') >= 0 || Path.IsPathRooted(relativePath) || Path.IsPathFullyQualified(relativePath))
            return null;

        var normalized = relativePath.Replace('\\', '/');
        foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
                return null;
        }

        var fullRoot = Path.GetFullPath(root);
        var candidate = Path.GetFullPath(Path.Combine(fullRoot, normalized));
        var rel = Path.GetRelativePath(fullRoot, candidate);
        if (string.IsNullOrEmpty(rel) || rel == "." || rel == ".."
            || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || rel.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(rel))
            return null;

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullRootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(fullRootWithSep, comparison))
            return null;
        return candidate;
    }
}

/// <summary>
/// Emulates core utility natives from <c>Lighthouse Papyrus Extender</c>.
/// </summary>
public sealed class LighthouseNativePlugin : IF4seEmulatedPlugin
{
    public const string ScriptName = "Lighthouse";
    public string PluginName => "Lighthouse";
    public int EmulatedVersion => 200;

    public static Func<string, bool>? PluginLoadedQuery { get; set; }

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

        TryBind("GetVersion", _ => PapyrusValue.FromInt(200));
        TryBind("StringContains", args =>
        {
            var text = F4seArgHelpers.Str(args, 0);
            var sub = F4seArgHelpers.Str(args, 1);
            return PapyrusValue.FromBool(!string.IsNullOrEmpty(sub) && text.Contains(sub, StringComparison.OrdinalIgnoreCase));
        });
        TryBind("StringReplace", args =>
        {
            var text = F4seArgHelpers.Str(args, 0);
            var oldVal = F4seArgHelpers.Str(args, 1);
            var newVal = F4seArgHelpers.Str(args, 2);
            if (string.IsNullOrEmpty(oldVal)) return PapyrusValue.FromString(text);
            return PapyrusValue.FromString(text.Replace(oldVal, newVal, StringComparison.OrdinalIgnoreCase));
        });
        TryBind("StringStartsWith", args =>
            PapyrusValue.FromBool(F4seArgHelpers.Str(args, 0).StartsWith(F4seArgHelpers.Str(args, 1), StringComparison.OrdinalIgnoreCase)));
        TryBind("StringEndsWith", args =>
            PapyrusValue.FromBool(F4seArgHelpers.Str(args, 0).EndsWith(F4seArgHelpers.Str(args, 1), StringComparison.OrdinalIgnoreCase)));
        TryBind("GetFormIdHex", args =>
            PapyrusValue.FromString(unchecked((uint)F4seArgHelpers.Int(args, 0)).ToString("X8", CultureInfo.InvariantCulture)));
        TryBind("IsPluginInstalled", args =>
        {
            var plugin = F4seArgHelpers.Str(args, 0);
            if (string.IsNullOrWhiteSpace(plugin)) return PapyrusValue.FromBool(false);
            var query = PluginLoadedQuery;
            return PapyrusValue.FromBool(query is not null && query(plugin));
        });

        return count;
    }
}

internal static class F4seArgHelpers
{
    internal static string Str(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.String
            ? args[index].Text ?? string.Empty
            : string.Empty;

    internal static int Int(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.Int
            ? unchecked((int)args[index].Integer)
            : 0;

    internal static double Float(IReadOnlyList<PapyrusValue> args, int index)
    {
        if (index >= args.Count) return 0.0;
        return args[index].Kind switch
        {
            PapyrusValueKind.Float => args[index].Real,
            PapyrusValueKind.Int => args[index].Integer,
            _ => 0.0,
        };
    }

    internal static bool Bool(IReadOnlyList<PapyrusValue> args, int index) =>
        index < args.Count && args[index].Kind == PapyrusValueKind.Bool && args[index].Flag;

    internal static string? ObjectOrString(IReadOnlyList<PapyrusValue> args, int index)
    {
        if (index >= args.Count) return null;
        return args[index].Kind switch
        {
            PapyrusValueKind.Object => args[index].Reference?.ToString(),
            PapyrusValueKind.String => args[index].Text,
            _ => null,
        };
    }
}
