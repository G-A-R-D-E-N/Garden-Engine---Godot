using System.Globalization;
using System.IO;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record Mo2PluginResolution(
    List<string> LoadOrder,
    Dictionary<string, string> Resolved,
    List<string> Missing,
    List<string> ModsHighToLow);

public static class LoadOrderResolver
{
    public static readonly string[] ImplicitMasters =
    [
        "Fallout4.esm", "DLCRobot.esm", "DLCworkshop01.esm", "DLCCoast.esm",
        "DLCworkshop02.esm", "DLCworkshop03.esm", "DLCNukaWorld.esm",
    ];

    public static string DefaultPluginsTxt() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Fallout4", "plugins.txt");

    public static IReadOnlyList<string>? CreationClubList(string dataFolder)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dataFolder).TrimEnd('\\', '/')) ?? dataFolder;
        var ccc = Path.Combine(parent, "Fallout4.ccc");
        return File.Exists(ccc) ? LoadOrderFiles.ReadCcc(ccc) : null;
    }

    public static IEnumerable<string> CreationClubPlugins(string dataFolder, List<string> names) =>
        (CreationClubList(dataFolder) ?? Array.Empty<string>())
            .Where(l => File.Exists(Path.Combine(dataFolder, l)))
            .Select((name, i) => (name, i))
            .OrderBy(c => PluginTypeOrder(c.name))
            .ThenBy(c => names.FindIndex(n => n.Equals(c.name, StringComparison.OrdinalIgnoreCase)))
            .ThenBy(c => c.i)
            .Select(c => c.name);

    public static int PluginTypeOrder(string plugin)
    {
        var ext = Path.GetExtension(plugin).ToLowerInvariant();
        if (ext == ".esm") return 0;
        if (ext == ".esl") return 1;
        return 2;
    }

    public static string? ActivePluginWarning(string name, string pluginsTxt, string dataFolder, IEnumerable<string> fileNames)
    {
        var files = fileNames.ToList();
        if (files.Contains(name, StringComparer.Ordinal)) return null;
        var other = files.FirstOrDefault(f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
        return other == null
            ? $"{name} is active in {pluginsTxt} but is not in {dataFolder}; it is skipped"
            : $"{name} is active in {pluginsTxt} but {dataFolder} has it only as {other} (letter case differs on this case-sensitive file system); it is skipped";
    }

    public static List<string> VanillaLoadOrder(string dataFolder, string? pluginsTxt = null, Action<string>? warn = null)
    {
        var listPath = pluginsTxt ?? DefaultPluginsTxt();
        bool found = File.Exists(listPath);
        IReadOnlyList<PluginListEntry> listed =
            found ? LoadOrderFiles.ReadPluginList(listPath) : Array.Empty<PluginListEntry>();
        var names = listed.Select(l => l.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var active = listed.Where(l => l.Active).Select(l => l.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (!found)
            warn?.Invoke($"{listPath} not found; only the base masters and Creation Club plugins load");
        else if (active.Count == 0)
            warn?.Invoke($"{listPath} marks no plugin active (no line starts with '*'); only the base masters and Creation Club plugins load");

        var dataFiles = new Lazy<IReadOnlyList<string>>(() => LoadOrderFiles.DataPluginFiles(dataFolder));
        foreach (var name in active.Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !File.Exists(Path.Combine(dataFolder, n))))
        {
            if (ActivePluginWarning(name, listPath, dataFolder, dataFiles.Value) is { } message)
                warn?.Invoke(message);
        }

        return ImplicitMasters
            .Concat(CreationClubPlugins(dataFolder, names))
            .Concat(active)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => File.Exists(Path.Combine(dataFolder, n)))
            .ToList();
    }

    public static Mo2PluginResolution ResolveMo2Plugins(
        string instancePath,
        string profile,
        string gameDataFolder,
        Action<string>? warn = null)
    {
        var instance = LoadOrderFiles.ReadMo2Instance(instancePath);
        var pluginsTxt = Path.Combine(instance.ProfilesDir, profile, "plugins.txt");
        if (!File.Exists(pluginsTxt))
            throw new FileNotFoundException($"plugins.txt not found for profile '{profile}'", pluginsTxt);

        var loaded = LoadOrderFiles.ReadMo2Profile(instancePath, profile);
        var modsHighToLow = loaded.ModsHighToLow.Where(m => m.Enabled && !m.IsSeparator).Select(m => m.Name).ToList();
        var active = loaded.Plugins.Where(p => p.Active && !string.IsNullOrWhiteSpace(p.Name)).Select(p => p.Name).ToList();
        var listed = new HashSet<string>(
            loaded.Plugins.Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);

        var implicitPlugins = ImplicitMasters
            .Concat(CreationClubPlugins(gameDataFolder, active).Where(c => !listed.Contains(c)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var loadOrder = implicitPlugins.Concat(active).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in LoadOrderFiles.ReadMo2PluginPaths(instancePath, profile))
            resolved[name] = path;

        var missing = loadOrder.Where(n => !resolved.ContainsKey(n)).ToList();
        if (warn != null)
        {
            foreach (var name in missing)
                warn($"{name} could not be resolved in MO2 profile '{profile}'; it is skipped");
        }

        return new Mo2PluginResolution(loadOrder, resolved, missing, modsHighToLow);
    }

    public static List<string> ResolvePluginPaths(
        bool isMo2,
        string? mo2Path,
        string? profile,
        string dataFolder,
        string? pluginsTxt = null,
        Action<string>? vanillaWarn = null,
        Action<string>? mo2Warn = null)
    {
        if (!isMo2)
        {
            return VanillaLoadOrder(dataFolder, pluginsTxt, vanillaWarn)
                .Select(name => Path.Combine(dataFolder, name))
                .ToList();
        }
        var resolution = ResolveMo2Plugins(mo2Path!, profile!, dataFolder, mo2Warn);
        return resolution.LoadOrder.Where(resolution.Resolved.ContainsKey).Select(name => resolution.Resolved[name]).ToList();
    }

    public static TEnv LoadSkippingBadPlugins<TEnv>(
        IReadOnlyList<string> paths,
        Func<IReadOnlyList<string>, TEnv> load,
        List<string> skipped)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(skipped);

        var order = paths.ToList();
        while (true)
        {
            try { return load(order); }
            catch (RadicleException e)
            {
                var bad = order.FindIndex(p => e.Message.Contains(p, StringComparison.OrdinalIgnoreCase));
                if (bad < 0) throw;
                skipped.Add($"{Path.GetFileName(order[bad])}: {e.Message}");
                order.RemoveAt(bad);
            }
        }
    }

    public static TEnv RequireGameMaster<TEnv>(
        TEnv env,
        IEnumerable<string> pluginFilenames,
        IReadOnlyList<string> skipped,
        string error)
        where TEnv : IDisposable
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(pluginFilenames);
        ArgumentNullException.ThrowIfNull(skipped);
        if (pluginFilenames.Any(name => name.Equals("Fallout4.esm", StringComparison.OrdinalIgnoreCase)))
            return env;
        var reason = skipped.FirstOrDefault(s => s.StartsWith("Fallout4.esm: ", StringComparison.OrdinalIgnoreCase));
        env.Dispose();
        throw new InvalidOperationException(reason == null ? error : $"{error} {reason}");
    }

    public static bool TryParseFormKey(string text, out FormKey key)
    {
        key = default;
        var colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1
            || !uint.TryParse(text.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
            return false;
        key = new FormKey(text[(colon + 1)..], id);
        return true;
    }
}
