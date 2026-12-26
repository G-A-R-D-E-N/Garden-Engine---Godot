using System.Text;

namespace OpenCommonwealth.Core.Mods;

public sealed record PluginListItem(string Name, bool Active);

public sealed record Mo2ModListEntry(string Name, bool Enabled, bool IsSeparator);

public sealed record Mo2InstanceLayout(
    string InstancePath,
    string SelectedProfile,
    string GameDataDir,
    string ModsDir,
    string ProfilesDir,
    string OverwriteDir,
    IReadOnlyList<string> AvailableProfiles);

/// <summary>
/// Pure-C# reader and atomic writer for Fallout 4 plugins.txt and Mod Organizer 2 instance layouts.
/// Shared by both the GardenPlay user launcher and the in-game Mod Manager.
/// </summary>
public static class PluginListFile
{
    public static readonly string[] ImplicitBaseMasters =
    {
        "Fallout4.esm",
        "DLCRobot.esm",
        "DLCworkshop01.esm",
        "DLCCoast.esm",
        "DLCworkshop02.esm",
        "DLCworkshop03.esm",
        "DLCNukaWorld.esm",
    };

    public static bool IsImplicitBaseMaster(string fileName)
    {
        foreach (var master in ImplicitBaseMasters)
        {
            if (string.Equals(fileName, master, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static bool IsMandatoryMaster(string fileName) =>
        string.Equals(fileName, "Fallout4.esm", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<PluginListItem> ReadPluginsTxt(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Array.Empty<PluginListItem>();

        var result = new List<PluginListItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var rawLine in File.ReadLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;

                var active = line[0] == '*';
                var name = (active ? line[1..] : line).Trim();
                if (name.Length == 0 || !seen.Add(name))
                    continue;

                result.Add(new PluginListItem(name, active));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<PluginListItem>();
        }

        return result;
    }

    public static void WritePluginsTxt(string path, IReadOnlyList<PluginListItem> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(entries);

        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("# This file is used by Fallout 4 and Garden Engine to keep track of your downloaded content.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var name = entry.Name.Trim();
            if (name.Length == 0 || IsMandatoryMaster(name) || !seen.Add(name))
                continue;
            sb.Append(entry.Active ? '*' : string.Empty);
            sb.AppendLine(name);
        }

        var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (IOException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            catch (UnauthorizedAccessException ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }
    }

    public static Mo2InstanceLayout? TryReadMo2Instance(string? instanceDir, string? fallbackGameDataDir = null)
    {
        if (string.IsNullOrWhiteSpace(instanceDir) || !Directory.Exists(instanceDir))
            return null;

        var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instanceDir));
        var iniPath = Path.Combine(baseDir, "ModOrganizer.ini");
        if (!File.Exists(iniPath))
            return null;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var section = string.Empty;
            foreach (var rawLine in File.ReadLines(iniPath))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#')
                    continue;
                if (line[0] == '[' && line[^1] == ']')
                {
                    section = line[1..^1].Trim();
                    continue;
                }

                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = UnwrapQtByteArray(line[(eq + 1)..].Trim());
                values[$"{section}.{key}"] = val;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var selectedProfile = values.TryGetValue("General.selected_profile", out var prof) && !string.IsNullOrWhiteSpace(prof)
            ? prof
            : "Default";

        var modsDir = ExpandMo2Path(values.GetValueOrDefault("Settings.mod_directory"), baseDir, Path.Combine(baseDir, "mods"));
        var profilesDir = ExpandMo2Path(values.GetValueOrDefault("Settings.profiles_directory"), baseDir, Path.Combine(baseDir, "profiles"));
        var overwriteDir = ExpandMo2Path(values.GetValueOrDefault("Settings.overwrite_directory"), baseDir, Path.Combine(baseDir, "overwrite"));

        var gamePath = values.GetValueOrDefault("General.gamePath");
        var gameDataDir = !string.IsNullOrWhiteSpace(gamePath)
            ? Path.Combine(gamePath, "Data")
            : (fallbackGameDataDir ?? string.Empty);

        var profiles = new List<string>();
        if (Directory.Exists(profilesDir))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(profilesDir))
                {
                    var name = Path.GetFileName(dir);
                    if (!string.IsNullOrWhiteSpace(name))
                        profiles.Add(name);
                }

                profiles.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }

        if (profiles.Count > 0 && !profiles.Contains(selectedProfile, StringComparer.OrdinalIgnoreCase))
            selectedProfile = profiles[0];

        return new Mo2InstanceLayout(
            baseDir,
            selectedProfile,
            gameDataDir,
            modsDir,
            profilesDir,
            overwriteDir,
            profiles);
    }

    public static IReadOnlyList<Mo2ModListEntry> ReadMo2Modlist(string modlistPath)
    {
        if (string.IsNullOrWhiteSpace(modlistPath) || !File.Exists(modlistPath))
            return Array.Empty<Mo2ModListEntry>();

        var entries = new List<Mo2ModListEntry>();
        try
        {
            foreach (var rawLine in File.ReadLines(modlistPath))
            {
                var line = rawLine.Trim();
                if (line.Length < 2 || line[0] == '#')
                    continue;

                var prefix = line[0];
                if (prefix is not ('+' or '-' or '*'))
                    continue;

                var name = line[1..].Trim();
                if (name.Length == 0)
                    continue;

                var isSeparator = name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase);
                entries.Add(new Mo2ModListEntry(name, prefix == '+', isSeparator));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<Mo2ModListEntry>();
        }

        return entries;
    }

    public static IReadOnlyList<string> BuildMo2DataRootsLowToHigh(Mo2InstanceLayout layout, string profile, string? gameDataOverride = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var roots = new List<string>();
        var gameData = !string.IsNullOrWhiteSpace(gameDataOverride) ? gameDataOverride : layout.GameDataDir;
        if (!string.IsNullOrWhiteSpace(gameData) && Directory.Exists(gameData))
            roots.Add(gameData);

        var modlistPath = Path.Combine(layout.ProfilesDir, profile, "modlist.txt");
        var modsHighToLow = ReadMo2Modlist(modlistPath);
        for (var i = modsHighToLow.Count - 1; i >= 0; i--)
        {
            var entry = modsHighToLow[i];
            if (!entry.Enabled || entry.IsSeparator)
                continue;
            var modDir = Path.Combine(layout.ModsDir, entry.Name);
            if (Directory.Exists(modDir))
                roots.Add(modDir);
        }

        if (!string.IsNullOrWhiteSpace(layout.OverwriteDir) && Directory.Exists(layout.OverwriteDir))
            roots.Add(layout.OverwriteDir);

        return roots;
    }

    public static Dictionary<string, string> ResolvePluginFilesLowToHigh(IReadOnlyList<string> dataRoots)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);
        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            try
            {
                foreach (var file in Directory.EnumerateFiles(root))
                {
                    var ext = Path.GetExtension(file);
                    if (ext.Equals(".esm", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".esl", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".esp", StringComparison.OrdinalIgnoreCase))
                    {
                        resolved[Path.GetFileName(file)] = file;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }

        return resolved;
    }

    private static string UnwrapQtByteArray(string value)
    {
        if (value.StartsWith("@ByteArray(", StringComparison.Ordinal) && value.EndsWith(')'))
            value = value[11..^1];
        return value.Replace("\\\\", "\\", StringComparison.Ordinal).Trim();
    }

    private static string ExpandMo2Path(string? raw, string baseDir, string defaultPath)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return defaultPath;

        var expanded = raw.Replace("%BASE_DIR%", baseDir, StringComparison.OrdinalIgnoreCase);
        return Path.IsPathRooted(expanded) ? expanded : Path.Combine(baseDir, expanded);
    }
}
