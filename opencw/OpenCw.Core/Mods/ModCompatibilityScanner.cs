using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OpenCommonwealth.Core.Mods;

public sealed record ScannedModRoot(
    string RootPath,
    string ModName,
    bool IsVanillaDataFolder,
    int? NexusModId,
    IReadOnlyList<string> DllNames,
    IReadOnlyList<string> DllRelativePaths,
    IReadOnlyList<string> AddressLibraryBins,
    IReadOnlyList<string> PluginNames,
    IReadOnlyList<string> ScriptNames,
    IReadOnlyList<string> NotableFiles);

public sealed record AddressLibraryHeader(
    int Format,
    string GameVersion,
    string ModuleName,
    int PointerSize,
    int AddressCount);

public static class ModCompatibilityScanner
{
    private static readonly string[] PluginExtensions = { ".esm", ".esl", ".esp" };

    private static readonly HashSet<string> RootNotableFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "IpHlpAPI.dll",
        "winhttp.dll",
        "LoadAccelerator.dll",
        "LoadAccelerator.ini",
        "xSEPluginPreloader.xml",
    };

    public static ScannedModRoot ScanMo2ModFolder(string modFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolderPath);
        var trimmed = Path.TrimEndingDirectorySeparator(modFolderPath.Trim());
        var modName = Path.GetFileName(trimmed);
        return ScanRootInternal(trimmed, string.IsNullOrEmpty(modName) ? trimmed : modName, isVanillaDataFolder: false);
    }

    public static ScannedModRoot ScanVanillaDataFolder(string dataFolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolderPath);
        var trimmed = Path.TrimEndingDirectorySeparator(dataFolderPath.Trim());
        return ScanRootInternal(trimmed, "Data", isVanillaDataFolder: true);
    }

    public static IReadOnlyList<ScannedModRoot> ScanDataRoots(IReadOnlyList<string> dataRoots, string? gameDataFolder = null)
    {
        ArgumentNullException.ThrowIfNull(dataRoots);
        var scanned = new List<ScannedModRoot>(dataRoots.Count);
        foreach (var root in dataRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            var isVanilla = !string.IsNullOrWhiteSpace(gameDataFolder) && SamePath(root, gameDataFolder);
            scanned.Add(isVanilla ? ScanVanillaDataFolder(root) : ScanMo2ModFolder(root));
        }

        return scanned;
    }

    public static int? TryReadMetaIniModId(string modFolderPath)
    {
        if (string.IsNullOrWhiteSpace(modFolderPath) || !Directory.Exists(modFolderPath))
            return null;

        var metaIni = FindFileCaseInsensitive(modFolderPath, "meta.ini");
        if (metaIni is null) return null;

        try
        {
            foreach (var rawLine in File.ReadLines(metaIni))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[')
                    continue;

                var eq = line.IndexOf('=');
                if (eq <= 0) continue;

                var key = line[..eq].Trim();
                if (!key.Equals("modid", StringComparison.OrdinalIgnoreCase)) continue;

                var val = line[(eq + 1)..].Trim();
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var modId) && modId > 0)
                    return modId;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to read meta.ini '{metaIni}': {ex.Message}");
        }

        return null;
    }

    private static ScannedModRoot ScanRootInternal(string rootPath, string modName, bool isVanillaDataFolder)
    {
        var dllNames = new List<string>();
        var dllRelPaths = new List<string>();
        var addrLibBins = new List<string>();
        var pluginNames = new List<string>();
        var scriptNames = new List<string>();
        var notableFiles = new List<string>();

        if (!Directory.Exists(rootPath))
        {
            return new ScannedModRoot(
                rootPath, modName, isVanillaDataFolder, null,
                dllNames, dllRelPaths, addrLibBins, pluginNames, scriptNames, notableFiles);
        }

        var nexusModId = isVanillaDataFolder ? null : TryReadMetaIniModId(rootPath);

        try
        {
            foreach (var file in Directory.EnumerateFiles(rootPath))
            {
                var name = Path.GetFileName(file);
                if (IsPluginFile(name))
                {
                    pluginNames.Add(name);
                    notableFiles.Add(name);
                }
                else if (RootNotableFiles.Contains(name))
                {
                    notableFiles.Add(name);
                    if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        dllNames.Add(name);
                        dllRelPaths.Add(name);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to enumerate root '{rootPath}': {ex.Message}");
        }

        var f4sePluginsDir = FindDirectoryCaseInsensitive(rootPath, "F4SE", "Plugins");
        if (f4sePluginsDir is not null)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(f4sePluginsDir))
                {
                    var name = Path.GetFileName(file);
                    var rel = $"F4SE/Plugins/{name}";
                    notableFiles.Add(rel);

                    if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        dllNames.Add(name);
                        dllRelPaths.Add(rel);
                    }
                    else if ((name.StartsWith("version-", StringComparison.OrdinalIgnoreCase) ||
                              name.StartsWith("versionlib-", StringComparison.OrdinalIgnoreCase)) &&
                             name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                    {
                        addrLibBins.Add(rel);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to enumerate F4SE plugins '{f4sePluginsDir}': {ex.Message}");
            }
        }

        var scriptsDir = FindDirectoryCaseInsensitive(rootPath, "Scripts");
        if (scriptsDir is not null)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(scriptsDir, "*.pex", SearchOption.AllDirectories))
                {
                    var relFromScripts = Path.GetRelativePath(scriptsDir, file).Replace('\\', '/');
                    var stem = relFromScripts.EndsWith(".pex", StringComparison.OrdinalIgnoreCase)
                        ? relFromScripts[..^4]
                        : relFromScripts;
                    scriptNames.Add(stem);
                    notableFiles.Add($"Scripts/{relFromScripts}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to enumerate scripts '{scriptsDir}': {ex.Message}");
            }
        }

        var interfaceDir = FindDirectoryCaseInsensitive(rootPath, "Interface");
        if (interfaceDir is not null)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(interfaceDir, "*.swf"))
                {
                    var name = Path.GetFileName(file);
                    notableFiles.Add($"Interface/{name}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to enumerate interface '{interfaceDir}': {ex.Message}");
            }
        }

        return new ScannedModRoot(
            RootPath: rootPath,
            ModName: modName,
            IsVanillaDataFolder: isVanillaDataFolder,
            NexusModId: nexusModId,
            DllNames: dllNames,
            DllRelativePaths: dllRelPaths,
            AddressLibraryBins: addrLibBins,
            PluginNames: pluginNames,
            ScriptNames: scriptNames,
            NotableFiles: notableFiles);
    }

    private static bool IsPluginFile(string fileName)
    {
        foreach (var ext in PluginExtensions)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string? FindFileCaseInsensitive(string directory, string fileName)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to search directory '{directory}' for '{fileName}': {ex.Message}");
        }

        return null;
    }

    private static string? FindDirectoryCaseInsensitive(string root, params string[] segments)
    {
        var current = root;
        try
        {
            foreach (var segment in segments)
            {
                string? next = null;
                foreach (var dir in Directory.EnumerateDirectories(current))
                {
                    if (string.Equals(Path.GetFileName(dir), segment, StringComparison.OrdinalIgnoreCase))
                    {
                        next = dir;
                        break;
                    }
                }

                if (next is null) return null;
                current = next;
            }

            return current;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool SamePath(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(
                left.TrimEnd('\\', '/'),
                right.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
    }
}

public sealed class AddressLibraryIndex
{
    private const int MaxModuleNameLength = 1024;
    private const int MaxAddressCount = 5_000_000;

    public AddressLibraryIndex(string filePath, AddressLibraryHeader header, IReadOnlyDictionary<ulong, ulong> entries)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(entries);
        FilePath = filePath;
        Header = header;
        Entries = entries;
    }

    public string FilePath { get; }
    public AddressLibraryHeader Header { get; }
    public IReadOnlyDictionary<ulong, ulong> Entries { get; }
    public int Count => Entries.Count;

    public bool TryResolve(ulong id, out ulong offset) => Entries.TryGetValue(id, out offset);

    public static AddressLibraryIndex? TryLoadFromFile(string binPath)
    {
        if (!TryReadEntries(binPath, out var header, out var map) || header is null || map is null)
            return null;

        return new AddressLibraryIndex(Path.GetFullPath(binPath), header, map);
    }

    public static AddressLibraryIndex? TryLoadFirstFromRoots(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            var f4sePlugins = Path.Combine(root, "F4SE", "Plugins");
            if (!Directory.Exists(f4sePlugins))
                continue;

            try
            {
                foreach (var bin in Directory.EnumerateFiles(f4sePlugins, "version-*.bin")
                             .Concat(Directory.EnumerateFiles(f4sePlugins, "versionlib-*.bin"))
                             .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                {
                    if (TryLoadFromFile(bin) is { } loaded)
                        return loaded;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning($"[ModCompat] Failed to scan Address Library directory '{f4sePlugins}': {ex.Message}");
            }
        }

        return null;
    }

    public static bool TryReadHeader(string binPath, out AddressLibraryHeader? header)
    {
        header = null;
        if (string.IsNullOrWhiteSpace(binPath) || !File.Exists(binPath)) return false;

        try
        {
            using var stream = new FileStream(binPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return TryReadHeaderFromStream(stream, out header);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool TryReadEntries(
        string binPath,
        out AddressLibraryHeader? header,
        out IReadOnlyDictionary<ulong, ulong>? idToOffset)
    {
        header = null;
        idToOffset = null;
        if (string.IsNullOrWhiteSpace(binPath) || !File.Exists(binPath)) return false;

        try
        {
            using var stream = new FileStream(binPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!TryReadHeaderFromStream(stream, out header) || header is null) return false;

            if (header.Format == 1)
            {
                var map = new Dictionary<ulong, ulong>(header.AddressCount);
                Span<byte> pair = stackalloc byte[16];
                for (var i = 0; i < header.AddressCount; i++)
                {
                    if (!ReadExact(stream, pair)) return false;
                    var id = BinaryPrimitives.ReadUInt64LittleEndian(pair[..8]);
                    var offset = BinaryPrimitives.ReadUInt64LittleEndian(pair[8..16]);
                    map[id] = offset;
                }

                idToOffset = map;
                return true;
            }

            idToOffset = new Dictionary<ulong, ulong>();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryReadHeaderFromStream(Stream stream, out AddressLibraryHeader? header)
    {
        header = null;
        Span<byte> prefix = stackalloc byte[24];
        if (!ReadExact(stream, prefix)) return false;

        var format = BinaryPrimitives.ReadInt32LittleEndian(prefix[0..4]);
        if (format is < 1 or > 2) return false;

        var v0 = BinaryPrimitives.ReadInt32LittleEndian(prefix[4..8]);
        var v1 = BinaryPrimitives.ReadInt32LittleEndian(prefix[8..12]);
        var v2 = BinaryPrimitives.ReadInt32LittleEndian(prefix[12..16]);
        var v3 = BinaryPrimitives.ReadInt32LittleEndian(prefix[16..20]);
        var nameLen = BinaryPrimitives.ReadInt32LittleEndian(prefix[20..24]);

        if (nameLen < 0 || nameLen > MaxModuleNameLength) return false;
        var nameBytes = nameLen > 0 ? new byte[nameLen] : Array.Empty<byte>();
        if (nameLen > 0 && !ReadExact(stream, nameBytes)) return false;

        Span<byte> suffix = stackalloc byte[8];
        if (!ReadExact(stream, suffix)) return false;

        var pointerSize = BinaryPrimitives.ReadInt32LittleEndian(suffix[0..4]);
        var addressCount = BinaryPrimitives.ReadInt32LittleEndian(suffix[4..8]);
        if (pointerSize <= 0 || pointerSize > 16 || addressCount < 0 || addressCount > MaxAddressCount)
            return false;

        var moduleName = Encoding.UTF8.GetString(nameBytes).TrimEnd('\0');
        var version = $"{v0}.{v1}.{v2}.{v3}";
        header = new AddressLibraryHeader(format, version, moduleName, pointerSize, addressCount);
        return true;
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0) return false;
            total += read;
        }

        return true;
    }
}
