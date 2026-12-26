using System;
using Godot;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusQuestLaneHost
{
    internal static void Attach(GameSession session, IStoryEventWaiter waiter)
    {
        session.QuestRecords = new LoadedQuestRecords();
        session.StoryEventWaiter = new StoryEventWaitNatives(session.Host, session.Gate, waiter);
    }

    private sealed class LoadedQuestRecords : IQuestRecordSource
    {
        public bool TryHasObjective(string quest, int objective, out bool has)
        {
            var answer = false;
            var read = Read(source => source.TryHasObjective(quest, objective, out answer));
            has = answer;
            return read;
        }

        public bool TryOwningQuest(string package, out string? quest)
        {
            string? answer = null;
            var read = Read(source => source.TryOwningQuest(package, out answer));
            quest = answer;
            return read;
        }

        private static bool Read(Func<RadicleQuestRecordSource, bool> read) =>
            PlayRecordAccess.TryReadRecords(records => read(new RadicleQuestRecordSource(RecordEnvironmentAdapter.Of(records.Environment))), out var found,
                error => GD.PushWarning($"[Papyrus] quest record read failed: {error.Message}")) && found;
    }
}
