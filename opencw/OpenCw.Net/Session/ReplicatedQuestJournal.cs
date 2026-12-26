using System;
using System.Collections.Generic;
using OpenCommonwealth.Net.Protocol;

namespace OpenCommonwealth.Net.Session;

public sealed class ReplicatedQuestJournal
{
    private readonly object _sync = new();
    private readonly Dictionary<string, QuestStateDeltaMessage> _quests = new(StringComparer.OrdinalIgnoreCase);

    public event Action<QuestStateDeltaMessage>? QuestUpdated;

    public event Action? JournalChanged;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _quests.Count;
            }
        }
    }

    public void ApplySnapshot(IReadOnlyList<QuestStateDeltaMessage> quests)
    {
        ArgumentNullException.ThrowIfNull(quests);
        lock (_sync)
        {
            _quests.Clear();
            for (var i = 0; i < quests.Count; i++)
            {
                var quest = quests[i];
                if (quest is null || string.IsNullOrWhiteSpace(quest.QuestKey))
                {
                    continue;
                }

                var key = quest.QuestKey.Trim();
                _quests[key] = quest;
            }
        }

        JournalChanged?.Invoke();
    }

    public void ApplyDelta(QuestStateDeltaMessage delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        if (string.IsNullOrWhiteSpace(delta.QuestKey))
        {
            return;
        }

        var key = delta.QuestKey.Trim();
        lock (_sync)
        {
            _quests[key] = delta;
        }

        QuestUpdated?.Invoke(delta);
        JournalChanged?.Invoke();
    }

    public bool TryGetQuest(string questKey, out QuestStateDeltaMessage? quest)
    {
        if (string.IsNullOrWhiteSpace(questKey))
        {
            quest = null;
            return false;
        }

        lock (_sync)
        {
            return _quests.TryGetValue(questKey.Trim(), out quest);
        }
    }

    public IReadOnlyList<QuestStateDeltaMessage> GetAllQuests()
    {
        lock (_sync)
        {
            if (_quests.Count == 0)
            {
                return Array.Empty<QuestStateDeltaMessage>();
            }

            var list = new QuestStateDeltaMessage[_quests.Count];
            _quests.Values.CopyTo(list, 0);
            Array.Sort(list, static (left, right) =>
                string.Compare(left.QuestKey, right.QuestKey, StringComparison.OrdinalIgnoreCase));
            return list;
        }
    }

    public IReadOnlyList<QuestStateDeltaMessage> GetActiveQuests()
    {
        lock (_sync)
        {
            if (_quests.Count == 0)
            {
                return Array.Empty<QuestStateDeltaMessage>();
            }

            var list = new List<QuestStateDeltaMessage>();
            foreach (var quest in _quests.Values)
            {
                if (quest.IsRunning && !quest.IsCompleted)
                {
                    list.Add(quest);
                }
            }

            list.Sort(static (left, right) =>
                string.Compare(left.QuestKey, right.QuestKey, StringComparison.OrdinalIgnoreCase));
            return list;
        }
    }

    public void Clear()
    {
        bool hadEntries;
        lock (_sync)
        {
            hadEntries = _quests.Count > 0;
            _quests.Clear();
        }

        if (hadEntries)
        {
            JournalChanged?.Invoke();
        }
    }
}
