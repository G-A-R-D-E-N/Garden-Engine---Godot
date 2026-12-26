#if TOOLS
using System.Runtime.Loader;
using Godot;

namespace OpenCommonwealth.Editor;

public static class EditorGatewayHost
{
    private const string MetadataSection = "garden_engine_tools";
    private const string ActivePluginKey = "globals_active_plugin";
    private const string DataFolderKey = "globals_data_folder";
    private const string Mo2Key = "globals_mo2_instance";
    private const string ProfileKey = "globals_mo2_profile";

    private static EditorRadicleGateway? _gateway;
    private static EditorLoadOrder? _order;
    private static TaskCompletionSource<int>? _save;
    private static bool _unloading;

    public static EditorRadicleGateway? Gateway
    {
        get
        {
            if (_gateway is null && !_unloading)
            {
                _gateway = new EditorRadicleGateway();
                if (AssemblyLoadContext.GetLoadContext(typeof(EditorGatewayHost).Assembly) is { IsCollectible: true } context)
                    context.Unloading += _ => OnUnloading();
            }
            return _gateway;
        }
    }

    public static IReadOnlyList<string> Problems => _order?.Problems ?? [];

    public static IReadOnlyList<(string Name, bool Unlisted)> PluginChoices()
    {
        if (_gateway is not { IsLoaded: true, IsLoading: false } gateway) return [];
        var unlisted = gateway.UnlistedPlugins();
        var unlistedSet = new HashSet<string>(unlisted, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var choices = new List<(string Name, bool Unlisted)>();
        AddChoices(choices, seen, unlistedSet, gateway.EditablePlugins());
        AddChoices(choices, seen, unlistedSet, unlisted);
        if (gateway.ActivePlugin is { Length: > 0 } active && seen.Add(active))
            choices.Add((active, unlistedSet.Contains(active)));
        return choices;
    }

    private static void AddChoices(List<(string Name, bool Unlisted)> choices, HashSet<string> seen, HashSet<string> unlistedSet, IReadOnlyList<string> names)
    {
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (name.Length > 0 && seen.Add(name))
                choices.Add((name, unlistedSet.Contains(name)));
        }
    }

