using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;

namespace OpenCommonwealth.Services.Papyrus.F4se;

public readonly record struct F4seVersionInfo(int Major, int Minor, int Beta, int Release)
{
    /// <summary>Default Next-Gen F4SE version (0.7.2, release 72).</summary>
    public static readonly F4seVersionInfo NextGen = new(0, 7, 2, 72);

    /// <summary>Legacy Old-Gen F4SE version (0.6.23, release 69).</summary>
    public static readonly F4seVersionInfo OldGen = new(0, 6, 23, 69);

    public override string ToString() => $"{Major}.{Minor}.{Beta} (release {Release})";
}

/// <summary>
/// Manages F4SE version emulation, emulated plugin registration, suppressed DLL reporting,
/// and one-shot warning tracking for safe-stubbed unknown-DLL Papyrus natives.
/// </summary>
public sealed class F4seCompatibilityHost
{
    public static readonly IReadOnlySet<string> DefaultSuppressedPlugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Addictol",
        "Buffout4",
        "mcm",
        "f4ee",
    };

    private readonly object _sync = new();
    private readonly Dictionary<string, IF4seEmulatedPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _suppressed = new(DefaultSuppressedPlugins, StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _warnedStubs = new(StringComparer.OrdinalIgnoreCase);

    public F4seCompatibilityHost(F4seVersionInfo? version = null, Action<string>? warningSink = null)
    {
        Version = version ?? F4seVersionInfo.NextGen;
        WarningSink = warningSink;
        RegisterPlugin(new ConsoleUtilNativePlugin());
        RegisterPlugin(new SupF4seNativePlugin());
        RegisterPlugin(new LighthouseNativePlugin());
        RegisterPlugin(new HudFrameworkNativePlugin());
        RegisterPlugin(new PowerGridToolsNativePlugin());
        RegisterPlugin(new WsfwIdentifierNativePlugin());
    }

    public F4seVersionInfo Version { get; set; }

    public Action<string>? WarningSink { get; set; }

    public int StubWarningCount => _warnedStubs.Count;

    public IReadOnlyCollection<string> WarnedStubs => (IReadOnlyCollection<string>)_warnedStubs.Keys;

    public IReadOnlyCollection<IF4seEmulatedPlugin> Plugins
    {
        get
        {
            lock (_sync)
            {
                return new List<IF4seEmulatedPlugin>(_plugins.Values);
            }
        }
    }

    public void RegisterPlugin(IF4seEmulatedPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (string.IsNullOrWhiteSpace(plugin.PluginName))
        {
            throw new ArgumentException("Plugin name must not be empty.", nameof(plugin));
        }

        lock (_sync)
        {
            _plugins[plugin.PluginName] = plugin;
        }
    }

    public bool TryGetPlugin(string pluginName, out IF4seEmulatedPlugin? plugin)
    {
        if (string.IsNullOrWhiteSpace(pluginName))
        {
            plugin = null;
            return false;
        }

        lock (_sync)
        {
            return _plugins.TryGetValue(pluginName, out plugin);
        }
    }

    public bool IsPluginSuppressed(string pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName))
        {
            return false;
        }

        lock (_sync)
        {
            return _suppressed.Contains(pluginName);
        }
    }

    public void SuppressPlugin(string pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName)) return;
        lock (_sync)
        {
            _suppressed.Add(pluginName);
        }
    }

    public bool UnsuppressPlugin(string pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName)) return false;
        lock (_sync)
        {
            return _suppressed.Remove(pluginName);
        }
    }

    /// <summary>
    /// Returns the emulated version for a registered non-suppressed plugin, or <c>-1</c>
    /// for suppressed or unknown plugins (e.g. Addictol, Buffout4, mcm, f4ee).
    /// </summary>
    public int GetPluginVersion(string? pluginName)
    {
        if (string.IsNullOrWhiteSpace(pluginName))
        {
            return -1;
        }

        lock (_sync)
        {
            if (_suppressed.Contains(pluginName))
            {
                return -1;
            }

            return _plugins.TryGetValue(pluginName, out var plugin)
                ? plugin.EmulatedVersion
                : -1;
        }
    }

    /// <summary>
    /// Registers Papyrus natives for all registered non-suppressed emulated plugins.
    /// </summary>
    public void RegisterPluginNatives(RadicleScriptHost host, IEngineServices services)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(services);

        List<IF4seEmulatedPlugin> active;
        lock (_sync)
        {
            active = new List<IF4seEmulatedPlugin>(_plugins.Count);
            foreach (var (name, plugin) in _plugins)
            {
                if (!_suppressed.Contains(name))
                {
                    active.Add(plugin);
                }
            }
        }

        foreach (var plugin in active)
        {
            plugin.RegisterPapyrusNatives(host, services);
        }
    }

    /// <summary>
    /// Records a call to a safe-stubbed unknown-DLL native. Emits a warning only once
    /// per <c>Script.Function</c> key and returns <c>true</c> on that first call.
    /// </summary>
    public bool RecordStubCall(string scriptName, string functionName)
    {
        var key = $"{scriptName}.{functionName}";
        if (!_warnedStubs.TryAdd(key, 0))
        {
            return false;
        }

        WarningSink?.Invoke($"[F4SE] Safe stub invoked for unbound native '{key}'; returning typed default.");
        return true;
    }

    public void ResetWarnings() => _warnedStubs.Clear();
}
