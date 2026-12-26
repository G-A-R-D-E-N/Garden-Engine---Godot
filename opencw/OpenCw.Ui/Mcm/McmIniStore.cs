using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using OpenCommonwealth.Services.Papyrus.Natives.Mcm;

namespace OpenCommonwealth.Services.Ui.Mcm;

/// <summary>
/// Layered MCM INI and keybind store.
/// Reads defaults from <c>MCM/Config/&lt;Mod&gt;/settings.ini</c>, layers user overrides from
/// <c>&lt;userRoot&gt;/MCM/Settings/&lt;Mod&gt;.ini</c>, persists keybinds in
/// <c>&lt;userRoot&gt;/MCM/Settings/Keybinds.json</c> with atomic UTF-8 (no BOM) writes,
/// and implements <see cref="IMcmNativeBackend"/> so Papyrus <c>MCM.*</c> calls route directly here.
/// </summary>
public sealed class McmIniStore : IMcmNativeBackend
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonWriteOptions = new() { WriteIndented = true };
    private static readonly JsonDocumentOptions JsonReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly object StaticSync = new();
    private static McmIniStore? _current;

    private readonly object _sync = new();
    private readonly string _userRoot;
    private readonly string? _defaultConfigRoot;
    private readonly IReadOnlyList<string> _defaultConfigRoots;

    // modName -> (section -> (key -> value))
    private readonly Dictionary<string, IniDocument> _defaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IniDocument> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Mod, string Id), McmKeybindBinding> _keybinds = new(KeybindKeyComparer.Instance);
    private bool _keybindsLoaded;

    public McmIniStore(string userRoot, string? defaultConfigRoot = null, IReadOnlyList<string>? defaultConfigRoots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userRoot);
        _userRoot = userRoot;
        _defaultConfigRoot = string.IsNullOrWhiteSpace(defaultConfigRoot) ? null : defaultConfigRoot;
        var roots = new List<string>();
        if (defaultConfigRoots is not null)
        {
            foreach (var root in defaultConfigRoots)
            {
                if (!string.IsNullOrWhiteSpace(root) && !roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                    roots.Add(root);
            }
        }
        if (_defaultConfigRoot is not null && !roots.Contains(_defaultConfigRoot, StringComparer.OrdinalIgnoreCase))
            roots.Insert(0, _defaultConfigRoot);
        _defaultConfigRoots = roots;
    }

    /// <summary>
    /// Thread-safe active runtime <see cref="McmIniStore"/> instance.
    /// Assigning a non-null store also binds <see cref="McmPapyrusNatives.CurrentBackend"/> to it.
    /// </summary>
    public static McmIniStore? Current
    {
        get { lock (StaticSync) return _current; }
        set
        {
            lock (StaticSync)
            {
                _current = value;
                if (value is not null)
                {
                    McmPapyrusNatives.CurrentBackend = value;
                }
            }
        }
    }

    public string UserRoot => _userRoot;
    public string? DefaultConfigRoot => _defaultConfigRoot;
    public IReadOnlyList<string> DefaultConfigRoots => _defaultConfigRoots;
    public string UserSettingsDirectory => Path.Combine(_userRoot, "MCM", "Settings");
    public string KeybindsFilePath => Path.Combine(UserSettingsDirectory, "Keybinds.json");

    public event McmSettingChangedHandler? SettingChanged;
    public event Action? MenuRefreshRequested;

    public bool GetBool(string modName, string settingId) => ParseBool(GetRawValue(modName, settingId));

    public int GetInt(string modName, string settingId)
    {
        var raw = GetRawValue(modName, settingId);
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return (int)Math.Truncate(d);
        return 0;
    }

    public float GetFloat(string modName, string settingId)
    {
        var raw = GetRawValue(modName, settingId);
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0f;
    }

    public string GetString(string modName, string settingId) => GetRawValue(modName, settingId) ?? string.Empty;

    public void SetBool(string modName, string settingId, bool value, bool raiseEvent = true) =>
        SetRawValue(modName, settingId, value ? "1" : "0", raiseEvent);

    public void SetInt(string modName, string settingId, int value, bool raiseEvent = true) =>
        SetRawValue(modName, settingId, value.ToString(CultureInfo.InvariantCulture), raiseEvent);

    public void SetFloat(string modName, string settingId, float value, bool raiseEvent = true) =>
        SetRawValue(modName, settingId, value.ToString("R", CultureInfo.InvariantCulture), raiseEvent);

    public void SetString(string modName, string settingId, string value, bool raiseEvent = true) =>
        SetRawValue(modName, settingId, value ?? string.Empty, raiseEvent);

    public void ResetSetting(string modName, string settingId)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(settingId)) return;
        string effectiveValue;
        lock (_sync)
        {
            var (section, key) = ParseSettingId(settingId);
            var overrides = GetOrLoadOverridesLocked(modName);
            var removed = overrides.Remove(section, key);
            if (removed)
            {
                SaveOverridesLocked(modName, overrides);
            }
            var defaults = GetOrLoadDefaultsLocked(modName);
            effectiveValue = defaults.TryGet(section, key, out var def) ? def : string.Empty;
        }
        SettingChanged?.Invoke(modName, settingId, effectiveValue);
    }

    public void ResetMod(string modName)
    {
        if (string.IsNullOrWhiteSpace(modName)) return;
        var notifications = new List<(string SettingId, string EffectiveValue)>();
        lock (_sync)
        {
            var overrides = GetOrLoadOverridesLocked(modName);
            var defaults = GetOrLoadDefaultsLocked(modName);
            foreach (var (section, key, _) in overrides.EnumerateEntries())
            {
                var settingId = FormatSettingId(section, key);
                var effective = defaults.TryGet(section, key, out var def) ? def : string.Empty;
                notifications.Add((settingId, effective));
            }
            overrides.Clear();
            var overridePath = GetUserIniPath(modName);
            if (File.Exists(overridePath))
            {
                File.Delete(overridePath);
            }
        }
        foreach (var (settingId, effectiveValue) in notifications)
        {
            SettingChanged?.Invoke(modName, settingId, effectiveValue);
        }
    }

    public int GetKeybind(string modName, string keybindId) =>
        GetKeybindBinding(modName, keybindId).KeyCode;

    public void SetKeybind(string modName, string keybindId, int keyCode) =>
        SetKeybindBinding(modName, keybindId, keyCode > 0 ? new McmKeybindBinding(keyCode, McmKeyModifiers.None) : McmKeybindBinding.Empty);

    public McmKeybindBinding GetKeybindBinding(string modName, string keybindId)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(keybindId)) return McmKeybindBinding.Empty;
        lock (_sync)
        {
            EnsureKeybindsLoadedLocked();
            return _keybinds.TryGetValue((modName, keybindId), out var binding) ? binding : McmKeybindBinding.Empty;
        }
    }

    public void SetKeybindBinding(string modName, string keybindId, McmKeybindBinding binding)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(keybindId)) return;
        lock (_sync)
        {
            EnsureKeybindsLoadedLocked();
            if (!binding.IsBound)
            {
                _keybinds.Remove((modName, keybindId));
            }
            else
            {
                _keybinds[(modName, keybindId)] = new McmKeybindBinding(
                    binding.KeyCode,
                    binding.Modifiers & (McmKeyModifiers.Shift | McmKeyModifiers.Ctrl | McmKeyModifiers.Alt));
            }
            SaveKeybindsLocked();
        }
    }

    public void RefreshMenu() => MenuRefreshRequested?.Invoke();

    public void Reload()
    {
        lock (_sync)
        {
            _defaults.Clear();
            _overrides.Clear();
            _keybinds.Clear();
            _keybindsLoaded = false;
        }
    }

    // IMcmNativeBackend explicit/direct delegation
    public bool GetModSettingBool(string modName, string settingId) => GetBool(modName, settingId);
    public int GetModSettingInt(string modName, string settingId) => GetInt(modName, settingId);
    public float GetModSettingFloat(string modName, string settingId) => GetFloat(modName, settingId);
    public string GetModSettingString(string modName, string settingId) => GetString(modName, settingId);
    public void SetModSettingBool(string modName, string settingId, bool value, bool raiseEvent = true) => SetBool(modName, settingId, value, raiseEvent);
    public void SetModSettingInt(string modName, string settingId, int value, bool raiseEvent = true) => SetInt(modName, settingId, value, raiseEvent);
    public void SetModSettingFloat(string modName, string settingId, float value, bool raiseEvent = true) => SetFloat(modName, settingId, value, raiseEvent);
    public void SetModSettingString(string modName, string settingId, string value, bool raiseEvent = true) => SetString(modName, settingId, value, raiseEvent);

    public string GetUserIniPath(string modName) => Path.Combine(UserSettingsDirectory, $"{SanitizeFileName(modName)}.ini");

    public string? GetDefaultIniPath(string modName)
    {
        if (_defaultConfigRoots.Count == 0) return null;
        var safe = SanitizeFileName(modName);
        string? firstCandidate = null;
        foreach (var root in _defaultConfigRoots)
        {
            var nested = Path.Combine(root, "MCM", "Config", safe, "settings.ini");
            firstCandidate ??= nested;
            if (File.Exists(nested)) return nested;
            var direct = Path.Combine(root, safe, "settings.ini");
            if (File.Exists(direct)) return direct;
        }
        return firstCandidate;
    }

    private string? GetRawValue(string modName, string settingId)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(settingId)) return null;
        lock (_sync)
        {
            var (section, key) = ParseSettingId(settingId);
            var overrides = GetOrLoadOverridesLocked(modName);
            if (overrides.TryGet(section, key, out var userVal)) return userVal;
            var defaults = GetOrLoadDefaultsLocked(modName);
            if (defaults.TryGet(section, key, out var defVal)) return defVal;
            return null;
        }
    }

    private void SetRawValue(string modName, string settingId, string value, bool raiseEvent)
    {
        if (string.IsNullOrWhiteSpace(modName) || string.IsNullOrWhiteSpace(settingId)) return;
        lock (_sync)
        {
            var (section, key) = ParseSettingId(settingId);
            var overrides = GetOrLoadOverridesLocked(modName);
            overrides.Set(section, key, value);
            SaveOverridesLocked(modName, overrides);
        }
        if (raiseEvent)
        {
            SettingChanged?.Invoke(modName, settingId, value);
        }
    }

    private IniDocument GetOrLoadDefaultsLocked(string modName)
    {
        if (_defaults.TryGetValue(modName, out var doc)) return doc;
        var path = GetDefaultIniPath(modName);
        doc = path is not null && File.Exists(path) ? IniDocument.Load(path) : new IniDocument();
        _defaults[modName] = doc;
        return doc;
    }

    private IniDocument GetOrLoadOverridesLocked(string modName)
    {
        if (_overrides.TryGetValue(modName, out var doc)) return doc;
        var path = GetUserIniPath(modName);
        doc = File.Exists(path) ? IniDocument.Load(path) : new IniDocument();
        _overrides[modName] = doc;
        return doc;
    }

    private void SaveOverridesLocked(string modName, IniDocument doc)
    {
        var path = GetUserIniPath(modName);
        if (doc.IsEmpty)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        AtomicWriteUtf8NoBom(path, doc.Serialize());
    }

    private void EnsureKeybindsLoadedLocked()
    {
        if (_keybindsLoaded) return;
        if (!File.Exists(KeybindsFilePath))
        {
            _keybindsLoaded = true;
            return;
        }

        var json = File.ReadAllText(KeybindsFilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(json))
        {
            _keybindsLoaded = true;
            return;
        }

        var loaded = new Dictionary<(string Mod, string Id), McmKeybindBinding>(KeybindKeyComparer.Instance);
        using var doc = JsonDocument.Parse(json, JsonReadOptions);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            _keybinds.Clear();
            _keybindsLoaded = true;
            return;
        }

        if (doc.RootElement.TryGetProperty("keybinds", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in arr.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var mod = entry.TryGetProperty("modName", out var m) ? m.GetString() : null;
                var id = entry.TryGetProperty("id", out var i) ? i.GetString() : null;
                var code = 0;
                if (entry.TryGetProperty("keycode", out var k) && k.TryGetInt32(out var kc))
                    code = kc;
                else if (entry.TryGetProperty("key", out var legacyK) && legacyK.TryGetInt32(out var lkc))
                    code = lkc;
                var mods = McmKeyModifiers.None;
                if (entry.TryGetProperty("modifiers", out var modsElem) && modsElem.TryGetInt32(out var modsInt))
                    mods = (McmKeyModifiers)(modsInt & (int)(McmKeyModifiers.Shift | McmKeyModifiers.Ctrl | McmKeyModifiers.Alt));
                if (!string.IsNullOrWhiteSpace(mod) && !string.IsNullOrWhiteSpace(id) && code > 0)
                {
                    loaded[(mod, id)] = new McmKeybindBinding(code, mods);
                }
            }
        }

        _keybinds.Clear();
        foreach (var kv in loaded)
        {
            _keybinds[kv.Key] = kv.Value;
        }
        _keybindsLoaded = true;
    }

    private void SaveKeybindsLocked()
    {
        var entries = _keybinds
            .OrderBy(kv => kv.Key.Mod, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => kv.Key.Id, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new { keycode = kv.Value.KeyCode, modifiers = (int)kv.Value.Modifiers, modName = kv.Key.Mod, id = kv.Key.Id })
            .ToArray();

        var payload = JsonSerializer.Serialize(new { keybinds = entries }, JsonWriteOptions);
        AtomicWriteUtf8NoBom(KeybindsFilePath, payload);
    }

    private static void AtomicWriteUtf8NoBom(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>
    /// Parses a Fallout 4 MCM setting id (<c>Key:Section</c> or bare <c>Key</c> in <c>[Main]</c>).
    /// </summary>
    public static (string Section, string Key) ParseSettingId(string settingId)
    {
        var colon = settingId.IndexOf(':');
        if (colon > 0 && colon < settingId.Length - 1)
        {
            var key = settingId[..colon].Trim();
            var section = settingId[(colon + 1)..].Trim();
            return (section.Length > 0 ? section : "Main", key);
        }
        return ("Main", settingId.Trim());
    }

    private static string FormatSettingId(string section, string key) =>
        string.Equals(section, "Main", StringComparison.OrdinalIgnoreCase) ? key : $"{key}:{section}";

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }
        return sb.ToString();
    }

    private static bool ParseBool(string? raw)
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
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i != 0;
    }

    private sealed class KeybindKeyComparer : IEqualityComparer<(string Mod, string Id)>
    {
        public static readonly KeybindKeyComparer Instance = new();

        public bool Equals((string Mod, string Id) x, (string Mod, string Id) y) =>
            string.Equals(x.Mod, y.Mod, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Id, y.Id, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Mod, string Id) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Mod ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Id ?? string.Empty));
    }

    private sealed class IniDocument
    {
        private readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);

        public bool IsEmpty => _sections.Count == 0 || _sections.Values.All(s => s.Count == 0);

        public bool TryGet(string section, string key, out string value)
        {
            if (_sections.TryGetValue(section, out var entries) && entries.TryGetValue(key, out value!))
            {
                return true;
            }
            value = string.Empty;
            return false;
        }

        public void Set(string section, string key, string value)
        {
            if (!_sections.TryGetValue(section, out var entries))
            {
                entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _sections[section] = entries;
            }
            entries[key] = value;
        }

        public bool Remove(string section, string key)
        {
            if (!_sections.TryGetValue(section, out var entries)) return false;
            var removed = entries.Remove(key);
            if (entries.Count == 0) _sections.Remove(section);
            return removed;
        }

        public void Clear() => _sections.Clear();

        public IEnumerable<(string Section, string Key, string Value)> EnumerateEntries()
        {
            foreach (var (section, entries) in _sections)
            {
                foreach (var (key, value) in entries)
                {
                    yield return (section, key, value);
                }
            }
        }

        public string Serialize()
        {
            var sb = new StringBuilder();
            var first = true;
            foreach (var section in _sections.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                var entries = _sections[section];
                if (entries.Count == 0) continue;
                if (!first) sb.Append('\n');
                first = false;
                sb.Append('[').Append(section).Append("]\n");
                foreach (var key in entries.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append(key).Append('=').Append(entries[key]).Append('\n');
                }
            }
            return sb.ToString();
        }

        public static IniDocument Load(string path)
        {
            var doc = new IniDocument();
            var currentSection = "Main";
            foreach (var rawLine in File.ReadLines(path, Encoding.UTF8))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[^1] == ']' && line.Length > 2)
                {
                    currentSection = line[1..^1].Trim();
                    continue;
                }
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();
                if (key.Length > 0)
                {
                    doc.Set(currentSection, key, val);
                }
            }
            return doc;
        }
    }
}
