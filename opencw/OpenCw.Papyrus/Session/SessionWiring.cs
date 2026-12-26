namespace OpenCommonwealth.Services.Papyrus.Session;

using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.F4se;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives.Mcm;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

internal sealed record SessionSubsystems(
    NativeSet NativeSinks,
    CellScriptSession Cells,
    PapyrusEventBridge Events,
    QuestRuntime Quests,
    QuestStateMachine QuestStages,
    ReferenceLifecycle Lifecycle,
    SessionReferenceRegistry References,
    SessionFragmentRunner Fragments,
    SessionQuestDecodeStore Decode,
    SessionQuestCoordinator QuestCoordinator);

internal static class SessionWiring
{
    internal static SessionSubsystems Create(
        IScriptHost host,
        EvidenceGate gate,
        IReadOnlyList<QuestStartupInput> questStartup)
    {
        new QuestStartupDatabase(QuestStartupDatabase.CurrentFormatVersion, questStartup).Validate();
        var nativeSinks = new NativeSet(gate);
        McmPapyrusNatives.Bind(host, onlyIfScriptLoaded: true);
        McmPapyrusNatives.BindGameSettingOverrides(host);
        if (host is RadicleScriptHost radicleHost)
        {
            F4seCoreNativeAdapters.Enable(radicleHost, onlyIfScriptLoaded: true);
        }
        var cells = new CellScriptSession(host, FormKeyComparer.Instance);
        var events = new PapyrusEventBridge(host, gate);
        var quests = new QuestRuntime(gate);
        var questStages = new QuestStateMachine(gate);
        BindStartupFragments(questStartup, questStages);
        var references = new SessionReferenceRegistry(host, cells, events, quests, questStages);
        var fragments = new SessionFragmentRunner(host, quests, questStages);
        var decode = new SessionQuestDecodeStore(quests, questStages, questStartup, fragments);
        var questCoordinator = new SessionQuestCoordinator(
            host,
            gate,
            events,
            quests,
            questStages,
            decode,
            references,
            fragments);
        questStages.QuestStarted += decode.OnQuestStarted;
        questStages.QuestReset += decode.OnQuestReset;
        var lifecycle = new ReferenceLifecycle(events, gate, references.SendToReferenceAndAliases);
        questStages.BeforeQuestAccessed = quest => questCoordinator.WakeDormantQuest(quest);
        questStages.QuestBegan += questCoordinator.OnQuestBegan;
        questStages.PrepareRestart = questCoordinator.PrepareRestart;
        questStages.QuestRestarting += questCoordinator.OnQuestRestarting;
        questStages.QuestReset += questCoordinator.OnQuestReset;
        questStages.QuestStopped += questCoordinator.OnQuestStopped;
        questStages.StageSet += questCoordinator.OnStageSet;
        return new SessionSubsystems(
            nativeSinks,
            cells,
            events,
            quests,
            questStages,
            lifecycle,
            references,
            fragments,
            decode,
            questCoordinator);
    }

    private static void BindStartupFragments(
        IReadOnlyList<QuestStartupInput> questStartup,
        QuestStateMachine questStages)
    {
        foreach (var input in questStartup)
        {
            if (input.Metadata is { Fragments.Count: > 0 })
            {
                questStages.BindFragments(input.Quest, input.Metadata.Fragments);
            }
        }
    }
}
