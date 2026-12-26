using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Editor.Studio;

public sealed class ExternalModificationException : IOException
{
    public ExternalModificationException(string pluginPath, DateTime? expectedWriteTimeUtc, DateTime? actualWriteTimeUtc)
        : base($"Plugin '{Path.GetFileName(pluginPath)}' was modified externally on disk " +
               $"(expected {expectedWriteTimeUtc?.ToString("O") ?? "<missing>"}, " +
               $"found {actualWriteTimeUtc?.ToString("O") ?? "<missing>"}).")
    {
        PluginPath = pluginPath;
        ExpectedWriteTimeUtc = expectedWriteTimeUtc;
        ActualWriteTimeUtc = actualWriteTimeUtc;
    }

    public string PluginPath { get; }
    public DateTime? ExpectedWriteTimeUtc { get; }
    public DateTime? ActualWriteTimeUtc { get; }
}

public sealed class ProtectedPluginException : InvalidOperationException
{
    public ProtectedPluginException(string pluginName)
        : base($"Plugin '{pluginName}' is a protected official game file and cannot be modified.")
    {
        PluginName = pluginName;
    }

    public string PluginName { get; }
}

public enum StudioSaveStatus
{
    Saved,
    RefusedProtected,
    RefusedExternalModification,
    RefusedNoActivePlugin,
    RefusedInvalidPath,
    Failed,
}

public sealed record StudioSaveResult(
    StudioSaveStatus Status,
    string Message,
    string? PluginPath = null,
    DateTime? LastWriteTimeUtc = null)
{
    public bool Ok => Status == StudioSaveStatus.Saved;
}

public sealed record StudioPluginEntry(
    string FileName,
    string? FullPath,
    int LoadOrderIndex,
    bool IsActive,
    bool IsMasterFlag,
    bool IsLight,
    bool IsProtected,
    bool IsLoaded = true);

