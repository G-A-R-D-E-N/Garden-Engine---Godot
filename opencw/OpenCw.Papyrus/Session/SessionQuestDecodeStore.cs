namespace OpenCommonwealth.Services.Papyrus.Session;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;

internal sealed class SessionQuestDecodeStore
{
    private readonly QuestRuntime _quests;
    private readonly QuestStateMachine _questStages;
    private readonly SessionFragmentRunner _fragments;
    private readonly List<QuestStartupInput> _decodedStartup = new();
    private readonly List<string> _pendingStarts = new();
    private readonly List<string> _startFailures = new();
    private readonly Dictionary<string, QuestStartupInput?> _firstDecode = new(StringComparer.Ordinal);

    public SessionQuestDecodeStore(
        QuestRuntime quests,
        QuestStateMachine questStages,
        IReadOnlyList<QuestStartupInput> questStartup,
        SessionFragmentRunner fragments)
    {
        _quests = quests;
        _questStages = questStages;
        QuestStartup = questStartup;
        _fragments = fragments;
    }

    public IReadOnlyList<QuestStartupInput> QuestStartup { get; }
    public IReadOnlyList<QuestStartupInput> DecodedQuestStartup => _decodedStartup;
    public IReadOnlyList<string> QuestStartFailures => _startFailures;
    public IReadOnlyList<string> PendingStarts => _pendingStarts;
    public Func<string, QuestStartupInput?>? DecodeQuest { get; set; }
    public Func<IReadOnlySet<string>, IReadOnlyList<QuestStartupInput>>? DecodeQuests { get; set; }
    public Action<string>? QuestStartFailed { get; set; }

    public QuestStartupInput? StartupFor(string quest) =>
        QuestStartup.FirstOrDefault(input => input.Quest == quest)
        ?? _decodedStartup.FirstOrDefault(input => input.Quest == quest);

    public (IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
        IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) CaptureStartupRestoreState() =>
        (_decodedStartup.ToArray(), _pendingStarts.ToArray(), _questStages.CaptureFragmentBindings());

    public void RestoreStartupRestoreState((IReadOnlyList<QuestStartupInput> Decoded, IReadOnlyList<string> Pending,
        IReadOnlyDictionary<string, IReadOnlyList<QuestStartupFragment>> Fragments) snapshot)
    {
        _decodedStartup.Clear();
        _decodedStartup.AddRange(snapshot.Decoded);
        _pendingStarts.Clear();
        _pendingStarts.AddRange(snapshot.Pending);
        _questStages.RestoreFragmentBindings(snapshot.Fragments);
    }

    public void DropDecodedStartupOutside(IReadOnlySet<string> keep)
    {
        foreach (var input in _decodedStartup.Where(entry => !keep.Contains(entry.Quest)
            && QuestStartup.All(known => known.Quest != entry.Quest)).ToArray())
        {
            DiscardDecoded(input.Quest);
            _firstDecode.Remove(input.Quest);
            _pendingStarts.RemoveAll(entry => entry == input.Quest);
        }
    }

    public void RestoreDecodedStartup(IEnumerable<QuestStartupInput> inputs)
    {
        var saved = inputs.ToArray();
        var fresh = FreshDecode(saved.Select(input => input.Quest)
            .Where(quest => _quests.Started.Contains(quest) && QuestStartup.All(entry => entry.Quest != quest))
            .ToHashSet(StringComparer.Ordinal));
        foreach (var row in saved)
        {
            var input = fresh.GetValueOrDefault(row.Quest) ?? row;
            if (!ReferenceEquals(input, row)) _decodedStartup.RemoveAll(entry => entry.Quest == input.Quest);
            RememberDecoded(input);
            PrimeFragments(input.Quest, input);
        }
    }

    public void OnQuestStarted(string quest)
    {
        if (_quests.Started.Contains(quest)) return;
        try
        {
            if (StartupFor(quest) is null && DecodeQuest is not null) _firstDecode[quest] = DecodeQuest.Invoke(quest);
            if (ResolveStartup(quest) is { } input) RememberDecoded(input);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.TraceWarning($"SessionQuestDecodeStore decode for {quest} failed: {error.Message}");
        }
        AddPending(quest);
    }

