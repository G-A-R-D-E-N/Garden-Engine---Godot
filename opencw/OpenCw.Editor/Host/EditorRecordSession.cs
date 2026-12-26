#if TOOLS
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Quest;

namespace OpenCommonwealth.Editor;

internal static class EditorRecordSession
{
    public static Func<(EditorRecordHandle records, List<string> plugins)> Prepare(string mo2Path, string profile, string dataFolder, int? load = null)
    {
        if (!string.IsNullOrWhiteSpace(mo2Path))
        {
            var info = Mo2ProfileLoader.ReadInstanceInfo(mo2Path);
            var wanted = string.IsNullOrWhiteSpace(profile) ? info.Profile : profile;
            var prepared = Mo2ProfileLoader.Prepare(mo2Path, wanted, info.GameDataFolder);
            return () =>
            {
                var activated = Mo2ProfileLoader.ActivateWithRecords(prepared, load: load);
                return (new EditorRecordHandle(activated.records), activated.plugins);
            };
        }

        if (string.IsNullOrWhiteSpace(dataFolder))
        {
            var root = ToolPaths.Fallout4Root()
                ?? throw new IOException("Could not find a Fallout 4 install. Set Data Folder Override.");
            dataFolder = Path.Combine(root, "Data");
        }
        var order = GameLoader.PrepareVanilla(dataFolder);
        return () =>
        {
            var activated = GameLoader.ActivateVanillaWithRecords(dataFolder, order, load: load);
            return (new EditorRecordHandle(activated.records), activated.plugins);
        };
    }

    public static int BeginLoad() => GameLoader.BeginLoad();

    public static bool IsCurrent(RecordSource? records) => LoadSession.IsCurrent(records);

    public static bool IsCurrent(EditorRecordHandle? records) => records != null && LoadSession.IsCurrent(records.Records);

    public static bool IsStaleLoad(Exception exception) => exception is StaleEnvironmentLoadException;

    public static int Revision => GameLoader.SessionId;

    internal static RecordSource? ActiveRecords => GameLoader.ActiveRecords;

    internal static RecordSource Records => GameLoader.Records;

    public static EditorRecordHandle? ActiveHandle => EditorRecordHandle.Active;

    public static EditorRecordHandle CurrentHandle => EditorRecordHandle.Current;

    public static bool HasQuestData => GameLoader.PluginPaths.Count > 0 && !string.IsNullOrWhiteSpace(GameLoader.DataFolder);

    public static bool HasLoadOrder => GameLoader.PluginPaths.Count > 0;

    public static string? DataFolder => GameLoader.DataFolder;

    public static bool TryParseKey(string text, out Radicle.Interop.FormKey key) => GameLoader.TryParseKey(text, out key);

    public static QuestEditModel EditQuest(EditorRecordHandle records, QuestDefinition quest)
    {
        var plugin = records.Records.TryQuestPluginIndex(quest.Key, out var index) ? index : 0;
        return new QuestEditModel(quest, GameLoader.Cp1252,
            (subrecord, stringId) => GameLoader.RadicleText(plugin, "QUST", subrecord, stringId));
    }

    public static IReadOnlyList<QuestDefinition> ReadQuests(EditorRecordHandle records) => records.Records.ReadStoredQuests();

    public static WritebackResult SaveQuest(QuestEditModel model, EditorRecordHandle records) =>
        model.Save(Path.Combine(GameLoader.DataFolder!, ReferenceWriteback.OutputPluginName), records);
}
#endif
