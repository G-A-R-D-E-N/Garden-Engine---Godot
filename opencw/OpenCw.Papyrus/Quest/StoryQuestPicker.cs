using System;
using System.Collections.Generic;
using System.Linq;
using FormKey = Radicle.Interop.FormKey;
using StoryManagerNodeFlags = Radicle.Interop.StoryManagerNodeFlags;

namespace OpenCommonwealth.Services.Papyrus.Quest;

internal sealed class StoryQuestPicker(StoryDispatchContext context, StoryRadiantTracker tracker, double nowHours)
{
    private readonly StoryQuestEligibility _eligibility = new(context, tracker, nowHours);
    private readonly HashSet<FormKey> _picked = new();
    private readonly List<StoryQuestRun> _runs = new();

    public IReadOnlyList<StoryQuestRun> Runs => _runs;

    public bool Visit(StoryTreeNode node, string id, Func<bool> full)
    {
        var target = node.Flags.HasFlag(StoryManagerNodeFlags.NumQuestsToRun) ? Math.Max(node.NumQuestsToRun ?? 1u, 1u) : 1u;
        var picked = PickQuests(node, id, target, null);
        if (picked < target && node.Flags.HasFlag(StoryManagerNodeFlags.DoAllBeforeRepeating)
            && _eligibility.Release(node, id) is { Count: > 0 } released && !full())
            picked += PickQuests(node, id, target - picked, released);
        return picked > 0 && !node.Flags.HasFlag(StoryManagerNodeFlags.SharesEvent);
    }

    public T Take<T>(StoryTreeNode node, List<T> remaining)
    {
        var at = node.Flags.HasFlag(StoryManagerNodeFlags.Random) ? (int)((uint)context.Chooser() % (uint)remaining.Count) : 0;
        var taken = remaining[at];
        remaining.RemoveAt(at);
        return taken;
    }

    private uint PickQuests(StoryTreeNode node, string id, uint wanted, IReadOnlySet<FormKey>? released)
    {
        var open = node.Quests.Where(entry => _eligibility.Open(node, id, entry, released)).ToList();
        var picked = 0u;
        while (picked < wanted && open.Count > 0)
        {
            var entry = Take(node, open);
            if (!_eligibility.Open(node, id, entry, released)) continue;
            var quest = entry.Quest;
            if (_picked.Contains(quest))
            {
                tracker.NotePicked(id, quest, nowHours);
                continue;
            }
            if (!_eligibility.Try(quest)) continue;
            _picked.Add(quest);
            tracker.NotePicked(id, quest, nowHours);
            _runs.Add(new StoryQuestRun(quest));
            picked++;
        }
        return picked;
    }
}

internal sealed class StoryQuestEligibility(StoryDispatchContext context, StoryRadiantTracker tracker, double nowHours)
{
    private readonly HashSet<FormKey> _tried = new();
    private readonly HashSet<FormKey> _failed = new();

    public bool Try(FormKey quest)
    {
        _tried.Add(quest);
        if (context.CanStart?.Invoke(quest) != false) return true;
        _failed.Add(quest);
        return false;
    }

    public bool Open(StoryTreeNode node, string id, StoryQuestEntry entry, IReadOnlySet<FormKey>? released)
    {
        var quest = entry.Quest;
        var cooling = tracker.InCooldown(id, quest, ResetHours(node, entry), nowHours);
        if (_failed.Contains(quest) || (_tried.Contains(quest) && released?.Contains(quest) != true)) return false;
        if (cooling || context.IsRunning(quest)) return false;
        if (!tracker.HasStarted(id, quest)) return true;
        return !node.Flags.HasFlag(StoryManagerNodeFlags.DoAllBeforeRepeating) && !IsRunOnce(quest);
    }

    public HashSet<FormKey> Release(StoryTreeNode node, string id)
    {
        var released = node.Quests
            .Where(entry => tracker.HasStarted(id, entry.Quest) && !IsRunOnce(entry.Quest)
                && !tracker.InCooldown(id, entry.Quest, ResetHours(node, entry), nowHours))
            .Select(entry => entry.Quest)
            .ToHashSet();
        foreach (var quest in released) tracker.Forget(id, quest);
        return released;
    }

    private static double ResetHours(StoryTreeNode node, StoryQuestEntry entry) =>
        entry.HoursUntilReset is { } own && own != 0 ? own : node.HoursUntilReset ?? 0;

    private bool IsRunOnce(FormKey quest) => context.IsRunOnce?.Invoke(quest) == true;
}
