using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Core.Mcm;
using OpenCommonwealth.Core.Mods;

namespace OpenCommonwealth.Services.Ui.Service;

public sealed record DiskModSource(
    string GameDataDir,
    IReadOnlyList<string> DataRoots,
    string PluginsTxtPath,
    string OverridesPath,
    string ProfilesPath,
    string OutputDir);

public static class DiskServiceBackends
{
    public static ServiceBackends Create(DiskModSource source, ModCompatibilityCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var mods = new DiskModLibrary(source, catalog);
        var content = new DiskContentLibrary(source, mods);
        var profiles = new DiskProfileStore(source.ProfilesPath);
        var setup = new DiskSetupSteps(source);
        return new ServiceBackends(mods, content, profiles, setup);
    }
}

public sealed class DiskModLibrary : IModLibrary
{
    private readonly DiskModSource _source;
    private readonly ModCompatibilityCatalog _catalog;

    public DiskModLibrary(DiskModSource source, ModCompatibilityCatalog? catalog = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _catalog = catalog ?? ModCompatibilityCatalog.Default;
    }

    public IReadOnlyList<ModEntry> Load()
    {
        var roots = EffectiveRoots();
        var resolvedFiles = PluginListFile.ResolvePluginFilesLowToHigh(roots);
        var listed = PluginListFile.ReadPluginsTxt(_source.PluginsTxtPath);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<(string Name, bool Enabled)>();

        foreach (var master in PluginListFile.ImplicitBaseMasters)
        {
            if (resolvedFiles.ContainsKey(master) && seen.Add(master))
                ordered.Add((master, true));
        }

        var listedNames = new HashSet<string>(listed.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var fileName in resolvedFiles.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (listedNames.Contains(fileName)) continue;
            var isCc = fileName.StartsWith("cc", StringComparison.OrdinalIgnoreCase)
                && (fileName.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)
                    || fileName.EndsWith(".esm", StringComparison.OrdinalIgnoreCase));
            if (isCc && seen.Add(fileName))
                ordered.Add((fileName, true));
        }

        foreach (var item in listed)
        {
            if (seen.Add(item.Name))
                ordered.Add((item.Name, item.Active));
        }

