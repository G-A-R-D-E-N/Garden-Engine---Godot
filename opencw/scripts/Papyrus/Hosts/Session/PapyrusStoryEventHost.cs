using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed class PapyrusStoryEventHost : IStoryEventWaiter
{
    private readonly StoryEventQueue _storyEvents = new();
    private Radicle.Interop.StoryManagerStoredTree? _storyTree;

    internal void LoadStoryTree()
    {
        _storyTree = null;
        if (GameLoader.ActiveRecords is not { } records || !LoadSession.IsCurrent(records.Environment)) return;
        try { _storyTree = Radicle.Interop.StoryManager.ReadTreeEnv(records.Environment); }
        catch (Radicle.Interop.RadicleException error) { GD.PushWarning($"[Papyrus] Story Manager tree unavailable: {error.Message}"); }
    }

    internal void QueueScriptStoryEvent(string keyword, IReadOnlyList<PapyrusValue> arguments)
    {
        if (_storyTree is null)
        {
            GD.PushWarning("[Papyrus] Story Manager tree unavailable; story event dropped");
            return;
        }
        if (!Enqueue(_storyTree, keyword, arguments, 0))
            GD.PushWarning("[Papyrus] Story Manager script event has no supported route");
    }

    public bool TrySend(string keyword, IReadOnlyList<PapyrusValue> arguments, long token) =>
        _storyTree is not null && Enqueue(_storyTree, keyword, arguments, token);

    private bool Enqueue(Radicle.Interop.StoryManagerStoredTree tree, string keyword, IReadOnlyList<PapyrusValue> arguments, long token)
    {
        var values = new PapyrusValue[arguments.Count + 1];
        values[0] = PapyrusValue.FromObject(new EngineObjectReference(keyword) { ScriptType = "Keyword" });
        for (int i = 0; i < arguments.Count; i++) values[i + 1] = arguments[i];
        return _storyEvents.Enqueue(tree, 1414546259, "OnStoryScript", values, token);
    }

    internal void DrainStoryEvents(GameSession? session)
    {
        if (session is null) return;
        _storyEvents.Drain(quest =>
        {
            try
            {
                if (session.Quests.Started.Contains(quest) || session.QuestStages.StateOf(quest) != QuestState.NotStarted)
                {
                    GD.Print($"[Papyrus] Story event dropped: quest {quest} is already started or finished");
                    return false;
                }
                var result = session.StartStoryQuest(quest);
                if (!result.Applied) GD.PushWarning($"[Papyrus] Story quest {quest} refused: {string.Join("; ", result.Reasons)}");
                return result.Applied && session.Quests.Started.Contains(quest);
            }
            catch (Exception error)
            {
                GD.PushWarning($"[Papyrus] Story quest {quest} start failed: {error.Message}");
                return false;
            }
        }, (quest, name, args) =>
        {
            try { session.Events.Send(new EngineEvent(name, args, PapyrusOwnerId.ForForm(quest))); }
            catch (Exception error) { GD.PushWarning($"[Papyrus] Story event {name} for {quest} failed: {error.Message}"); }
        }, (token, started) => Complete(session, token, started));
    }

    internal void Clear(GameSession? session) => Release(session);

    internal void Reset(GameSession? session)
    {
        Release(session);
        _storyTree = null;
    }

    private void Release(GameSession? session)
    {
        foreach (var token in _storyEvents.Clear()) Complete(session, token, false);
    }

    private static void Complete(GameSession? session, long token, bool started)
    {
        if (session is null) return;
        try
        {
            if (!session.Host.CompleteLatent(token, PapyrusValue.FromBool(started)))
                GD.PushWarning($"[Papyrus] Story event wait {token} was refused: its script stays waiting");
        }
        catch (Exception error) { GD.PushWarning($"[Papyrus] Story event wait {token} could not complete: {error.Message}"); }
    }
}
