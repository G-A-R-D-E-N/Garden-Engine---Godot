#if TOOLS
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth;

public static class CellEnvironment
{
    public static Func<(EditorRecordHandle records, List<string> plugins)> Prepare(string mo2Path, string profile, string dataFolder, int? load = null) =>
        EditorRecordSession.Prepare(mo2Path, profile, dataFolder, load);

    public static Task<(EditorRecordHandle records, List<string> plugins)> LoadAsync(string mo2Path, string profile, string dataFolder) =>
        LoadAsync(load => Prepare(mo2Path, profile, dataFolder, load));

    public static async Task<(EditorRecordHandle records, List<string> plugins)> LoadAsync(
        Func<int, Func<(EditorRecordHandle records, List<string> plugins)>> prepare)
    {
        var load = EditorRecordSession.BeginLoad();
        var activate = await Task.Run(() => prepare(load));
        return activate();
    }

    public static Task<(EditorRecordHandle records, List<string> plugins)> LoadFromSettingsAsync()
    {
        CellViewerSettings.Load();
        return LoadAsync(CellViewerSettings.Mo2Path, CellViewerSettings.Profile, CellViewerSettings.DataFolder);
    }

    public static string? NotReady(EditorRecordHandle? records) =>
        records == null ? "Load an environment first."
        : EditorRecordSession.IsCurrent(records) ? null
        : "Another load replaced this environment. Load it again.";
}
#endif
