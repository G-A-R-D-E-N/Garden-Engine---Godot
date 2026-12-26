using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth.Services.Ui.Mods;

/// <summary>
/// Extension point allowing any Garden Engine subsystem (Workshop, Vehicles, F4SE, Multiplayer, etc.)
/// to contribute entries to the unified Mods &amp; Settings menu without modifying Main Menu or Pause Menu.
/// </summary>
public interface IEngineModProvider
{
    void RegisterMods(EngineModRegistry registry);
}

/// <summary>
/// Persistent key-value JSON store for custom engine mod toggles and setting values.
/// Pass <c>null</c> for <paramref name="filePath"/> to operate purely in memory.
/// </summary>
public sealed class EngineModsPrefStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _gate = new();
    private readonly Dictionary<string, bool> _enabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _settings = new(StringComparer.OrdinalIgnoreCase);

    public EngineModsPrefStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        if (FilePath is not null)
            Load();
    }

    public string? FilePath { get; }

    public bool GetEnabled(string entryId, bool defaultValue)
    {
        lock (_gate)
            return _enabled.TryGetValue(entryId, out var value) ? value : defaultValue;
    }

    public void SetEnabled(string entryId, bool value)
    {
        lock (_gate)
            _enabled[entryId] = value;
    }

    public bool TryGetSetting(string entryId, string settingId, out string value)
    {
        var key = MakeKey(entryId, settingId);
        lock (_gate)
            return _settings.TryGetValue(key, out value!);
    }

    public void SetSetting(string entryId, string settingId, string serializedValue)
    {
        var key = MakeKey(entryId, settingId);
        lock (_gate)
            _settings[key] = serializedValue ?? string.Empty;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _enabled.Clear();
            _settings.Clear();
        }
    }

    public void Save()
    {
        if (FilePath is null) return;

        EngineModsPrefDto dto;
        lock (_gate)
        {
            dto = new EngineModsPrefDto
            {
                Enabled = new Dictionary<string, bool>(_enabled, StringComparer.OrdinalIgnoreCase),
                Settings = new Dictionary<string, string>(_settings, StringComparer.OrdinalIgnoreCase),
            };
        }

        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(dto, JsonOptions);
        var tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tempPath);
            throw;
        }
    }

    public void Load()
    {
        if (FilePath is null || !File.Exists(FilePath))
            return;

        try
        {
            var json = File.ReadAllText(FilePath, Encoding.UTF8);
            var dto = JsonSerializer.Deserialize<EngineModsPrefDto>(json, JsonOptions);
            if (dto is null) return;

            lock (_gate)
            {
                _enabled.Clear();
                if (dto.Enabled is not null)
                {
                    foreach (var (k, v) in dto.Enabled)
                        _enabled[k] = v;
                }

                _settings.Clear();
                if (dto.Settings is not null)
                {
                    foreach (var (k, v) in dto.Settings)
                        _settings[k] = v;
                }
            }
        }
        catch (JsonException)
        {
            // Keep defaults if the preferences file is corrupted.
        }
        catch (IOException)
        {
            // Keep defaults if the preferences file cannot be read.
        }
    }

    private static string MakeKey(string entryId, string settingId) => $"{entryId}::{settingId}";

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private sealed class EngineModsPrefDto
    {
        public Dictionary<string, bool>? Enabled { get; set; }
        public Dictionary<string, string>? Settings { get; set; }
    }
}

/// <summary>
/// Thread-safe registry of built-in and plugin-provided Garden Engine mods &amp; features.
/// </summary>
public sealed class EngineModRegistry
{
    private readonly object _gate = new();
    private readonly List<EngineModEntry> _entries = new();
    private readonly Dictionary<string, int> _indexById = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shared process-wide registry where feature modules may register entries at startup.
    /// </summary>
    public static EngineModRegistry Shared { get; } = new();

    public event Action? Changed;

    public IReadOnlyList<EngineModEntry> Entries
    {
        get
        {
            lock (_gate)
                return _entries.ToArray();
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    public void Register(EngineModEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            if (_indexById.TryGetValue(entry.Id, out var existing))
            {
                _entries[existing] = entry;
            }
            else
            {
                _indexById[entry.Id] = _entries.Count;
                _entries.Add(entry);
            }
        }
        Changed?.Invoke();
    }

    public void RegisterProvider(IEngineModProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        provider.RegisterMods(this);
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool removed;
        lock (_gate)
        {
            if (!_indexById.TryGetValue(id, out var idx))
                return false;
            _entries.RemoveAt(idx);
            _indexById.Clear();
            for (var i = 0; i < _entries.Count; i++)
                _indexById[_entries[i].Id] = i;
            removed = true;
        }
        if (removed)
            Changed?.Invoke();
        return removed;
    }

    public EngineModEntry? FindById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            return _indexById.TryGetValue(id, out var idx) ? _entries[idx] : null;
        }
    }

    public IReadOnlyList<EngineModEntry> InCategory(EngineModCategory category)
    {
        lock (_gate)
        {
            if (category == EngineModCategory.All)
                return _entries.ToArray();
            return _entries.Where(e => e.Category == category).ToArray();
        }
    }

    public void CopyExternalEntriesFrom(EngineModRegistry source)
    {
        ArgumentNullException.ThrowIfNull(source);
        foreach (var entry in source.Entries)
        {
            if (FindById(entry.Id) is null)
                Register(entry);
        }
    }

    public void ResetAllToDefaults()
    {
        EngineModEntry[] snapshot;
        lock (_gate)
            snapshot = _entries.ToArray();
        foreach (var entry in snapshot)
            entry.ResetToDefaults();
        Changed?.Invoke();
    }
}
