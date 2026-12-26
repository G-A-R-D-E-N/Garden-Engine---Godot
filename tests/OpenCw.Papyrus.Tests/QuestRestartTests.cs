using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestRestartTests : HostFixture
{
    private const string Quest = "000800:Test.esm";

    private static EvidenceGate Gate() => TestHosts.Gate(
        (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
        ("owner.engine_identity", "ENGINE_POLICY"),
        (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));

    private static QuestStartupInput Startup(bool startGameEnabled = true)
    {
        var none = Array.Empty<QuestStartupProperty>();
        var metadata = new QuestStartupMetadata(none, "", none, Array.Empty<QuestStartupFragment>(),
            Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(), none);
        return new QuestStartupInput(Quest, startGameEnabled, new[] { "RestartQuestScript" }, 0, 0, "Test.esm", Metadata: metadata);
    }

    private Action<string>? _onHit;

    private GameSession Session(List<string> hits, params QuestStartupInput[] startup)
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Quest", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("RestartQuestScript",
                "Scriptname RestartQuestScript extends Quest\n" +
                "Int Runs\n" +
                "Event OnQuestInit()\n" +
                "  Runs = Runs + 1\n" +
                "  Probe.Hit(\"init \" + (Runs as String))\n" +
                "EndEvent\n" +
                "Event OnQuestShutdown()\n" +
                "  Probe.Hit(\"shutdown\")\n" +
                "EndEvent\n" +
                "Event OnReset()\n" +
                "  Probe.Hit(\"reset\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            _onHit?.Invoke(hits[^1]);
            return PapyrusValue.None;
        });
        var session = new GameSession(host, gate, startup);
        session.BindQuestNatives(new[] { Quest });
        return session;
    }

    [Fact]
    public void ARunOnceQuestThatEverStartedCannotBeScriptStartedAfterAResetOrALoad()
    {
        var machine = new QuestStateMachine(Gate()) { IsRunOnce = _ => true };
        Assert.True(machine.CanScriptStart(Quest));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        Assert.False(machine.CanScriptStart(Quest));

        var restored = new QuestStateMachine(Gate()) { IsRunOnce = _ => true };
        restored.Restore(QuestStateSave.Deserialize(QuestStateSave.Serialize(machine.Capture())));

        Assert.True(restored.HasStarted(Quest));
        Assert.False(restored.CanScriptStart(Quest));
        Assert.False(restored.CanScriptSetStage(Quest));
    }

    [Fact]
    public void ARefusedRestartKeepsItsProgressAndCanBeRetried()
    {
        var machine = new QuestStateMachine(Gate());
        var restarting = 0;
        var refuse = true;
        machine.QuestRestarting += _ => restarting++;
        machine.PrepareRestart = _ => !refuse;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));

        Assert.False(machine.Apply(Quest, QuestNative.Start));

        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));
        Assert.Equal(10, machine.StageOf(Quest));
        Assert.True(machine.StageDone(Quest, 10));
        Assert.Equal(0, restarting);

        refuse = false;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.Equal(1, restarting);
        Assert.False(machine.StageDone(Quest, 10));
    }

    [Fact]
    public void StoppingAQuestForgetsItsScriptRegistrations()
    {
        var forgotten = new List<ScriptInstance>();
        using var session = Session(new List<string>(), Startup());
        session.ForgetScriptRegistrations = forgotten.Add;
        Assert.True(session.StartNewGame().Applied);
        Assert.Empty(forgotten);

        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));

        Assert.Single(forgotten);
    }

    [Fact]
    public void AStoppedQuestKeepsItsProgressThroughASaveUntilItStartsAgain()
    {
        var machine = new QuestStateMachine(Gate());
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));
        machine.SetObjectiveDisplayed(Quest, 5);
        Assert.True(machine.Apply(Quest, QuestNative.CompleteQuest));
        Assert.False(machine.Apply(Quest, QuestNative.Start));
        Assert.Equal(10, machine.StageOf(Quest));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));

        var restored = new QuestStateMachine(Gate());
        restored.Restore(QuestStateSave.Deserialize(QuestStateSave.Serialize(machine.Capture())));

        Assert.Equal(QuestState.Stopped, restored.StateOf(Quest));
        Assert.True(restored.IsCompleted(Quest));
        Assert.Equal(10, restored.StageOf(Quest));
        Assert.True(restored.StageDone(Quest, 10));
        Assert.True(restored.IsObjectiveDisplayed(Quest, 5));

        Assert.True(restored.Apply(Quest, QuestNative.Start));

        Assert.False(restored.IsCompleted(Quest));
        Assert.Equal(0, restored.StageOf(Quest));
        Assert.False(restored.StageDone(Quest, 10));
        Assert.False(restored.IsObjectiveDisplayed(Quest, 5));
    }

    [Theory]
    [InlineData(false, false, new[] { "init 1", "shutdown", "init 1", "reset" })]
    [InlineData(true, false, new[] { "init 1", "shutdown", "init 1", "reset" })]
    [InlineData(true, true, new[] { "init 1", "shutdown", "init 2" })]
    public void ARestartResetsTheQuestScriptUnlessTheQuestRunsOnce(bool story, bool runOnce, string[] expected)
    {
        var hits = new List<string>();
        using var session = Session(hits, Startup());
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.IsRunOnce = _ => runOnce;
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));

        if (story) Assert.True(session.StartStoryQuest(Quest).Applied);
        else Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));

        Assert.Equal(expected, hits);
    }

    [Fact]
    public void AStoppedQuestTheEventCannotFillKeepsItsProgress()
    {
        var hits = new List<string>();
        using var session = Session(hits, Startup());
        Assert.True(session.StartNewGame().Applied);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));
        session.RequiredQuestAliases = _ => new[] { new RequiredAlias(0, "MatchingReferenceEvent", 0) };

        Assert.False(session.CanStartStoryQuest(Quest));
        Assert.False(session.StartStoryQuest(Quest).Applied);

        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
        Assert.Equal(10, session.QuestStages.StageOf(Quest));
        Assert.Equal(new[] { "init 1", "shutdown" }, hits);
    }

    [Fact]
    public void AReplacementThatFailsAfterARestartFromAScriptStopsTheQuest()
    {
        var startup = Startup();
        using var session = Session(new List<string>(), startup);
        Assert.True(session.StartNewGame().Applied);
        var restarted = false;
        _onHit = tag =>
        {
            if (tag != "shutdown" || restarted) return;
            restarted = true;
            Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
            ((string[])startup.Scripts)[0] = "MissingScript";
        };

        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));

        Assert.True(restarted);
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
        Assert.Contains(session.QuestStartFailures, failure => failure.Contains("restart refused", StringComparison.Ordinal));
    }

    [Fact]
    public void AFailedReselectionAfterARestartFromAScriptStopsTheQuestAndDropsItsFragments()
    {
        using var session = Session(new List<string>(), Startup());
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.BindFragments(Quest, new[] { new QuestStartupFragment(10, 0, "RestartQuestScript", "Missing") });
        var selections = 0;
        session.QuestStages.LogEntrySelector = (_, _) => ++selections == 1 ? 0 : throw new InvalidOperationException("unavailable");
        var restarted = false;
        _onHit = tag =>
        {
            if (tag != "shutdown" || restarted) return;
            restarted = true;
            Assert.True(session.QuestStages.Apply(Quest, QuestNative.Start));
            Assert.True(session.QuestStages.Apply(Quest, QuestNative.SetStage, 10));
        };

        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));

        Assert.Equal(2, selections);
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));
        Assert.Empty(session.QuestStages.TakeQueuedFragments());
    }

    [Fact]
    public void AScriptCannotStartAStoppedRunOnceQuest()
    {
        using var session = Session(new List<string>(), Startup());
        Assert.True(session.StartNewGame().Applied);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));
        var quests = new LiveQuestSceneService(() => session, () => null, () => null);
        session.QuestStages.IsRunOnce = _ => true;

        Assert.False(quests.StartQuest(Quest));
        Assert.False(quests.ApplyQuestStart(Quest));
        Assert.Equal(QuestState.Stopped, session.QuestStages.StateOf(Quest));

        session.QuestStages.IsRunOnce = _ => false;

        Assert.True(quests.StartQuest(Quest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
    }

    [Fact]
    public void ADecodedQuestCanBeStartedAgainWithoutDecodingTheStory()
    {
        using var session = Session(new List<string>());
        session.DecodeQuest = _ => Startup(startGameEnabled: false);
        Assert.True(session.StartStoryQuest(Quest).Applied);
        Assert.True(session.QuestStages.Apply(Quest, QuestNative.Stop));

        Assert.True(session.StartQuest(Quest).Applied);

        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(Quest));
    }
}
