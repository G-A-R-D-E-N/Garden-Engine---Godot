using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed record QuestStartupActions(Action PrepareNewGameOverlays, Action AdoptQuestNatives,
    Action<Exception> OnQuestCleanupFailed, TimeSpan Slice, Func<string, int, string?> AliasRef);

internal sealed class PapyrusQuestStartupHost
{
    private readonly PapyrusSessionUiBridge _ui;
    private IQuestState? _boundQuests;
    private IEnumerator<QuestStartupResult?>? _starting;

    internal PapyrusQuestStartupHost(PapyrusSessionUiBridge ui) => _ui = ui;

    internal void Bind(GameSession session) => EngineLiveState.Store.Quests = _boundQuests = SessionQuestState.From(session);

    internal void ClearIfBound() => EngineLiveState.Store.ClearQuestsIf(_boundQuests);

    internal void Release()
    {
        EngineLiveState.Store.ClearQuestsIf(_boundQuests);
        _boundQuests = null;
    }

    internal bool? Start(GameSession session, QuestStartupActions actions, out string? refusal)
    {
        refusal = null;
        if (_starting is null)
        {
            _ui.Attach(session);
            actions.PrepareNewGameOverlays();
            Bind(session);
            PapyrusSessionLoader.MarkQuestsPending();
        }
        try
        {
            var result = Advance(session, actions);
            if (result is null) return null;
            return Finish(result, out refusal);
        }
        catch (QuestCleanupException error)
        {
            FailCleanup(session, error, actions);
            return false;
        }
        catch (Exception error)
        {
            PapyrusSessionLoader.MarkQuestsFailed(error);
            throw;
        }
    }

    private QuestStartupResult? Advance(GameSession session, QuestStartupActions actions)
    {
        if (_starting is null)
        {
            session.QuestStages.LogEntrySelector = (quest, stage) => PapyrusSessionLoader.SelectLogEntry(session, actions.AliasRef, quest, stage);
            session.BindQuestNatives(PapyrusSessionLoader.QuestOwners(session));
            actions.AdoptQuestNatives();
            _starting = session.StartNewGameSteps().GetEnumerator();
        }
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        QuestStartupResult? result = null;
        while (_starting.MoveNext())
        {
            result = _starting.Current;
            if (result is null && System.Diagnostics.Stopwatch.GetElapsedTime(began) >= actions.Slice) return null;
        }
        if (result is null) throw new InvalidOperationException("quest startup ended without a result");
        return result;
    }

    private void FailCleanup(GameSession session, QuestCleanupException error, QuestStartupActions actions)
    {
        PapyrusSessionLoader.MarkQuestsFailed(error);
        PapyrusSessionLoader.MarkVmFailed(error);
        Release();
        actions.OnQuestCleanupFailed(error);
        _ui.DetachOnFailure(session);
    }

    private static bool Finish(QuestStartupResult result, out string? refusal)
    {
        if (result.Reasons.Count == 0)
        {
            PapyrusSessionLoader.MarkQuestsReady();
            refusal = null;
            return true;
        }
        refusal = string.Join("; ", result.Reasons);
        PapyrusSessionLoader.MarkQuestsFailed(new InvalidOperationException(refusal));
        GD.PrintErr($"[Papyrus] quest startup blocked {result.Blocked.Count} quest(s), {result.Started} started: {refusal}");
        return true;
    }
}
