using Radicle.Interop;
using OfficialTable = Radicle.Interop.Native.OfficialTable;
using PluginKind = Radicle.Interop.Native.PluginKind;
using FieldKind = Radicle.Interop.Native.FieldKind;

namespace OpenCommonwealth.Editor;

public sealed record EditorLoadOrder(IReadOnlyList<string> Paths, IReadOnlyList<string> Problems, string NewPluginFolder, IReadOnlyList<string>? Unlisted = null, string? Appended = null);

public sealed class SaveRefusedException(IReadOnlyList<CheckFinding> errors)
    : Exception(FormatMessage(errors))
{
    public IReadOnlyList<CheckFinding> Errors { get; } = errors;

    private static string FormatMessage(IReadOnlyList<CheckFinding> errors)
    {
        var sb = new System.Text.StringBuilder("Radicle validation refused the save: ");
        for (var i = 0; i < errors.Count; i++)
        {
            if (i > 0) sb.Append("; ");
            var e = errors[i];
            sb.Append(e.Record).Append(' ').Append(e.Code).Append(": ").Append(e.Message);
        }
        return sb.ToString();
    }
}

public sealed record BrowserRow(FormKey Key, string EditorId, string Plugin, IReadOnlyList<string> OverriddenBy);

public sealed record BrowserPage(IReadOnlyList<BrowserRow> Rows, bool Truncated);

public sealed class EditorRadicleGateway : IDisposable
{
    private const string TypePath = @"GLOB\Type";
    private const string ValuePath = @"GLOB\Value";

    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly List<SetValue> _done = new();
    private readonly Stack<SetValue> _undone = new();
    private readonly HashSet<(string File, FormKey Key)> _touched = new();
    private readonly Dictionary<(string File, FormKey Key, string Path), string> _links = new();
    private readonly HashSet<(FormKey Key, string Path)> _written = new();
    private readonly HashSet<(string File, FormKey Key)> _saved = new();
    private RadicleEnvironment? _session;
    private IReadOnlyList<GlobalRow> _winners = Array.Empty<GlobalRow>();
    private IReadOnlyList<string> _order = Array.Empty<string>();
    private Task<(RadicleEnvironment Session, IReadOnlyList<GlobalRow> Winners)>? _loading;
    private IReadOnlyList<string> _loadingOrder = Array.Empty<string>();
    private IReadOnlyList<string> _unlisted = Array.Empty<string>();
    private IReadOnlyList<string> _loadingUnlisted = Array.Empty<string>();
    private string? _appended;
    private string? _loadingAppended;
    private Task<IReadOnlyList<CheckFinding>>? _saving;
    private DirectoryInfo? _savingFolder;
    private PluginFile? _plugin;
    private string? _pluginPath;
    private int _savedAt;
    private bool _disposed;

    public event Action? Changed;

    public bool IsLoading => _loading is not null;

    public bool IsSaving => _saving is not null;

    public bool IsLoaded => _session is not null;

    public string? ActivePlugin => _pluginPath is null ? null : Path.GetFileName(_pluginPath);

    public bool IsDirty => _done.Count != _savedAt;

    public string? AppendedPlugin => _appended;

    public int LoadOrderCount => (_session?.Plugins.Count ?? 0) - (_appended is null ? 0 : 1);

    public bool ActivePluginIsAppended => _session is not null && ActivePlugin is not null
        && (_session.FindPlugin(ActivePlugin) is null || ActivePlugin.Equals(_appended, StringComparison.OrdinalIgnoreCase));

    public string Summary(int problems)
    {
        if (IsLoading) return "Loading...";
        if (!IsLoaded) return "No data loaded";
        if (IsSaving) return $"Saving {ActivePlugin}...";
        var text = LoadOrderCount == 1 ? "1 plugin" : $"{LoadOrderCount} plugins";
        if (_appended is not null) text += $" + {_appended}";
        if (problems > 0) text += problems == 1 ? ", 1 problem" : $", {problems} problems";
        return IsDirty ? text + ", unsaved edits" : text;
    }

