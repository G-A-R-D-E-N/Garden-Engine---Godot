using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.Ui.Mcm;

/// <summary>
/// Restrained Fallout / Garden Engine accent tags for organizing mods in the MCM.
/// </summary>
public enum McmColorTag
{
    None = 0,
    Brass,
    Sage,
    Slate,
    Rust,
    Plum,
}

/// <summary>
/// Persists user-facing MCM organization preferences (color tags, pins, category overrides,
/// collapsed folders, and folder-grouping mode) to <c>&lt;userRoot&gt;/MCM/Settings/McmUiPrefs.json</c>.
/// Pass <c>null</c> for <paramref name="userRoot"/> to operate purely in memory.
/// </summary>
public sealed class McmUiPrefsStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public McmUiPrefsStore(string? userRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(userRoot))
        {
            SettingsPath = Path.Combine(userRoot, "MCM", "Settings", "McmUiPrefs.json");
            Load();
        }
    }

    public string? SettingsPath { get; }

    public Dictionary<string, McmColorTag> ModColors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> PinnedMods { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> CategoryOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> CollapsedFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool GroupByFolders { get; private set; } = true;

    public McmColorTag GetColor(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return McmColorTag.None;
        return ModColors.TryGetValue(modId, out var color) ? color : McmColorTag.None;
    }

    public void SetColor(string modId, McmColorTag color)
    {
        if (string.IsNullOrWhiteSpace(modId)) return;
        if (color == McmColorTag.None || !Enum.IsDefined(color))
        {
            ModColors.Remove(modId);
        }
        else
        {
            ModColors[modId] = color;
        }
    }

    public bool IsPinned(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return false;
        return PinnedMods.Contains(modId);
    }

    public bool TogglePin(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return false;
        if (PinnedMods.Remove(modId))
        {
            return false;
        }
        PinnedMods.Add(modId);
        return true;
    }

    public string? GetCategoryOverride(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return null;
        return CategoryOverrides.TryGetValue(modId, out var categoryId) ? categoryId : null;
    }

    public void SetCategoryOverride(string modId, string? categoryId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return;
        if (string.IsNullOrWhiteSpace(categoryId))
        {
            CategoryOverrides.Remove(modId);
        }
        else
        {
            CategoryOverrides[modId] = categoryId.Trim();
        }
    }

    public bool IsFolderCollapsed(string folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId)) return false;
        return CollapsedFolders.Contains(folderId);
    }

    public void SetFolderCollapsed(string folderId, bool collapsed)
    {
        if (string.IsNullOrWhiteSpace(folderId)) return;
        if (collapsed)
        {
            CollapsedFolders.Add(folderId);
        }
        else
        {
            CollapsedFolders.Remove(folderId);
        }
    }

    public bool ToggleFolderCollapsed(string folderId)
    {
        if (string.IsNullOrWhiteSpace(folderId)) return false;
        if (CollapsedFolders.Remove(folderId))
        {
            return false;
        }
        CollapsedFolders.Add(folderId);
        return true;
    }

    public void SetGroupByFolders(bool enabled)
    {
        GroupByFolders = enabled;
    }

    public void Save()
    {
        if (string.IsNullOrEmpty(SettingsPath)) return;

        var dir = Path.GetDirectoryName(SettingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var dto = new McmUiPrefsDto
        {
            GroupByFolders = GroupByFolders,
            ModColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            PinnedMods = new List<string>(PinnedMods),
            CategoryOverrides = new Dictionary<string, string>(CategoryOverrides, StringComparer.OrdinalIgnoreCase),
            CollapsedFolders = new List<string>(CollapsedFolders),
        };

        foreach (var (modId, color) in ModColors)
        {
            if (color != McmColorTag.None && Enum.IsDefined(color))
            {
                dto.ModColors[modId] = color.ToString();
            }
        }

        var json = JsonSerializer.Serialize(dto, JsonOptions);
        var tempPath = $"{SettingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, SettingsPath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tempPath);
            throw;
        }
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(SettingsPath) || !File.Exists(SettingsPath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
            var dto = JsonSerializer.Deserialize<McmUiPrefsDto>(json, JsonOptions);
            if (dto is null) return;

            GroupByFolders = dto.GroupByFolders;

            if (dto.ModColors is not null)
            {
                foreach (var (modId, colorName) in dto.ModColors)
                {
                    if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(colorName)) continue;
                    if (Enum.TryParse<McmColorTag>(colorName, ignoreCase: true, out var color) &&
                        color != McmColorTag.None &&
                        Enum.IsDefined(color))
                    {
                        ModColors[modId] = color;
                    }
                }
            }

            if (dto.PinnedMods is not null)
            {
                foreach (var modId in dto.PinnedMods)
                {
                    if (!string.IsNullOrWhiteSpace(modId))
                    {
                        PinnedMods.Add(modId);
                    }
                }
            }

            if (dto.CategoryOverrides is not null)
            {
                foreach (var (modId, categoryId) in dto.CategoryOverrides)
                {
                    if (!string.IsNullOrWhiteSpace(modId) && !string.IsNullOrWhiteSpace(categoryId))
                    {
                        CategoryOverrides[modId] = categoryId.Trim();
                    }
                }
            }

            if (dto.CollapsedFolders is not null)
            {
                foreach (var folderId in dto.CollapsedFolders)
                {
                    if (!string.IsNullOrWhiteSpace(folderId))
                    {
                        CollapsedFolders.Add(folderId);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Graceful fallback to defaults on corrupt or unreadable prefs file.
            ModColors.Clear();
            PinnedMods.Clear();
            CategoryOverrides.Clear();
            CollapsedFolders.Clear();
            GroupByFolders = true;
        }
    }

    private static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class McmUiPrefsDto
    {
        public bool GroupByFolders { get; set; } = true;
        public Dictionary<string, string>? ModColors { get; set; }
        public List<string>? PinnedMods { get; set; }
        public Dictionary<string, string>? CategoryOverrides { get; set; }
        public List<string>? CollapsedFolders { get; set; }
    }
}