    private static bool ContainsIgnoreCase(IReadOnlyList<string> items, string target)
    {
        for (var i = 0; i < items.Count; i++)
            if (string.Equals(items[i], target, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool HasUnlistedFileName(IReadOnlyList<string>? paths, string active)
    {
        if (paths is null) return false;
        for (var i = 0; i < paths.Count; i++)
            if (Path.GetFileName(paths[i]).Equals(active, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static (string DataFolder, string Mo2, string Profile) RememberedSource()
    {
        CellViewerSettings.Load();
        var data = CellViewerSettings.DataFolder.Length > 0 ? CellViewerSettings.DataFolder : System.Environment.GetEnvironmentVariable("FO4_DATA_DIR") ?? "";
        return (Remembered(DataFolderKey, data), Remembered(Mo2Key, CellViewerSettings.Mo2Path), Remembered(ProfileKey, CellViewerSettings.Profile));
    }

    public static async Task Load(string dataFolder, string mo2, string profile)
    {
        var gateway = Live;
        if (mo2.Length == 0 && dataFolder.Length == 0) throw new InvalidOperationException("Set the Data folder or an MO2 instance first.");
        var order = mo2.Length > 0 ? EditorRadicleGateway.FromMo2(mo2, profile.Length > 0 ? profile : null) : EditorRadicleGateway.FromDataFolder(dataFolder);
        var active = Remembered(ActivePluginKey, "");
        var toLoad = order;
        if (active.Length > 0 && HasUnlistedFileName(order.Unlisted, active))
        {
            try
            {
                toLoad = EditorRadicleGateway.Appending(order, active);
            }
            catch (InvalidOperationException ex)
            {
                GD.PushWarning($"Garden Engine Tools: could not reopen {active}: {ex.Message}");
            }
        }
        await LoadOrder(gateway, toLoad, order, active);
        Remember(DataFolderKey, dataFolder);
        Remember(Mo2Key, mo2);
        Remember(ProfileKey, profile);
    }

    public static async Task UseActivePlugin(string name)
    {
        var gateway = Live;
        var order = _order ?? throw new InvalidOperationException("Load data first.");
        var unlisted = ContainsIgnoreCase(gateway.UnlistedPlugins(), name);
        if (unlisted || gateway.AppendedPlugin is { } appended && !name.Equals(appended, StringComparison.OrdinalIgnoreCase))
            await LoadOrder(gateway, unlisted ? EditorRadicleGateway.Appending(order, name) : order, order, name);
        else
            gateway.SelectActivePlugin(name);
        Remember(ActivePluginKey, name);
    }

    public static async Task CreatePlugin(string name)
    {
        var gateway = Live;
        var order = _order ?? throw new InvalidOperationException("Load data first.");
        if (name.Length == 0) throw new InvalidOperationException("Type a plugin name first, such as MyMod.esp.");
        var path = Path.Combine(order.NewPluginFolder, name);
        EditorRadicleGateway.CheckNewPlugin(path);
        if (gateway.AppendedPlugin is not null) await LoadOrder(gateway, order, order, "");
        gateway.CreateActivePlugin(path);
        Remember(ActivePluginKey, name);
    }

    public const string ReloadHint = "Switching to or from a plugin marked (not in the load order) reloads all data, which takes a few seconds. Switching between plugins in the load order doesn't.";

    public static void ShowError(string message) =>
        EditorInterface.Singleton.GetEditorToaster().PushToast($"Garden Engine Tools: {message}", EditorToaster.Severity.Error, "");

    public static string UnsavedStatus(string forScene) =>
        forScene.Length == 0 && _gateway is { IsDirty: true } gateway
            ? $"Garden Engine Tools: {gateway.ActivePlugin} has unsaved global edits."
            : "";

    public static async void SaveExternalData()
    {
        if (_gateway is not { IsDirty: true } gateway) return;
        var name = gateway.ActivePlugin;
        try
        {
            var warnings = await Save();
            if (warnings > 0) GD.PushWarning($"Garden Engine Tools: saved {name}; Radicle reported {warnings} warning(s).");
        }
        catch (Exception ex)
        {
            GD.PushError($"Garden Engine Tools: {ex.Message}");
        }
    }

    // Starts a background save, or returns the one already running; the result is the number of Radicle warnings.
    public static Task<int> Save()
    {
        var gateway = Live;
        if (_save is { Task.IsCompleted: false } running) return running.Task;
        var done = new TaskCompletionSource<int>();
        _save = done;
        FinishWhenChecked(gateway, done);
        return done.Task;
    }

    // Before Play and when the editor closes the plugin must be on disk, so this blocks until a running save is done.
    // False when the last save failed and the edits are still unsaved: the plugin on disk is not the edited one.
    public static bool WaitForSave()
    {
        if (_save is { Task.IsCompleted: false } done && _gateway is { } gateway) Finish(gateway, done);
        return _save is not { Task.IsFaulted: true } || _gateway is not { IsDirty: true };
    }

    private static async void FinishWhenChecked(EditorRadicleGateway gateway, TaskCompletionSource<int> done)
    {
        try
        {
            await gateway.BeginSave();
        }
        catch (Exception ex)
        {
            done.TrySetException(ex);
            return;
        }
        Finish(gateway, done);
    }

    private static void Finish(EditorRadicleGateway gateway, TaskCompletionSource<int> done)
    {
        if (done.Task.IsCompleted) return;
        try
        {
            done.TrySetResult(gateway.FinishSave().Count);
        }
        catch (Exception ex)
        {
            done.TrySetException(ex);
        }
    }

    public static void WriteRecovery(string reason)
    {
        try
        {
            if (_gateway?.WriteRecovery(ProjectSettings.GlobalizePath("user://ck_recovery")) is { } saved)
                GD.PushWarning($"Garden Engine Tools: {reason} with unsaved global edits. They were written to {saved}; {_gateway.ActivePlugin} itself is unchanged.");
        }
        catch (Exception ex)
        {
            GD.PushError($"Garden Engine Tools: {reason} with unsaved global edits, and the recovery copy could not be written: {ex.Message}. The edits are lost.");
        }
    }

    private static EditorRadicleGateway Live => Gateway ?? throw new InvalidOperationException("C# was rebuilt; reopen the tool.");

    private static async Task LoadOrder(EditorRadicleGateway gateway, EditorLoadOrder toLoad, EditorLoadOrder order, string active)
    {
        await gateway.BeginLoad(toLoad);
        gateway.FinishLoad();
        _order = order;
        if (active.Length > 0 && ContainsIgnoreCase(gateway.EditablePlugins(), active))
        {
            try
            {
                gateway.SelectActivePlugin(active);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"Garden Engine Tools: could not reopen {active}: {ex.Message}");
            }
        }
        if (order.Problems.Count > 0)
            GD.PushWarning("Garden Engine Tools: load-order problems:\n" + string.Join("\n", order.Problems));
    }

    private static void Remember(string key, string value) =>
        EditorInterface.Singleton.GetEditorSettings().SetProjectMetadata(MetadataSection, key, value);

    private static string Remembered(string key, string fallback) =>
        EditorInterface.Singleton.GetEditorSettings().GetProjectMetadata(MetadataSection, key, fallback).AsString();

    private static void OnUnloading()
    {
        WaitForSave();
        WriteRecovery("C# was rebuilt");
        _unloading = true;
        _gateway?.Dispose();
        _gateway = null;
    }
}
#endif