    public static EditorLoadOrder FromDataFolder(string dataFolder) =>
        FromDataFolder(dataFolder,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fallout4", "plugins.txt"),
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataFolder).TrimEnd('\\', '/')) ?? dataFolder, "Fallout4.ccc"));

    public static EditorLoadOrder FromDataFolder(string dataFolder, string? pluginList, string? cccFile)
    {
        var assembled = LoadOrderFiles.Assemble(dataFolder, Existing(pluginList), Existing(cccFile), OfficialTable.OgNg);
        var catalog = Existing(cccFile) is { } ccc
            ? new HashSet<string>(LoadOrderFiles.ReadCcc(ccc), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        for (var i = 0; i < assembled.Findings.Count; i++)
        {
            var f = assembled.Findings[i];
            if (!(f.Code == "missing_file" && catalog.Contains(f.Plugin)))
                problems.Add($"{f.Plugin}: {f.Detail}");
        }
        if (assembled.Failed) throw new InvalidOperationException("Could not assemble the load order: " + string.Join("; ", problems));
        var paths = new List<string>(assembled.Entries.Count);
        for (var i = 0; i < assembled.Entries.Count; i++)
        {
            var e = assembled.Entries[i];
            if (e.Checked) paths.Add(Path.Combine(dataFolder, e.Name));
        }
        if (paths.Count == 0) throw new InvalidOperationException($"No plugins found in {dataFolder}.");
        return new EditorLoadOrder(paths, problems, dataFolder, Unlisted(dataFolder, assembled.Entries));
    }

    public static EditorLoadOrder FromMo2(string instanceFolder, string? profile)
    {
        var instance = LoadOrderFiles.ReadMo2Instance(instanceFolder);
        var located = new Dictionary<string, string>(LoadOrderFiles.ReadMo2PluginPaths(instanceFolder, profile), StringComparer.OrdinalIgnoreCase);
        var names = CollectMo2PluginNames(instanceFolder, profile, instance);
        var paths = new List<string>(names.Count);
        var problems = new List<string>();
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            var path = located.TryGetValue(name, out var found) ? found : Path.Combine(instance.DataDir, name);
            if (File.Exists(path)) paths.Add(path);
            else problems.Add($"{name}: active in the profile but not found");
        }
        if (paths.Count == 0) throw new InvalidOperationException($"No plugins found for the MO2 profile in {instanceFolder}.");
        var unlisted = Directory.Exists(instance.OverwriteDir)
            ? Unlisted(instance.OverwriteDir, LoadOrderFiles.Assemble(instance.OverwriteDir,
                Existing(Path.Combine(instance.ProfilesDir, profile ?? instance.SelectedProfile, "plugins.txt")), null, OfficialTable.OgNg).Entries)
            : [];
        return new EditorLoadOrder(paths, problems, instance.OverwriteDir, unlisted);
    }

    private static List<string> CollectMo2PluginNames(string instanceFolder, string? profile, Mo2Instance instance)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddIfInData(string name)
        {
            if (File.Exists(Path.Combine(instance.DataDir, name)) && seen.Add(name)) names.Add(name);
        }
        AddIfInData("Fallout4.esm");
        foreach (var official in LoadOrderFiles.OfficialPlugins(OfficialTable.OgNg)) AddIfInData(official);
        var ccc = Path.Combine(instance.GamePath, "Fallout4.ccc");
        if (File.Exists(ccc))
            foreach (var entry in LoadOrderFiles.ReadCcc(ccc)) AddIfInData(entry);
        foreach (var p in LoadOrderFiles.ReadMo2Profile(instanceFolder, profile).Plugins)
            if (p.Active && seen.Add(p.Name)) names.Add(p.Name);
        return names;
    }

    public static EditorLoadOrder Appending(EditorLoadOrder order, string filename)
    {
        string? path = null;
        if (order.Unlisted is not null)
        {
            for (var i = 0; i < order.Unlisted.Count; i++)
            {
                if (Path.GetFileName(order.Unlisted[i]).Equals(filename, StringComparison.OrdinalIgnoreCase))
                {
                    path = order.Unlisted[i];
                    break;
                }
            }
        }
        if (path is null) throw new InvalidOperationException($"{filename} is not a plugin outside the load order.");
        var loaded = new HashSet<string>(order.Paths.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < order.Paths.Count; i++) loaded.Add(Path.GetFileName(order.Paths[i]));
        using (var plugin = PluginFile.Read(path))
        {
            var missing = new List<string>();
            for (var i = 0; i < plugin.Masters.Count; i++)
                if (!loaded.Contains(plugin.Masters[i])) missing.Add(plugin.Masters[i]);
            if (missing.Count > 0) throw new InvalidOperationException($"{filename} needs {string.Join(", ", missing)}, which the load order doesn't load.");
        }
        var nextPaths = new List<string>(order.Paths.Count + 1);
        nextPaths.AddRange(order.Paths);
        nextPaths.Add(path);
        var nextUnlisted = new List<string>(order.Unlisted!.Count);
        for (var i = 0; i < order.Unlisted.Count; i++)
            if (order.Unlisted[i] != path) nextUnlisted.Add(order.Unlisted[i]);
        return order with { Paths = nextPaths, Unlisted = nextUnlisted, Appended = Path.GetFileName(path) };
    }

    public Task BeginLoad(EditorLoadOrder order)
    {
        Check();
        if (_loading is not null) throw new InvalidOperationException("A load order is already loading.");
        CheckNotSaving();
        if (IsDirty) throw new InvalidOperationException($"Save or undo the edits to {ActivePlugin} before loading again.");
        var paths = new List<string>(order.Paths);
        _loadingOrder = paths;
        _loadingUnlisted = order.Unlisted ?? [];
        _loadingAppended = order.Appended;
        _loading = Task.Run(() =>
        {
            var session = RadicleEnvironment.Load(paths);
            try
            {
                return (session, ReadWinners(session));
            }
            catch
            {
                session.Dispose();
                throw;
            }
        });
        Changed?.Invoke();
        return _loading.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    public void FinishLoad()
    {
        Check();
        var loading = _loading ?? throw new InvalidOperationException("Nothing is loading.");
        if (!loading.IsCompleted) throw new InvalidOperationException("The load order is still loading.");
        _loading = null;
        try
        {
            var (session, winners) = loading.GetAwaiter().GetResult();
            Replace(null, null);
            _touched.Clear();
            _links.Clear();
            _saved.Clear();
            _session?.Dispose();
            _session = session;
            _winners = winners;
            _order = _loadingOrder;
            _unlisted = _loadingUnlisted;
            _appended = _loadingAppended;
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    public IReadOnlyList<string> EditablePlugins()
    {
        CheckIdle();
        var plugins = Session.Plugins;
        var result = new List<string>(plugins.Count);
        for (var i = 0; i < plugins.Count; i++)
            if (Refusal(plugins[i]) is null) result.Add(plugins[i].Filename);
        return result;
    }

    public IReadOnlyList<string> UnlistedPlugins()
    {
        CheckIdle();
        var result = new List<string>(_unlisted.Count);
        for (var i = 0; i < _unlisted.Count; i++)
        {
            var name = Path.GetFileName(_unlisted[i]);
            if (name is not null && Session.FindPlugin(name) is null) result.Add(name);
        }
        return result;
    }

    public void SelectActivePlugin(string filename)
    {
        CheckIdle();
        CheckNotSaving();
        CheckNotAppendedFor(filename);
        PluginInfo? info = null;
        var plugins = Session.Plugins;
        for (var i = 0; i < plugins.Count; i++)
        {
            if (plugins[i].Filename.Equals(filename, StringComparison.OrdinalIgnoreCase))
            {
                info = plugins[i];
                break;
            }
        }
        if (info is null) throw new InvalidOperationException($"{filename} is not in the loaded load order.");
        if (Refusal(info) is { } refusal) throw new InvalidOperationException(refusal);
        Replace(PluginFile.Read(info.Path), info.Path);
        Changed?.Invoke();
    }

    public void CreateActivePlugin(string path)
    {
        CheckIdle();
        CheckNotSaving();
        var name = Path.GetFileName(path);
        CheckNotAppendedFor(name);
        CheckNewPlugin(path);
        if (Session.FindPlugin(name) is not null) throw new InvalidOperationException($"{name} already exists.");
        var plugin = PluginFile.Create(name);
        if (Path.GetExtension(name).Equals(".esl", StringComparison.OrdinalIgnoreCase)) plugin.SetLightFlag(true);
        Replace(plugin, path);
        Changed?.Invoke();
    }

    public static void CheckNewPlugin(string path)
    {
        var name = Path.GetFileName(path);
        if (Path.GetExtension(name).ToLowerInvariant() is not (".esp" or ".esl")) throw new InvalidOperationException("A new plugin must be an .esp or .esl file.");
        if (File.Exists(path)) throw new InvalidOperationException($"{name} already exists in {Path.GetDirectoryName(path)}. Pick it as the active plugin, or choose another name.");
    }

    public IReadOnlyList<string> LoadedPlugins()
    {
        CheckIdle();
        return Session.Plugins.Select(p => p.Filename).ToList();
    }

    public static IReadOnlyList<string> RecordTypes()
    {
        var types = RecordFieldSchemaEx.Signatures().ToList();
        types.Sort(StringComparer.Ordinal);
        return types;
    }

    // shortcut: runs on the editor thread like every gateway call; a type with hundreds of thousands of records
    // (REFR) stalls the editor for a few seconds, so the limit caps it until the session can be searched off-thread.
    public BrowserPage Browse(string signature, string filter, string? plugin, int limit)
    {
        CheckIdle();
        var session = Session;
        var found = session.SearchRecords(new RecordSearchQuery(Text: filter.Length == 0 ? null : filter, Signatures: [signature], Limit: limit));
        var versions = new Dictionary<FormKey, (string EditorId, List<int> Plugins)>();
        foreach (var line in found.Rows)
        {
            var parts = line.Split('\t', 4);
            var key = ParseKey(parts[0]);
            var index = int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            if (!versions.TryGetValue(key, out var entry)) versions[key] = entry = ("", new List<int>());
            entry.Plugins.Add(index);
            if (parts[3].Length > 0) versions[key] = entry with { EditorId = parts[3] };
        }
        var rows = new List<BrowserRow>(versions.Count);
        foreach (var (key, (editorId, plugins)) in versions)
        {
            plugins.Sort();
            var names = plugins.Select(i => session.Plugins[i].Filename).ToList();
            var winner = _touched.Contains((_pluginPath ?? "", key)) ? ActivePlugin! : names[^1];
            if (plugin is not null && !winner.Equals(plugin, StringComparison.OrdinalIgnoreCase)) continue;
            rows.Add(new BrowserRow(key, editorId, winner, names.Where(n => !n.Equals(key.Plugin, StringComparison.OrdinalIgnoreCase)).ToList()));
        }
        return new BrowserPage(rows, found.Truncated);
    }

    private static FormKey ParseKey(string text)
    {
        var colon = text.IndexOf(':');
        return new FormKey(text[(colon + 1)..], uint.Parse(text.AsSpan(0, colon), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));
    }

    public IReadOnlyList<GlobalRow> Globals()
    {
        CheckIdle();
        _ = Session;
        var result = new List<GlobalRow>(_winners.Count);
        for (var i = 0; i < _winners.Count; i++) result.Add(Current(_winners[i]));
        return result;
    }

    public GlobalRow? Global(FormKey key)
    {
        CheckIdle();
        _ = Session;
        for (var i = 0; i < _winners.Count; i++)
            if (_winners[i].Key == key) return Current(_winners[i]);
        return null;
    }

    public string? MasterValue(FormKey key, string path = ValuePath)
    {
        CheckIdle();
        var session = Session;
        var active = ActivePlugin is { } name ? session.FindPlugin(name) : null;
        string? value = null;
        var best = -1;
        foreach (var version in session.Versions(key))
        {
            var index = session.Info(version).PluginIndex;
            if (index == active || index < best) continue;
            best = index;
            value = session.GetField(version, path);
        }
        return value;
    }

    private GlobalRow Current(GlobalRow row) =>
        _plugin is not null && _plugin.TryFieldText(row.Key, ValuePath, out var edited)
            ? row with { Value = edited, Plugin = ActivePlugin! }
            : row;

    public void SetGlobal(FormKey key, string value) => SetField(key, ValuePath, value);

    public IReadOnlyList<RecordField>? Fields(FormKey key)
    {
        CheckIdle();
        if (Shown(key) is not { } shown) return null;
        var signature = Session.Info(shown).Signature;
        var noCopy = WhyNoCopy(key);
        var result = new List<RecordField>();
        foreach (var e in RecordFieldSchemaEx.For(signature))
        {
            var shape = RecordField.ShapeOf(e);
            string? text = null, master = null, unreadable = null;
            if (shape != FieldShape.Other)
                try { text = Read(key, e.Path, shape == FieldShape.Link); }
                catch (RadicleException ex) { unreadable = $"Radicle can't read this field: {ex.Message}"; }
            if (text is not null)
                try { master = MasterValue(key, e.Path); }
                catch (RadicleException ex) { master = null; System.Diagnostics.Trace.TraceWarning($"Garden Engine Tools: {key} {e.Path} has no readable load-order value: {ex.Message}"); }
            var why = shape == FieldShape.Other ? "Lists, arrays and raw data can't be edited here yet."
                : e.Repeated ? "Repeated fields can't be edited here yet."
                : e.Localized ? "Translated texts can't be edited here yet."
                : unreadable ?? (text is null ? "This record doesn't have this field, and Radicle can't add it yet." : noCopy);
            var names = shape is FieldShape.Choice or FieldShape.Flags ? RecordFieldSchemaEx.Values(signature, e.Path) ?? [] : [];
            result.Add(new RecordField(e, names, text, master, why));
        }
        return result;
    }

    public void SetField(FormKey key, string path, string text)
    {
        CheckIdle();
        CheckNotSaving();
        var link = false;
        if (Shown(key) is { } shown)
            foreach (var e in RecordFieldSchemaEx.For(Session.Info(shown).Signature))
                if (e.Path == path) link = e.Kind == FieldKind.Formlink;
        var command = new SetValue(key, path, text, link);
        command.Apply(this);
        if (_savedAt > _done.Count) _savedAt = -1;
        _done.Add(command);
        _undone.Clear();
        Changed?.Invoke();
    }

    public void Undo()
    {
        CheckIdle();
        CheckNotSaving();
        if (_done.Count == 0) throw new InvalidOperationException("Nothing to undo.");
        var command = _done[^1];
        command.Revert(this);
        _done.RemoveAt(_done.Count - 1);
        _undone.Push(command);
        Changed?.Invoke();
    }

    public void Redo()
    {
        CheckIdle();
        CheckNotSaving();
        if (_undone.Count == 0) throw new InvalidOperationException("Nothing to redo.");
        var command = _undone.Peek();
        command.Apply(this);
        _undone.Pop();
        _done.Add(command);
        Changed?.Invoke();
    }

    public IReadOnlyList<CheckFinding> Save()
    {
        BeginSave();
        return FinishSave();
    }

    // The temp copy is written here; only the reload and CheckErrors run on the task, so the PluginFile stays on this thread.
    public Task BeginSave()
    {
        CheckIdle();
        CheckNotSaving();
        var plugin = Plugin;
        var name = ActivePlugin!;
        var folder = Directory.CreateTempSubdirectory("garden-engine-tools-");
        try
        {
            var copy = Path.Combine(folder.FullName, name);
            plugin.Write(copy);
            var order = new List<string>(_order.Count + 1);
            var replaced = false;
            for (var i = 0; i < _order.Count; i++)
            {
                if (Path.GetFileName(_order[i]).Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    order.Add(copy);
                    replaced = true;
                }
                else
                {
                    order.Add(_order[i]);
                }
            }
            if (!replaced) order.Add(copy);
            _saving = Task.Run<IReadOnlyList<CheckFinding>>(() =>
            {
                using var check = RadicleEnvironment.Load(order);
                return check.CheckErrors(name);
            });
            _savingFolder = folder;
        }
        catch
        {
            DeleteTemp(folder);
            throw;
        }
        Changed?.Invoke();
        return _saving.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    // Waits for the check if it is still running, then writes the real plugin unless Radicle reported errors.
    public IReadOnlyList<CheckFinding> FinishSave()
    {
        Check();
        var saving = _saving ?? throw new InvalidOperationException("Nothing is saving.");
        var folder = _savingFolder!;
        _saving = null;
        _savingFolder = null;
        try
        {
            var plugin = Plugin;
            var name = ActivePlugin!;
            var findings = saving.GetAwaiter().GetResult();
            var errors = new List<CheckFinding>();
            for (var i = 0; i < findings.Count; i++)
                if (findings[i].Severity == "error") errors.Add(findings[i]);
            if (errors.Count > 0) throw new SaveRefusedException(errors);
            plugin.Write(_pluginPath!);
            using (var written = PluginFile.Read(_pluginPath!))
            {
                foreach (var (key, path) in _written)
                {
                    var expected = plugin.TryFieldText(key, path, out var a) ? a : null;
                    var actual = written.TryFieldText(key, path, out var b) ? b : null;
                    if (expected != actual) throw new InvalidOperationException($"{name} was written, but {key} {path} reads back as '{actual}' instead of '{expected}'.");
                }
                _written.Clear();
                foreach (var command in _done) _saved.Add((_pluginPath!, command.Key));
            }
            _savedAt = _done.Count;
            return findings;
        }
        finally
        {
            DeleteTemp(folder);
            Changed?.Invoke();
        }
    }

    public string? WriteRecovery(string folder)
    {
        if (_disposed || _plugin is null || !IsDirty) return null;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, ActivePlugin!);
        _plugin.Write(path);
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _plugin?.Dispose();
        _session?.Dispose();
        _loading?.ContinueWith(t => t.Result.Session.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        if (_savingFolder is { } folder) _saving!.ContinueWith(_ => DeleteTemp(folder), TaskScheduler.Default);
    }

    // A temp folder left behind is harmless, so a failed delete is reported instead of failing the save.
    private static void DeleteTemp(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Garden Engine Tools: could not delete the save check's temp folder {folder.FullName}: {ex.Message}");
        }
    }

    private void CheckNotAppendedFor(string filename)
    {
        if (_appended is not null && !filename.Equals(_appended, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Load the load order without {_appended} first, so its records don't become masters of {filename}.");
    }

    private RadicleEnvironment Session => _session ?? throw new InvalidOperationException("Load a load order first.");

    private PluginFile Plugin => _plugin ?? throw new InvalidOperationException("Pick or create an active plugin first.");

    private void Check()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("EditorRadicleGateway must be used from the thread that created it.");
    }

    private void CheckIdle()
    {
        Check();
        if (_loading is not null) throw new InvalidOperationException("The load order is still loading.");
    }

    private void CheckNotSaving()
    {
        if (_saving is not null) throw new InvalidOperationException($"{ActivePlugin} is still saving. Wait until the save is done.");
    }

    private void Replace(PluginFile? plugin, string? path)
    {
        if (IsDirty) throw new InvalidOperationException($"Save or undo the edits to {ActivePlugin} first.");
        _plugin?.Dispose();
        _plugin = plugin;
        _pluginPath = path;
        _done.Clear();
        _undone.Clear();
        _written.Clear();
        _savedAt = 0;
    }

    private PluginMaster MasterOf(string name)
    {
        var index = Session.FindPlugin(name);
        var light = index is { } i ? Session.Plugins[i].Kind == PluginKind.Light : name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
        return new PluginMaster(name, light ? PluginKind.Light : PluginKind.Full);
    }

    private static string? Refusal(PluginInfo info) => Path.GetExtension(info.Filename).ToLowerInvariant() switch
    {
        ".esm" => $"{info.Filename} is a master file and can't be the active plugin.",
        ".esp" when info.MasterFlag => $"{info.Filename} has the master flag and can't be the active plugin.",
        _ => null,
    };

    private Record? Shown(FormKey key)
    {
        var session = Session;
        if (ActivePlugin is { } name && session.FindPlugin(name) is { } active)
            foreach (var version in session.Versions(key))
                if (session.Info(version).PluginIndex == active) return version;
        return session.Winner(key);
    }

    private bool HasOwnVersion(FormKey key)
    {
        if (_pluginPath is { } file && _touched.Contains((file, key))) return true;
        var session = Session;
        if (ActivePlugin is not { } name || session.FindPlugin(name) is not { } active) return false;
        foreach (var version in session.Versions(key))
            if (session.Info(version).PluginIndex == active) return true;
        return false;
    }

    public string? WhyNoCopy(FormKey key)
    {
        CheckIdle();
        if (HasOwnVersion(key) || Session.Winner(key) is not { } winner) return null;
        if (_saved.FirstOrDefault(t => t.Key == key && t.File != _pluginPath) is { File: { } changed })
            return $"{Path.GetFileName(changed)} has saved changes to this record since the load order was loaded. Load it again before copying the record into {ActivePlugin ?? "another plugin"}.";
        var info = Session.Info(winner);
        var source = Session.Plugins[info.PluginIndex];
        if (!source.Localized) return null;
        var texts = new List<string>();
        foreach (var e in RecordFieldSchemaEx.For(info.Signature))
        {
            if (e.Kind != FieldKind.String) continue;
            var name = e.Path[(e.Path.LastIndexOf('\\') + 1)..];
            try { if (Session.GetField(winner, e.Path) == "") texts.Add(name); }
            catch (RadicleException) { texts.Add(name); }
        }
        if (info.NameKind == Radicle.Interop.Native.NameKind.StringId && !texts.Contains("Name")) texts.Add("Name");
        return texts.Count == 0 ? null
            : $"{source.Filename} keeps this record's {string.Join(", ", texts)} in string tables, and Radicle can't copy those into {ActivePlugin ?? "another plugin"} yet.";
    }

    private string? Read(FormKey key, string path, bool link)
    {
        if (link && _pluginPath is { } file && _links.TryGetValue((file, key, path), out var edited)) return edited;
        if (!link && _plugin is not null && _plugin.TryFieldText(key, path, out var own)) return own;
        return Shown(key) is { } version ? Session.GetField(version, path) : null;
    }

    private bool Write(FormKey key, string path, string text, bool link)
    {
        if (!link) return Plugin.SetField(key, path, text);
        FormKey? target = text.Length == 0 ? null : TryParseKey(text) ?? throw new ArgumentException($"\"{text}\" is not a FormID: a hexadecimal ID, a colon and the file name of its plugin.");
        if (target is { } t && Session.Winner(t) is null) throw new KeyNotFoundException($"{t} is not in the load order.");
        if (!Plugin.SetFormLink(key, path, target)) return false;
        _links[(_pluginPath!, key, path)] = target?.ToString() ?? "";
        return true;
    }

    private static FormKey? TryParseKey(string text)
    {
        var colon = text.IndexOf(':');
        return colon > 0 && colon < text.Length - 1
            && uint.TryParse(text.AsSpan(0, colon), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id)
            ? new FormKey(text[(colon + 1)..], id)
            : null;
    }

    private static readonly string[] GlobalFieldPaths = [TypePath, ValuePath];

    private static IReadOnlyList<GlobalRow> ReadWinners(RadicleEnvironment session)
    {
        var rawFields = RecordFieldWinners.ReadFields(session, "GLOB", GlobalFieldPaths);
        var fields = new Dictionary<FormKey, IReadOnlyList<string?>>(rawFields.Count);
        for (var i = 0; i < rawFields.Count; i++) fields[rawFields[i].Key] = rawFields[i].Texts;
        var result = new List<GlobalRow>();
        foreach (var record in session.WinnersOf("GLOB"))
        {
            var info = session.Info(record);
            var texts = fields.GetValueOrDefault(info.FormKey);
            result.Add(new GlobalRow(info.FormKey, info.EditorId ?? "", TypeOf(texts?[0]), texts?[1] ?? "", session.Plugins[info.PluginIndex].Filename));
        }
        return result;
    }

    private static GlobalType TypeOf(string? code) => code switch
    {
        "115" => GlobalType.Short,
        "108" => GlobalType.Long,
        "102" => GlobalType.Float,
        "98" => GlobalType.Boolean,
        _ => GlobalType.Unknown,
    };

    private static List<string> Unlisted(string folder, IEnumerable<LoadOrderEntry> entries)
    {
        var result = new List<string>();
        foreach (var e in entries)
            if (!e.Checked && !e.MasterFlag && !e.Name.EndsWith(".esm", StringComparison.OrdinalIgnoreCase))
                result.Add(Path.Combine(folder, e.Name));
        return result;
    }

    private static string? Existing(string? path) => path is not null && File.Exists(path) ? path : null;

    private sealed class SetValue(FormKey key, string path, string value, bool link)
    {
        private string _old = "";
        private IReadOnlyList<string>? _mastersBeforeCopy;

        public FormKey Key => key;

        public void Apply(EditorRadicleGateway gateway)
        {
            var plugin = gateway.Plugin;
            _mastersBeforeCopy = null;
            if (!gateway.HasOwnVersion(key))
            {
                if (gateway.WhyNoCopy(key) is { } refusal) throw new InvalidOperationException(refusal);
                var winner = gateway.Session.Winner(key) ?? throw new KeyNotFoundException($"{key} is not in the load order.");
                _mastersBeforeCopy = plugin.Masters;
                plugin.CopyRecordVersion(gateway.Session, winner);
                plugin.SortMasters(gateway.Session);
            }
            try
            {
                _old = gateway.Read(key, path, link) ?? throw new KeyNotFoundException($"{key} has no {path} to set.");
                if (!gateway.Write(key, path, value, link)) throw new KeyNotFoundException($"{key} has no {path} to set.");
            }
            catch
            {
                Revert(gateway);
                throw;
            }
            gateway._touched.Add((gateway._pluginPath!, key));
            if (!link) gateway._written.Add((key, path));
        }

        public void Revert(EditorRadicleGateway gateway)
        {
            var plugin = gateway.Plugin;
            if (!link) gateway._written.Add((key, path));
            if (_mastersBeforeCopy is null)
            {
                gateway.Write(key, path, _old, link);
                return;
            }
            plugin.RemoveRecord(key);
            gateway._touched.Remove((gateway._pluginPath!, key));
            foreach (var entry in gateway._links.Keys.Where(k => k.File == gateway._pluginPath && k.Key == key).ToList()) gateway._links.Remove(entry);
            var remapped = new List<PluginMaster>(_mastersBeforeCopy.Count);
            for (var i = 0; i < _mastersBeforeCopy.Count; i++) remapped.Add(gateway.MasterOf(_mastersBeforeCopy[i]));
            plugin.RemapMasters(remapped);
        }
    }
}