    public void OnQuestReset(string quest)
    {
        _quests.ClearBlocked(quest);
        _firstDecode.Remove(quest);
        if (!_quests.Started.Contains(quest)) DiscardDecoded(quest);
        RemoveAllPending(quest);
    }

    public QuestStartupInput? ResolveStartup(string quest)
    {
        if (StartupFor(quest) is { } known) return known;
        if (DecodeQuest is null) return null;
        if (!_firstDecode.TryGetValue(quest, out var input)) input = DecodeQuest.Invoke(quest);
        if (input is null) return null;
        PrimeFragments(quest, input);
        return input;
    }

    public QuestStartupInput? ResolveStoryStartup(string quest) =>
        StartupFor(quest) ?? (_firstDecode.TryGetValue(quest, out var cached) ? cached : DecodeQuest?.Invoke(quest));

    public void ClearFirstDecode(string quest) => _firstDecode.Remove(quest);
    public void AddPending(string quest) { if (!_pendingStarts.Contains(quest)) _pendingStarts.Add(quest); }
    public void RemovePending(string quest) => _pendingStarts.Remove(quest);
    public void RemoveAllPending(string quest) => _pendingStarts.RemoveAll(entry => entry == quest);
    public string[] SnapshotPending() => _pendingStarts.ToArray();

    public void PrimeFragments(string quest, QuestStartupInput input)
    {
        if (input.Metadata is { Fragments.Count: > 0 }) _questStages.BindFragments(quest, input.Metadata.Fragments);
    }

    public void DiscardDecoded(string quest)
    {
        _decodedStartup.RemoveAll(entry => entry.Quest == quest);
        if (QuestStartup.All(entry => entry.Quest != quest)) _questStages.UnbindFragments(quest);
        _questStages.DropQueuedFragments(quest);
    }

    public void RememberDecoded(QuestStartupInput input)
    {
        if (QuestStartup.Any(entry => entry.Quest == input.Quest)) return;
        if (_decodedStartup.Any(entry => entry.Quest == input.Quest)) return;
        _decodedStartup.Add(input);
    }

    public void RefreshDecoded(IReadOnlyCollection<string> quests)
    {
        var wanted = quests.Where(quest => !_quests.Started.Contains(quest)
            && _questStages.StateOf(quest) is not (QuestState.NotStarted or QuestState.Stopped)
            && QuestStartup.All(entry => entry.Quest != quest)).ToHashSet(StringComparer.Ordinal);
        foreach (var input in FreshDecode(wanted).Values)
        {
            _decodedStartup.RemoveAll(entry => entry.Quest == input.Quest);
            _decodedStartup.Add(input);
            PrimeFragments(input.Quest, input);
        }
    }

    public void ReportStartFailure(string message)
    {
        if (_startFailures.Count == SessionFragmentRunner.MaxFragmentFailures) _startFailures.RemoveAt(0);
        _startFailures.Add(message);
        try { QuestStartFailed?.Invoke(message); }
        catch (Exception error) when (error is not OutOfMemoryException) { _fragments.RecordCallbackError(error); }
    }

    private Dictionary<string, QuestStartupInput> FreshDecode(IReadOnlySet<string> quests)
    {
        var found = new Dictionary<string, QuestStartupInput>(StringComparer.Ordinal);
        if (quests.Count == 0 || (DecodeQuests is null && DecodeQuest is null)) return found;
        try
        {
            var decoded = DecodeQuests is not null
                ? DecodeQuests.Invoke(quests)
                : quests.Select(quest => DecodeQuest!.Invoke(quest)).OfType<QuestStartupInput>().ToArray();
            foreach (var input in decoded.Where(input => quests.Contains(input.Quest))) found[input.Quest] = input;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportStartFailure($"restore decode: {error.GetType().Name}: {error.Message}");
        }
        return found;
    }
}