        foreach (var fileName in resolvedFiles.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Add(fileName))
                ordered.Add((fileName, false));
        }

        var overrides = ModCompatibilityOverrideStore.Load(_source.OverridesPath);
        var enabledNames = ordered.Where(o => o.Enabled || PluginListFile.IsMandatoryMaster(o.Name)).Select(o => o.Name).ToList();
        var filterResult = roots.Count > 0
            ? ModCompatibilityFilter.Filter(roots, enabledNames, resolvedFiles, _source.GameDataDir, _catalog, overrides)
            : new ModCompatibilityFilterResult(Array.Empty<string>(), enabledNames, resolvedFiles, Array.Empty<string>(), ModCompatibilityReport.Empty);

        var suppressedByPlugin = filterResult.Report.SuppressedPlugins
            .ToDictionary(p => p.PluginName, StringComparer.OrdinalIgnoreCase);
        var dllWarningsByRoot = filterResult.Report.UnsupportedDlls
            .GroupBy(d => NormalizeDir(d.RootPath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var entries = new List<ModEntry>(ordered.Count);
        foreach (var (name, enabled) in ordered)
        {
            var exists = resolvedFiles.TryGetValue(name, out var fullPath);
            var header = exists ? PluginHeaderReader.Read(fullPath!) : PluginHeaderInfo.Failed("File not found.");
            var kind = ToModKind(PluginHeaderReader.KindOf(name, header));
            var mandatory = PluginListFile.IsMandatoryMaster(name);

            var compatState = ModCompatState.Normal;
            var compatReason = string.Empty;
            var compatOverridden = overrides.TryGetOverride(name, out _);

            if (suppressedByPlugin.TryGetValue(name, out var sup))
            {
                compatState = ModCompatState.SuppressedRedundant;
                compatReason = sup.Reason;
                compatOverridden = compatOverridden || sup.Overridden;
            }
            else if (LegacyMcmSuppression.IsLegacyMcmPlugin(name))
            {
                compatState = ModCompatState.EmulatedBuiltIn;
                compatReason = "Garden Engine includes a built-in Mod Configuration Menu; legacy MCM is suppressed.";
            }
            else if (exists && Path.GetDirectoryName(fullPath!) is { } pluginDir
                && dllWarningsByRoot.TryGetValue(NormalizeDir(pluginDir), out var dlls))
            {
                compatState = ModCompatState.UnsupportedDll;
                compatReason = dlls[0].Warning;
            }

            entries.Add(new ModEntry(
                FileName: name,
                Kind: kind,
                Enabled: mandatory || enabled,
                Path: exists ? fullPath! : string.Empty,
                Masters: header.Masters,
                RecordCount: header.RecordCount,
                Mandatory: mandatory,
                Missing: !exists,
                Error: exists ? header.Error : string.Empty,
                CompatState: compatState,
                CompatReason: compatReason,
                CompatOverridden: compatOverridden));
        }

        return entries;
    }

    public IReadOnlyList<ModProblem> Validate(IReadOnlyList<ModEntry> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var problems = new List<ModProblem>();
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < order.Count; i++)
            indexByName[order[i].FileName] = i;

        for (var i = 0; i < order.Count; i++)
        {
            var entry = order[i];
            if (!entry.Enabled) continue;

            if (entry.Missing)
                problems.Add(new ModProblem(entry.FileName, ProblemSeverity.Error, entry.FileName + " is enabled but the file is missing."));
            else if (entry.Error.Length > 0)
                problems.Add(new ModProblem(entry.FileName, ProblemSeverity.Error, entry.FileName + " cannot be read: " + entry.Error));

            foreach (var master in entry.Masters)
            {
                if (!indexByName.TryGetValue(master, out var at) || !order[at].Enabled)
                    problems.Add(new ModProblem(entry.FileName, ProblemSeverity.Error, entry.FileName + " needs " + master + " enabled."));
                else if (at > i)
                    problems.Add(new ModProblem(entry.FileName, ProblemSeverity.Error, entry.FileName + " loads before its master " + master + "."));
            }

            if (entry.CompatState == ModCompatState.UnsupportedDll && entry.CompatReason.Length > 0)
                problems.Add(new ModProblem(entry.FileName, ProblemSeverity.Warning, entry.CompatReason));
        }

        return problems;
    }

    public ServiceResult Apply(IReadOnlyList<ModEntry> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (string.IsNullOrWhiteSpace(_source.PluginsTxtPath))
            return ServiceResult.Fail("No plugins.txt path is configured.");

        try
        {
            var items = order.Select(e => new PluginListItem(e.FileName, e.Enabled)).ToList();
            PluginListFile.WritePluginsTxt(_source.PluginsTxtPath, items);
            return ServiceResult.Success("Saved load order to " + _source.PluginsTxtPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ServiceResult.Fail(ex.Message);
        }
    }

    public ServiceResult ToggleCompatOverride(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return ServiceResult.Fail("No plugin selected.");
        if (PluginListFile.IsMandatoryMaster(fileName))
            return ServiceResult.Fail(fileName + " is required and cannot be overridden.");

        var current = Load().FirstOrDefault(e => e.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        var store = ModCompatibilityOverrideStore.Load(_source.OverridesPath);
        string message;
        if (store.TryGetOverride(fileName, out _))
        {
            store.RemoveOverride(fileName);
            message = "Cleared compatibility override for " + fileName + ".";
        }
        else if (current?.CompatState == ModCompatState.SuppressedRedundant)
        {
            store.SetOverride(fileName, ModCompatibilityOverrideAction.ForceAllow, "Allowed by user in in-game Mod Manager.");
            message = "Override set: forcing " + fileName + " to load on next start.";
        }
        else
        {
            store.SetOverride(fileName, ModCompatibilityOverrideAction.ForceSuppress, "Suppressed by user in in-game Mod Manager.");
            message = "Override set: suppressing " + fileName + " on next start.";
        }

        try
        {
            store.Save(_source.OverridesPath);
            return ServiceResult.Success(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ServiceResult.Fail("Could not save override: " + ex.Message);
        }
    }

    private IReadOnlyList<string> EffectiveRoots()
    {
        if (_source.DataRoots.Count > 0)
            return _source.DataRoots;
        return !string.IsNullOrWhiteSpace(_source.GameDataDir) && Directory.Exists(_source.GameDataDir)
            ? new[] { _source.GameDataDir }
            : Array.Empty<string>();
    }

    private static ModKind ToModKind(PluginFileKind kind) => kind switch
    {
        PluginFileKind.Master => ModKind.Master,
        PluginFileKind.Light => ModKind.Light,
        _ => ModKind.Plugin,
    };

    private static string NormalizeDir(string path) =>
        Path.TrimEndingDirectorySeparator(path.Trim());
}

public sealed class DiskContentLibrary : IContentLibrary
{
    private readonly DiskModSource _source;
    private readonly DiskModLibrary _mods;

    public DiskContentLibrary(DiskModSource source, DiskModLibrary mods)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _mods = mods ?? throw new ArgumentNullException(nameof(mods));
    }

    public IReadOnlyList<ContentItem> Load()
    {
        var entries = _mods.Load();
        var items = new List<ContentItem>(entries.Count);

        foreach (var entry in entries)
        {
            var header = !entry.Missing ? PluginHeaderReader.Read(entry.Path) : PluginHeaderInfo.Failed("File not found.");
            var isCc = entry.FileName.StartsWith("cc", StringComparison.OrdinalIgnoreCase)
                && (entry.Kind == ModKind.Light || entry.Kind == ModKind.Master);
            var files = CollectAssociatedFiles(entry.Path, entry.FileName);

            items.Add(new ContentItem(
                FileName: entry.FileName,
                Type: isCc ? ContentType.CreationClub : ContentType.Installed,
                Enabled: entry.Enabled,
                Author: header.Author,
                Description: header.Description,
                Files: files,
                Error: entry.Error));
        }

        return items;
    }

    private static IReadOnlyList<ContentFile> CollectAssociatedFiles(string pluginPath, string fileName)
    {
        if (string.IsNullOrWhiteSpace(pluginPath) || !File.Exists(pluginPath))
            return Array.Empty<ContentFile>();

        var files = new List<ContentFile>();
        try
        {
            files.Add(new ContentFile(pluginPath, new FileInfo(pluginPath).Length));
            var dir = Path.GetDirectoryName(pluginPath);
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !string.IsNullOrWhiteSpace(stem))
            {
                foreach (var ba2 in Directory.EnumerateFiles(dir, "*.ba2"))
                {
                    var name = Path.GetFileName(ba2);
                    if (name.Equals(stem + ".ba2", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith(stem + " - ", StringComparison.OrdinalIgnoreCase))
                    {
                        files.Add(new ContentFile(ba2, new FileInfo(ba2).Length));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }

        return files;
    }
}

public sealed class DiskProfileStore : IProfileStore
{
    private const string DefaultId = "default";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private StoredProfiles _state;

    public DiskProfileStore(string path)
    {
        _path = string.IsNullOrWhiteSpace(path) ? SharedModPaths.ProfilesFile : path;
        _state = LoadState();
    }

    public string ActiveId => _state.ActiveId;

    public IReadOnlyList<ProfileInfo> List() => _state.Live.ToList();

    public IReadOnlyList<ProfileInfo> Deleted() => _state.Deleted.ToList();

    public ProfileResult Create(string name)
    {
        if (ProfileNames.Check(name) is { } error)
            return new ProfileResult(false, error);

        var profile = new ProfileInfo("p" + _state.NextId++, ProfileNames.Normalize(name));
        _state.Live.Add(profile);
        var save = SaveState();
        if (!save.Ok)
        {
            _state.Live.Remove(profile);
            return new ProfileResult(false, save.Message);
        }

        return new ProfileResult(true, "Created.", profile);
    }

    public ServiceResult Rename(string id, string name)
    {
        if (ProfileNames.Check(name) is { } error)
            return ServiceResult.Fail(error);

        var idx = _state.Live.FindIndex(p => p.Id == id);
        if (idx < 0) return ServiceResult.Fail("That profile no longer exists.");
        var prev = _state.Live[idx];
        _state.Live[idx] = prev with { Name = ProfileNames.Normalize(name) };
        var save = SaveState();
        if (!save.Ok) _state.Live[idx] = prev;
        return save;
    }

    public ServiceResult Delete(string id)
    {
        var profile = _state.Live.FirstOrDefault(p => p.Id == id);
        if (profile is null) return ServiceResult.Fail("That profile no longer exists.");
        if (profile.IsDefault || id == _state.ActiveId)
            return ServiceResult.Fail("The default and active profiles cannot be deleted.");

        _state.Live.Remove(profile);
        _state.Deleted.Add(profile);
        var save = SaveState();
        if (!save.Ok)
        {
            _state.Deleted.Remove(profile);
            _state.Live.Add(profile);
        }

        return save;
    }

    public ServiceResult Restore(string id)
    {
        var profile = _state.Deleted.FirstOrDefault(p => p.Id == id);
        if (profile is null) return ServiceResult.Fail("That profile is not in Deleted.");

        _state.Deleted.Remove(profile);
        _state.Live.Add(profile);
        var save = SaveState();
        if (!save.Ok)
        {
            _state.Live.Remove(profile);
            _state.Deleted.Add(profile);
        }

        return save;
    }

    public ServiceResult Choose(string id)
    {
        if (_state.Live.All(p => p.Id != id))
            return ServiceResult.Fail("That profile no longer exists.");

        var prev = _state.ActiveId;
        _state.ActiveId = id;
        var save = SaveState();
        if (!save.Ok) _state.ActiveId = prev;
        return save;
    }

    private StoredProfiles LoadState()
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<StoredProfiles>(File.ReadAllText(_path), JsonOptions);
                if (loaded is not null && loaded.Live.Count > 0)
                {
                    if (loaded.Live.All(p => p.Id != loaded.ActiveId))
                        loaded.ActiveId = loaded.Live[0].Id;
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }

        return new StoredProfiles
        {
            ActiveId = DefaultId,
            NextId = 1,
            Live = new List<ProfileInfo> { new(DefaultId, "Default", true) },
            Deleted = new List<ProfileInfo>(),
        };
    }

    private ServiceResult SaveState()
    {
        try
        {
            var fullPath = Path.GetFullPath(_path);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var temp = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_state, JsonOptions));
            File.Move(temp, fullPath, overwrite: true);
            return ServiceResult.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ServiceResult.Fail("The profile data could not be written: " + ex.Message);
        }
    }

    private sealed class StoredProfiles
    {
        public string ActiveId { get; set; } = DefaultId;
        public int NextId { get; set; } = 1;
        public List<ProfileInfo> Live { get; set; } = new();
        public List<ProfileInfo> Deleted { get; set; } = new();
    }
}

public sealed class DiskSetupSteps : ISetupSteps
{
    public const string DataStep = "data";
    public const string OutputStep = "output";
    public const string VerifyStep = "verify";

    private readonly DiskModSource _source;
    private readonly SetupStepInfo[] _steps =
    [
        new(DataStep, "Fallout 4 Data folder", "Folder containing Fallout4.esm and game archives. Edit the path if not auto-detected.", Editable: true),
        new(OutputStep, "Converted cache folder", "Where converted assets and source metadata are stored.", Editable: true),
        new(VerifyStep, "Verify install & modlist", "Checks Fallout4.esm, plugins.txt, and converted cache readiness.", Runs: true),
    ];

    public DiskSetupSteps(DiskModSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        IsComplete = HasConvertedMarker(source.OutputDir) && File.Exists(Path.Combine(source.GameDataDir, "Fallout4.esm"));
    }

    public IReadOnlyList<SetupStepInfo> Steps => _steps;

    public bool IsComplete { get; private set; }

    public string Detect(string stepId) => stepId switch
    {
        DataStep => _source.GameDataDir,
        OutputStep => _source.OutputDir,
        _ => string.Empty,
    };

    public SetupValidation Validate(string stepId, string value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return stepId switch
        {
            DataStep => Directory.Exists(trimmed) && File.Exists(Path.Combine(trimmed, "Fallout4.esm"))
                ? new SetupValidation(true, "Fallout4.esm found.")
                : new SetupValidation(false, "Folder must exist and contain Fallout4.esm."),
            OutputStep => trimmed.Length > 0
                ? new SetupValidation(true, "Output folder is usable.")
                : new SetupValidation(false, "Enter an output folder."),
            _ => new SetupValidation(true, string.Empty),
        };
    }

    public ISetupRun? Start(string stepId, string value)
    {
        if (stepId != VerifyStep) return null;
        return new VerifyRun(_source);
    }

    public ServiceResult MarkComplete()
    {
        IsComplete = true;
        return ServiceResult.Success();
    }

    private static bool HasConvertedMarker(string dir) =>
        !string.IsNullOrWhiteSpace(dir)
        && (File.Exists(Path.Combine(dir, "source.json")) || File.Exists(Path.Combine(dir, "converted_source.json")));

    private sealed class VerifyRun : ISetupRun
    {
        private readonly (string Label, Func<SetupItemResult> Check)[] _checks;
        private readonly List<SetupItemResult> _results = new();
        private int _index;

        public VerifyRun(DiskModSource source)
        {
            _checks =
            [
                ("Fallout4.esm", () => File.Exists(Path.Combine(source.GameDataDir, "Fallout4.esm"))
                    ? new SetupItemResult("Fallout4.esm", SetupItemState.Written, "Verified")
                    : new SetupItemResult("Fallout4.esm", SetupItemState.Error, "Missing from Data folder")),
                ("plugins.txt", () => File.Exists(source.PluginsTxtPath)
                    ? new SetupItemResult("plugins.txt", SetupItemState.Written, $"{PluginListFile.ReadPluginsTxt(source.PluginsTxtPath).Count} listed")
                    : new SetupItemResult("plugins.txt", SetupItemState.Skipped, "Not present (vanilla masters will load)")),
                ("Converted cache", () => HasConvertedMarker(source.OutputDir)
                    ? new SetupItemResult("Converted cache", SetupItemState.Written, "Converted assets ready")
                    : new SetupItemResult("Converted cache", SetupItemState.Skipped, "Run Convert & Play from GardenPlay launcher to convert assets")),
            ];
            Progress = new SetupProgress("Verifying setup", 0, 1, 0, _checks.Length, string.Empty);
        }

        public SetupProgress Progress { get; private set; }
        public bool Finished { get; private set; }
        public bool Cancelled { get; private set; }
        public IReadOnlyList<SetupItemResult> Results => _results;

        public bool Advance()
        {
            if (Finished) return false;
            if (Cancelled)
            {
                Finished = true;
                return false;
            }

            var (label, check) = _checks[_index];
            _results.Add(check());
            _index++;
            Progress = new SetupProgress("Verifying setup", 0, 1, _index, _checks.Length, label);
            if (_index >= _checks.Length)
                Finished = true;
            return !Finished;
        }

        public void Cancel()
        {
            if (!Finished) Cancelled = true;
        }
    }
}
