using System.IO.Compression;
using System.Text;

namespace OpenCommonwealth.Core.Mods;

/// <summary>
/// Result of installing a zipped mod archive into the managed mods folder.
/// </summary>
public sealed record ModInstallResult(bool Ok, string ModName, string InstalledPath, string Message);

/// <summary>
/// Safely extracts <c>.zip</c> mod archives into MO2-compatible mod folders with path-traversal protection,
/// single-wrapper / <c>Data/</c> folder unwrapping, and default <c>meta.ini</c> generation.
/// </summary>
public static class ModArchiveInstaller
{
    private static readonly HashSet<string> RecognizedRootDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "meshes",
        "textures",
        "scripts",
        "materials",
        "interface",
        "sound",
        "music",
        "video",
        "programs",
        "strings",
        "vis",
        "lodsettings",
        "seq",
        "f4se",
        "mcm",
        "tools",
    };

    private static readonly HashSet<string> PluginExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".esp",
        ".esm",
        ".esl",
    };

    public static ModInstallResult InstallFromZip(
        string zipPath,
        string modsRootDir,
        string? modNameOverride = null)
    {
        ArgumentNullException.ThrowIfNull(zipPath);
        ArgumentNullException.ThrowIfNull(modsRootDir);

        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return new ModInstallResult(false, string.Empty, string.Empty, $"Archive not found: {zipPath}");

        Directory.CreateDirectory(modsRootDir);

        var rawName = !string.IsNullOrWhiteSpace(modNameOverride)
            ? modNameOverride.Trim()
            : Path.GetFileNameWithoutExtension(zipPath);
        var baseName = SanitizeFolderName(rawName);
        var finalName = GetUniqueModName(modsRootDir, baseName);
        var targetDir = Path.Combine(modsRootDir, finalName);
        var stagingDir = Path.Combine(modsRootDir, ".staging_" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(stagingDir);
            var stagingRootFull = Path.GetFullPath(stagingDir);
            var stagingRootWithSep = stagingRootFull.EndsWith(Path.DirectorySeparatorChar)
                ? stagingRootFull
                : stagingRootFull + Path.DirectorySeparatorChar;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) &&
                        (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')))
                    {
                        continue;
                    }

                    var entryRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar)
                        .Replace('\\', Path.DirectorySeparatorChar);

                    if (Path.IsPathRooted(entryRel))
                        return FailAndCleanup(stagingDir, finalName, $"Blocked unsafe archive path: {entry.FullName}");

                    var destPath = Path.GetFullPath(Path.Combine(stagingRootFull, entryRel));
                    if (!destPath.StartsWith(stagingRootWithSep, StringComparison.OrdinalIgnoreCase))
                        return FailAndCleanup(stagingDir, finalName, $"Blocked Zip Slip path: {entry.FullName}");

                    var destParent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destParent))
                        Directory.CreateDirectory(destParent);

                    entry.ExtractToFile(destPath, overwrite: true);
                }
            }

            var contentRoot = UnwrapLayout(stagingDir);
            MoveDirectoryContents(contentRoot, targetDir);

            var zipFileName = Path.GetFileName(zipPath);
            var metaContent =
                $"[General]{Environment.NewLine}" +
                $"modid=0{Environment.NewLine}" +
                $"version=1.0{Environment.NewLine}" +
                $"installationFile={zipFileName}{Environment.NewLine}";
            File.WriteAllText(
                Path.Combine(targetDir, "meta.ini"),
                metaContent,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            return new ModInstallResult(true, finalName, targetDir, $"Installed {finalName}.");
        }
        catch (InvalidDataException ex)
        {
            TryDeleteDirectory(stagingDir);
            return new ModInstallResult(false, finalName, string.Empty, $"Invalid zip archive: {ex.Message}");
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(stagingDir);
            TryDeleteDirectory(targetDir);
            return new ModInstallResult(false, finalName, string.Empty, $"Install failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }
    }

    private static string UnwrapLayout(string rootDir)
    {
        var current = rootDir;

        for (int depth = 0; depth < 5; depth++)
        {
            var files = Directory.GetFiles(current);
            var dirs = Directory.GetDirectories(current);

            if (HasRecognizedModRootContent(files, dirs))
                break;

            var dataDir = dirs.FirstOrDefault(d =>
                string.Equals(Path.GetFileName(d), "Data", StringComparison.OrdinalIgnoreCase));
            if (dataDir is not null)
            {
                current = dataDir;
                continue;
            }

            if (files.Length == 0 && dirs.Length == 1)
            {
                current = dirs[0];
                continue;
            }

            break;
        }

        return current;
    }

    private static bool HasRecognizedModRootContent(string[] files, string[] dirs)
    {
        foreach (var file in files)
        {
            var ext = Path.GetExtension(file);
            if (PluginExtensions.Contains(ext))
                return true;
        }

        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            if (RecognizedRootDirs.Contains(name))
                return true;
        }

        return false;
    }

    private static void MoveDirectoryContents(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(targetDir, rel);
            var destParent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destParent))
                Directory.CreateDirectory(destParent);
            File.Move(file, dest, overwrite: true);
        }
    }

    private static string SanitizeFolderName(string rawName)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(rawName.Length);
        foreach (var ch in rawName)
        {
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        }

        var cleaned = sb.ToString().Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "ImportedMod" : cleaned;
    }

    private static string GetUniqueModName(string modsRootDir, string baseName)
    {
        if (!Directory.Exists(Path.Combine(modsRootDir, baseName)))
            return baseName;

        for (int i = 2; i < 10_000; i++)
        {
            var candidate = $"{baseName} ({i})";
            if (!Directory.Exists(Path.Combine(modsRootDir, candidate)))
                return candidate;
        }

        return $"{baseName}_{Guid.NewGuid():N}";
    }

    private static ModInstallResult FailAndCleanup(string stagingDir, string modName, string message)
    {
        TryDeleteDirectory(stagingDir);
        return new ModInstallResult(false, modName, string.Empty, message);
    }

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
            return;

        try { Directory.Delete(path, recursive: true); } catch { /* best-effort cleanup */ }
    }
}
