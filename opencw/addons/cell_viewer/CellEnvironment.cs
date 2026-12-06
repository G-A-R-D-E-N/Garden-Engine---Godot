#if TOOLS
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenCommonwealth.Editor;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth;

public static class CellEnvironment
{
    public static Func<(RadicleEnvironment env, List<string> plugins)> Prepare(string mo2Path, string profile, string dataFolder, int? load = null) =>
        EditorRecordSession.Prepare(mo2Path, profile, dataFolder, load);

    public static Task<(RadicleEnvironment env, List<string> plugins)> LoadAsync(string mo2Path, string profile, string dataFolder) =>
        LoadAsync(load => Prepare(mo2Path, profile, dataFolder, load));

    public static async Task<(RadicleEnvironment env, List<string> plugins)> LoadAsync(
        Func<int, Func<(RadicleEnvironment env, List<string> plugins)>> prepare)
    {
        var load = EditorRecordSession.BeginLoad();
        var activate = await Task.Run(() => prepare(load));
        return activate();
    }

    public static Task<(RadicleEnvironment env, List<string> plugins)> LoadFromSettingsAsync()
    {
        CellViewerSettings.Load();
        return LoadAsync(CellViewerSettings.Mo2Path, CellViewerSettings.Profile, CellViewerSettings.DataFolder);
    }

    public static string? NotReady(RadicleEnvironment? env) =>
        env == null ? "Load an environment first."
        : EditorRecordSession.IsCurrent(env) ? null
        : "Another load replaced this environment. Load it again.";
}
#endif
