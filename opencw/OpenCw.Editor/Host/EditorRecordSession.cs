#if TOOLS
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Quest;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;

namespace OpenCommonwealth.Editor;

internal static class EditorRecordSession
{
    public static Func<(RadicleEnvironment env, List<string> plugins)> Prepare(string mo2Path, string profile, string dataFolder, int? load = null)
    {
        if (!string.IsNullOrWhiteSpace(mo2Path))
        {
            var info = Mo2ProfileLoader.ReadInstanceInfo(mo2Path);
            var wanted = string.IsNullOrWhiteSpace(profile) ? info.Profile : profile;
            var prepared = Mo2ProfileLoader.Prepare(mo2Path, wanted, info.GameDataFolder);
            return () => Mo2ProfileLoader.Activate(prepared, load: load);
        }

        if (string.IsNullOrWhiteSpace(dataFolder))
        {
            var root = ToolPaths.Fallout4Root()
                ?? throw new IOException("Could not find a Fallout 4 install. Set Data Folder Override.");
            dataFolder = Path.Combine(root, "Data");
        }
        var order = GameLoader.PrepareVanilla(dataFolder);
        return () => GameLoader.ActivateVanilla(dataFolder, order, load: load);
    }

    public static int BeginLoad() => GameLoader.BeginLoad();

    public static bool IsCurrent(RadicleEnvironment? environment) => LoadSession.IsCurrent(environment);

    public static bool IsStaleLoad(Exception exception) => exception is StaleEnvironmentLoadException;

    public static int Revision => GameLoader.SessionId;

    public static RadicleEnvironment? ActiveEnvironment => GameLoader.ActiveRecords?.Environment;

    public static RadicleEnvironment RecordsEnvironment => GameLoader.Records.Environment;

    public static bool HasQuestData => GameLoader.PluginPaths.Count > 0 && !string.IsNullOrWhiteSpace(GameLoader.DataFolder);

    public static QuestEditModel EditQuest(RadicleEnvironment environment, QuestDefinition quest)
    {
        var plugin = environment.Winner(quest.Key) is { } winner ? environment.Info(winner).PluginIndex : 0;
        return new QuestEditModel(quest, GameLoader.Cp1252,
            (subrecord, stringId) => GameLoader.RadicleText(plugin, "QUST", subrecord, stringId));
    }

    public static WritebackResult SaveQuest(QuestEditModel model, RadicleEnvironment environment) =>
        model.Save(Path.Combine(GameLoader.DataFolder!, ReferenceWriteback.OutputPluginName), environment);
}
#endif
