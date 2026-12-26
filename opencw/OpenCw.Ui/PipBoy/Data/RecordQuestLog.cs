namespace OpenCommonwealth.Services.Ui.PipBoy
{
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record QuestStageLog(int Stage, bool Done, string? Text, int Entry = 0);

public sealed record QuestSnapshot(string Id, string? Name, bool Completed, int Stage, IReadOnlyList<QuestStageLog> Logs,
                                   IReadOnlyList<QuestObjective>? Objectives = null, bool Active = false, bool Miscellaneous = false, bool Failed = false);

public static class RecordQuestLog
{
    public const string Group = "Quests";
    public const string MiscellaneousGroup = "Miscellaneous";

    public static bool IsMiscellaneous(IRecordReader reader, string questId) =>
        reader.SchemaValue("QUST", "QUST\\Type", "Miscellaneous") is { } misc
        && long.TryParse(reader.Scalar(questId, "QUST\\Type"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var type)
        && type == misc;

    public static string? CurrentLog(int stage, IEnumerable<QuestStageLog> logs) =>
        logs.Where(log => !string.IsNullOrWhiteSpace(log.Text) && (log.Done || log.Stage == stage))
            .OrderByDescending(log => log.Stage)
            .Select(log => log.Text)
            .FirstOrDefault();

    public static IReadOnlyList<Quest> Entries(IEnumerable<QuestSnapshot> snapshots) =>
        snapshots.Select(Entry).OfType<Quest>().ToList();

    public static QuestLogModel Build(IEnumerable<QuestSnapshot> snapshots)
    {
        var model = new QuestLogModel(Entries(snapshots));
        if (model.TrackedId is { } tracked)
            model.Select("quest:" + tracked);
        return model;
    }

    private static Quest? Entry(QuestSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Name))
            return null;
        var text = CurrentLog(snapshot.Stage, snapshot.Logs);
        var objectives = VisibleObjectives(snapshot);
        if (text is null && objectives.Count == 0)
            return null;
        return new Quest(snapshot.Id, snapshot.Name, snapshot.Miscellaneous ? MiscellaneousGroup : Group, text ?? string.Empty,
                         objectives, snapshot.Completed, snapshot.Stage) { Tracked = snapshot.Active && !snapshot.Completed };
    }

    public static IReadOnlyList<QuestObjective> VisibleObjectives(QuestSnapshot snapshot)
    {
        var objectives = snapshot.Objectives ?? System.Array.Empty<QuestObjective>();
        return snapshot.Completed && !snapshot.Failed ? objectives.Select(o => o with { Completed = true }).ToArray() : objectives;
    }

    public static IReadOnlyList<QuestObjective> RunningObjectives(IReadOnlyList<QuestObjective> known,
                                                                  System.Func<int, bool> displayed, System.Func<int, bool> completed)
    {
        var shown = new List<QuestObjective>();
        foreach (var objective in known)
        {
            if (int.TryParse(objective.Id, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var index)
                && displayed(index))
                shown.Add(objective with { Completed = completed(index) });
        }
        return shown;
    }
}
}
