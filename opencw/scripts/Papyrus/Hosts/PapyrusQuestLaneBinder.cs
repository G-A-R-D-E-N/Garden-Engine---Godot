using System;
using Godot;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusQuestLaneBinder
{
    internal static void Bind(GameSession session, IStoryEventWaiter waiter)
    {
        session.QuestRecords = new LoadedQuestRecords();
        PapyrusBinderLog.PrintUnbound(new QuestRecordNatives(session.Host, session.Gate, session.QuestRecords).Bind());
        var storyWait = new StoryEventWaitNatives(session.Host, session.Gate, waiter);
        session.StoryEventWaiter = storyWait;
        PapyrusBinderLog.PrintUnbound(storyWait.Bind());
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

        public bool TryParentLocation(string location, out string? parent)
        {
            string? answer = null;
            var read = Read(source => source.TryParentLocation(location, out answer));
            parent = answer;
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
            PlayHost.TryReadRecords(records => read(new RadicleQuestRecordSource(records.Environment)), out var found,
                error => GD.PushWarning($"[Papyrus] quest record read failed: {error.Message}")) && found;
    }
}
