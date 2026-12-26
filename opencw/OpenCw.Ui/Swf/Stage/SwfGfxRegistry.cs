namespace OpenCommonwealth.Services.Ui.Swf
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Core;

public sealed class SwfGfxRegistry
{
    private readonly Dictionary<string, SwfGfxBridge> _bridges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _menus = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, SwfGfxBridge> Bridges => _bridges;
    public IReadOnlyDictionary<string, string> Menus => _menus;

    public static string MenuKey(string? name) => (name ?? "").Trim().ToLowerInvariant();

    public static string BaseName(string? name)
    {
        var trimmed = (name ?? "").Trim();
        var slash = trimmed.LastIndexOfAny(new[] { '/', '\\' });
        var baseName = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        return baseName.EndsWith(".swf", StringComparison.OrdinalIgnoreCase) ? baseName[..^4] : baseName;
    }

    public void Register(string menuOrMovie, SwfGfxBridge bridge, params string[] aliases)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        Add(menuOrMovie, bridge);
        foreach (var alias in aliases ?? Array.Empty<string>())
            Add(alias, bridge);
    }

    private void Add(string? key, SwfGfxBridge bridge)
    {
        var normalized = MenuKey(BaseName(key));
        if (normalized.Length == 0)
            normalized = MenuKey(key);
        if (normalized.Length == 0)
            return;
        _bridges[normalized] = bridge;
        _menus[normalized] = BaseName(key);
    }

    public bool TryGetBridge(string? menuName, out SwfGfxBridge bridge)
    {
        bridge = null!;
        foreach (var candidate in Candidates(menuName))
        {
            if (_bridges.TryGetValue(MenuKey(candidate), out bridge))
                return true;
        }
        return false;
    }

    public bool TryGet(string? menuName, string? memberPath, out EngineValue value)
    {
        value = EngineValue.None;
        return TryGetBridge(menuName, out var bridge) && bridge.TryGet(memberPath, out value);
    }

    public bool TrySet(string? menuName, string? memberPath, EngineValue value)
    {
        return TryGetBridge(menuName, out var bridge) && bridge.TrySet(memberPath, value);
    }

    public bool TryInvoke(string? menuName, string? memberPath, IReadOnlyList<EngineValue>? arguments, out EngineValue result)
    {
        result = EngineValue.None;
        return TryGetBridge(menuName, out var bridge) && bridge.TryInvoke(memberPath, arguments, out result);
    }

    public bool InvokeFromSwf(string? menuName, string? callName, IReadOnlyList<EngineValue>? arguments, out EngineValue result)
    {
        result = EngineValue.None;
        if (TryGetBridge(menuName, out var bridge) && bridge.InvokeFromSwf(callName, arguments, out result))
            return true;
        foreach (var candidate in _bridges.Values.Distinct())
        {
            if (candidate.InvokeFromSwf(callName, arguments, out result))
                return true;
        }
        return false;
    }

    public bool ApplyTo(string? menuName, SwfBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        if (!TryGetBridge(menuName, out var bridge))
            return false;
        bridge.ToBindings(bindings);
        return true;
    }

    public void Unregister(SwfGfxBridge bridge)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        var keys = _bridges.Where(kv => ReferenceEquals(kv.Value, bridge)).Select(kv => kv.Key).ToList();
        foreach (var key in keys)
        {
            _bridges.Remove(key);
            _menus.Remove(key);
        }
    }

    public void Clear()
    {
        _bridges.Clear();
        _menus.Clear();
    }

    private static IEnumerable<string> Candidates(string? menuName)
    {
        var raw = (menuName ?? "").Trim();
        var baseName = BaseName(raw);
        yield return raw;
        yield return baseName;
        if (raw.Equals("PipboyMenu", StringComparison.OrdinalIgnoreCase))
            yield return PipboyArt.ShellMovie;
        if (baseName.Equals(PipboyArt.ShellMovie, StringComparison.OrdinalIgnoreCase) || baseName.Equals("PipboyMenu", StringComparison.OrdinalIgnoreCase))
            yield return "PipboyMenu";
        if (raw.Equals("HUDMenu", StringComparison.OrdinalIgnoreCase))
            yield return HudArt.Movie;
        if (raw.Equals("MainMenu", StringComparison.OrdinalIgnoreCase))
            yield return MainMenuArt.Movie;
    }
}
}