/// <summary>
/// Manages the active load-order context, active writable plugin (.esp/.esl),
/// and write-safety invariants (protected masters, external modification guard, atomic saves).
/// </summary>
public sealed class ActivePluginSession
{
    private static readonly HashSet<string> OfficialProtectedPlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Fallout4.esm",
        "DLCRobot.esm",
        "DLCworkshop01.esm",
        "DLCCoast.esm",
        "DLCworkshop02.esm",
        "DLCworkshop03.esm",
        "DLCNukaWorld.esm",
    };

    private static readonly char[] PathSeparators = ['/', '\\'];
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private readonly List<StudioPluginEntry> _plugins = new();

    public string? DataFolder { get; private set; }
    public string? TrustedNewPluginFolder { get; private set; }
    public string? ProfileName { get; private set; }
    public string? ActivePluginName { get; private set; }
    public string? ActivePluginPath { get; private set; }
    public DateTime? ActiveLastWriteTimeUtc { get; private set; }
    public bool HasActivePlugin => ActivePluginName is not null && ActivePluginPath is not null;
    public bool IsActiveLight => ActivePluginName?.EndsWith(".esl", StringComparison.OrdinalIgnoreCase) == true;
    public IReadOnlyList<StudioPluginEntry> Plugins => _plugins;

    public event Action? Changed;

    public static bool IsProtectedPlugin(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        var name = Path.GetFileName(fileName.Trim());
        if (OfficialProtectedPlugins.Contains(name)) return true;
        if (name.StartsWith("cc", StringComparison.OrdinalIgnoreCase) &&
            (name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase) ||
             name.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        return false;
    }

    public static bool IsValidNewPluginFileName(string? fileName, out string? error)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            error = "Plugin filename cannot be empty.";
            return false;
        }

        var trimmed = fileName.Trim();
        if (trimmed != fileName)
        {
            error = "Plugin filename cannot have leading or trailing whitespace.";
            return false;
        }

        if (Path.IsPathRooted(trimmed) || trimmed.IndexOfAny(PathSeparators) >= 0 || trimmed.Contains("..", StringComparison.Ordinal))
        {
            error = "Plugin filename must be a simple filename without path separators or traversal.";
            return false;
        }

        if (trimmed.IndexOfAny(InvalidFileNameChars) >= 0)
        {
            error = "Plugin filename contains invalid characters.";
            return false;
        }

        var extension = Path.GetExtension(trimmed);
        if (!string.Equals(extension, ".esp", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".esl", StringComparison.OrdinalIgnoreCase))
        {
            error = "New plugins must use the .esp or .esl extension.";
            return false;
        }

        if (IsProtectedPlugin(trimmed))
        {
            error = $"'{trimmed}' is a protected official plugin name.";
            return false;
        }

        error = null;
        return true;
    }

    public void SetEnvironment(
        string? dataFolder,
        string? trustedNewPluginFolder = null,
        string? profileName = null,
        IReadOnlyList<StudioPluginEntry>? plugins = null)
    {
        DataFolder = string.IsNullOrWhiteSpace(dataFolder) ? null : Path.GetFullPath(dataFolder);
        TrustedNewPluginFolder = string.IsNullOrWhiteSpace(trustedNewPluginFolder)
            ? null
            : Path.GetFullPath(trustedNewPluginFolder);
        ProfileName = string.IsNullOrWhiteSpace(profileName) ? null : profileName.Trim();

        if (plugins is not null)
        {
            _plugins.Clear();
            StudioPluginEntry? matchedActive = null;
            foreach (var entry in plugins)
            {
                var isMatch = ActivePluginName is not null &&
                              string.Equals(entry.FileName, ActivePluginName, StringComparison.OrdinalIgnoreCase);
                var updated = entry with
                {
                    IsProtected = entry.IsProtected || IsProtectedPlugin(entry.FileName),
                    IsActive = isMatch && !(entry.IsProtected || IsProtectedPlugin(entry.FileName)),
                };
                if (updated.IsActive) matchedActive = updated;
                _plugins.Add(updated);
            }

            if (ActivePluginName is not null)
            {
                if (matchedActive is null)
                {
                    ActivePluginName = null;
                    ActivePluginPath = null;
                    ActiveLastWriteTimeUtc = null;
                }
                else
                {
                    var nextPath = !string.IsNullOrWhiteSpace(matchedActive.FullPath)
                        ? Path.GetFullPath(matchedActive.FullPath!)
                        : DataFolder is not null
                            ? Path.GetFullPath(Path.Combine(DataFolder, matchedActive.FileName))
                            : null;
                    ActivePluginPath = nextPath;
                    ActiveLastWriteTimeUtc = nextPath is not null && File.Exists(nextPath)
                        ? File.GetLastWriteTimeUtc(nextPath)
                        : null;
                }
            }
        }

        Changed?.Invoke();
    }

    public void SetPlugins(IReadOnlyList<StudioPluginEntry> plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        _plugins.Clear();
        foreach (var entry in plugins)
        {
            _plugins.Add(entry with
            {
                IsProtected = entry.IsProtected || IsProtectedPlugin(entry.FileName),
                IsActive = ActivePluginName is not null &&
                           string.Equals(entry.FileName, ActivePluginName, StringComparison.OrdinalIgnoreCase),
            });
        }
        Changed?.Invoke();
    }

    public void LoadFromRadicleEnvironment(
        RadicleEnvironment environment,
        string? dataFolder = null,
        string? trustedNewPluginFolder = null,
        string? profileName = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var entries = new List<StudioPluginEntry>(environment.Plugins.Count);
        for (var i = 0; i < environment.Plugins.Count; i++)
        {
            var info = environment.Plugins[i];
            var isLight = info.Kind == Radicle.Interop.Native.PluginKind.Light ||
                          info.Filename.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
            var isActive = ActivePluginName is not null &&
                           string.Equals(info.Filename, ActivePluginName, StringComparison.OrdinalIgnoreCase);
            entries.Add(new StudioPluginEntry(
                FileName: info.Filename,
                FullPath: info.Path,
                LoadOrderIndex: i,
                IsActive: isActive,
                IsMasterFlag: info.MasterFlag,
                IsLight: isLight,
                IsProtected: IsProtectedPlugin(info.Filename),
                IsLoaded: true));
        }

        SetEnvironment(dataFolder, trustedNewPluginFolder, profileName, entries);
    }

    public void SetActivePlugin(string pluginName, string? fullPath = null)
    {
        if (string.IsNullOrWhiteSpace(pluginName))
            throw new ArgumentException("Plugin name cannot be empty.", nameof(pluginName));

        var trimmed = pluginName.Trim();
        if (Path.IsPathRooted(trimmed) || trimmed.IndexOfAny(PathSeparators) >= 0 || trimmed.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException($"Plugin name '{pluginName}' cannot contain path separators or traversal.", nameof(pluginName));

        if (IsProtectedPlugin(trimmed))
            throw new ProtectedPluginException(trimmed);

        var entryIndex = _plugins.FindIndex(p => string.Equals(p.FileName, trimmed, StringComparison.OrdinalIgnoreCase));
        string? resolvedPath = null;
        if (!string.IsNullOrWhiteSpace(fullPath))
        {
            resolvedPath = Path.GetFullPath(fullPath);
        }
        else if (entryIndex >= 0 && !string.IsNullOrWhiteSpace(_plugins[entryIndex].FullPath))
        {
            resolvedPath = Path.GetFullPath(_plugins[entryIndex].FullPath!);
        }
        else if (DataFolder is not null)
        {
            resolvedPath = Path.GetFullPath(Path.Combine(DataFolder, trimmed));
        }
        else
        {
            throw new InvalidOperationException(
                $"Cannot determine disk path for active plugin '{trimmed}'. Supply a full path or set DataFolder first.");
        }

        ActivePluginName = trimmed;
        ActivePluginPath = resolvedPath;
        ActiveLastWriteTimeUtc = File.Exists(resolvedPath) ? File.GetLastWriteTimeUtc(resolvedPath) : null;

        for (var i = 0; i < _plugins.Count; i++)
        {
            var p = _plugins[i];
            var active = string.Equals(p.FileName, trimmed, StringComparison.OrdinalIgnoreCase);
            _plugins[i] = p with { IsActive = active, FullPath = active ? resolvedPath : p.FullPath };
        }

        Changed?.Invoke();
    }

    public void ClearActivePlugin()
    {
        if (ActivePluginName is null && ActivePluginPath is null) return;
        ActivePluginName = null;
        ActivePluginPath = null;
        ActiveLastWriteTimeUtc = null;
        for (var i = 0; i < _plugins.Count; i++)
        {
            if (_plugins[i].IsActive)
                _plugins[i] = _plugins[i] with { IsActive = false };
        }
        Changed?.Invoke();
    }

    public void RefreshActiveWriteTime()
    {
        if (ActivePluginPath is null) return;
        ActiveLastWriteTimeUtc = File.Exists(ActivePluginPath) ? File.GetLastWriteTimeUtc(ActivePluginPath) : null;
        Changed?.Invoke();
    }

    public bool HasExternalModification(out DateTime? currentWriteTimeUtc)
    {
        currentWriteTimeUtc = null;
        if (!HasActivePlugin) return false;

        if (!File.Exists(ActivePluginPath!))
            return ActiveLastWriteTimeUtc.HasValue;

        currentWriteTimeUtc = File.GetLastWriteTimeUtc(ActivePluginPath!);
        if (!ActiveLastWriteTimeUtc.HasValue)
            return true;

        return currentWriteTimeUtc.Value != ActiveLastWriteTimeUtc.Value;
    }

    public void EnsureNotExternallyModified()
    {
        if (HasExternalModification(out var current))
            throw new ExternalModificationException(ActivePluginPath!, ActiveLastWriteTimeUtc, current);
    }

    public StudioSaveResult CreateNewPlugin(
        string fileName,
        string? targetFolder = null,
        string? author = null,
        string? description = null,
        bool setActive = true)
    {
        if (!IsValidNewPluginFileName(fileName, out var validationError))
        {
            var status = IsProtectedPlugin(fileName)
                ? StudioSaveStatus.RefusedProtected
                : StudioSaveStatus.RefusedInvalidPath;
            return new StudioSaveResult(status, validationError ?? "Invalid plugin filename.");
        }

        var folder = string.IsNullOrWhiteSpace(targetFolder)
            ? TrustedNewPluginFolder ?? DataFolder
            : targetFolder;

        if (string.IsNullOrWhiteSpace(folder))
            return new StudioSaveResult(StudioSaveStatus.RefusedInvalidPath, "No target folder configured for new plugins.");

        string resolvedFolder;
        try
        {
            resolvedFolder = Path.GetFullPath(folder);
        }
        catch (Exception ex)
        {
            return new StudioSaveResult(StudioSaveStatus.RefusedInvalidPath, $"Invalid target folder: {ex.Message}");
        }

        if (TrustedNewPluginFolder is not null && !IsPathWithinDirectory(resolvedFolder, TrustedNewPluginFolder))
        {
            return new StudioSaveResult(
                StudioSaveStatus.RefusedInvalidPath,
                $"Target folder '{resolvedFolder}' is outside trusted new-plugin folder '{TrustedNewPluginFolder}'.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(resolvedFolder, fileName));
        if (!string.Equals(Path.GetDirectoryName(fullPath), resolvedFolder, StringComparison.OrdinalIgnoreCase))
            return new StudioSaveResult(StudioSaveStatus.RefusedInvalidPath, "Resolved plugin path escaped the target folder.");

        if (File.Exists(fullPath))
            return new StudioSaveResult(StudioSaveStatus.Failed, $"Plugin '{fileName}' already exists at '{fullPath}'.", fullPath);

        try
        {
            Directory.CreateDirectory(resolvedFolder);
            using var plugin = PluginFile.Create(fileName);
            var isLight = fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
            if (isLight) plugin.SetLightFlag(true);
            if (!string.IsNullOrEmpty(author)) plugin.SetAuthor(author);
            if (!string.IsNullOrEmpty(description)) plugin.SetDescription(description);

            WritePluginAtomic(plugin, fullPath);
            var writeTime = File.GetLastWriteTimeUtc(fullPath);

            var existingIndex = _plugins.FindIndex(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase));
            var entry = new StudioPluginEntry(
                FileName: fileName,
                FullPath: fullPath,
                LoadOrderIndex: existingIndex >= 0 ? _plugins[existingIndex].LoadOrderIndex : _plugins.Count,
                IsActive: false,
                IsMasterFlag: false,
                IsLight: isLight,
                IsProtected: false,
                IsLoaded: true);

            if (existingIndex >= 0) _plugins[existingIndex] = entry;
            else _plugins.Add(entry);

            if (setActive)
                SetActivePlugin(fileName, fullPath);
            else
                Changed?.Invoke();

            return new StudioSaveResult(StudioSaveStatus.Saved, $"Created '{fileName}'.", fullPath, writeTime);
        }
        catch (Exception ex)
        {
            return new StudioSaveResult(StudioSaveStatus.Failed, $"Failed to create '{fileName}': {ex.Message}", fullPath);
        }
    }

    public StudioSaveResult SaveActivePlugin(PluginFile plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);

        if (!HasActivePlugin)
            return new StudioSaveResult(StudioSaveStatus.RefusedNoActivePlugin, "No active plugin is set.");

        if (IsProtectedPlugin(ActivePluginName))
            return new StudioSaveResult(StudioSaveStatus.RefusedProtected, $"'{ActivePluginName}' is protected and read-only.", ActivePluginPath);

        if (HasExternalModification(out var current))
        {
            return new StudioSaveResult(
                StudioSaveStatus.RefusedExternalModification,
                $"'{ActivePluginName}' was modified externally on disk " +
                $"(expected {ActiveLastWriteTimeUtc?.ToString("O") ?? "<missing>"}, " +
                $"found {current?.ToString("O") ?? "<missing>"}). Refusing to overwrite.",
                ActivePluginPath,
                current);
        }

        try
        {
            WritePluginAtomic(plugin, ActivePluginPath!);
            var updated = File.GetLastWriteTimeUtc(ActivePluginPath!);
            ActiveLastWriteTimeUtc = updated;
            Changed?.Invoke();
            return new StudioSaveResult(StudioSaveStatus.Saved, $"Saved '{ActivePluginName}'.", ActivePluginPath, updated);
        }
        catch (Exception ex)
        {
            return new StudioSaveResult(StudioSaveStatus.Failed, $"Failed to save '{ActivePluginName}': {ex.Message}", ActivePluginPath);
        }
    }

    public StudioSaveResult SaveActivePlugin(Action<PluginFile> mutate, bool createIfMissing = false)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        if (!HasActivePlugin)
            return new StudioSaveResult(StudioSaveStatus.RefusedNoActivePlugin, "No active plugin is set.");

        if (IsProtectedPlugin(ActivePluginName))
            return new StudioSaveResult(StudioSaveStatus.RefusedProtected, $"'{ActivePluginName}' is protected and read-only.", ActivePluginPath);

        if (HasExternalModification(out var current))
        {
            return new StudioSaveResult(
                StudioSaveStatus.RefusedExternalModification,
                $"'{ActivePluginName}' was modified externally on disk. Refusing to overwrite.",
                ActivePluginPath,
                current);
        }

        var exists = File.Exists(ActivePluginPath!);
        if (!exists && !createIfMissing)
            return new StudioSaveResult(StudioSaveStatus.Failed, $"Active plugin '{ActivePluginName}' does not exist on disk.", ActivePluginPath);

        try
        {
            using var plugin = exists ? PluginFile.Read(ActivePluginPath!) : PluginFile.Create(ActivePluginName!);
            if (!exists && IsActiveLight) plugin.SetLightFlag(true);
            mutate(plugin);
            return SaveActivePlugin(plugin);
        }
        catch (Exception ex)
        {
            return new StudioSaveResult(StudioSaveStatus.Failed, $"Failed to save '{ActivePluginName}': {ex.Message}", ActivePluginPath);
        }
    }

    public static void WritePluginAtomic(PluginFile plugin, string targetPath)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("Target path cannot be empty.", nameof(targetPath));

        var fullTarget = Path.GetFullPath(targetPath);
        var directory = Path.GetDirectoryName(fullTarget)
            ?? throw new InvalidOperationException($"Cannot determine directory for '{fullTarget}'.");
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullTarget)}.{Guid.NewGuid():N}.tmp");
        try
        {
            plugin.Write(tempPath);
            if (File.Exists(fullTarget))
                File.Replace(tempPath, fullTarget, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, fullTarget, overwrite: false);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup of orphaned temp file.
            }
            throw;
        }
    }

    private static bool IsPathWithinDirectory(string candidatePath, string rootDirectory)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        if (string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
