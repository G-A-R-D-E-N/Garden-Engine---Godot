using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestLifecycleEventTests : HostFixture
{
    [Fact]
    public void AQuestScriptHearsItsQuestStartAndStopOnceEach()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Quest", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("LifecycleQuestScript",
                "Scriptname LifecycleQuestScript extends Quest\n" +
                "Event OnQuestInit()\n" +
                "  Probe.Hit(\"init\")\n" +
                "EndEvent\n" +
                "Event OnQuestShutdown()\n" +
                "  Probe.Hit(\"shutdown\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        const string questKey = "000800:Test.esm";
        var none = Array.Empty<QuestStartupProperty>();
        var metadata = new QuestStartupMetadata(none, "", none, Array.Empty<QuestStartupFragment>(),
            Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(), none);
        var startup = new QuestStartupInput(questKey, true, new[] { "LifecycleQuestScript" }, 0, 0, "Test.esm", Metadata: metadata);

        using var session = new GameSession(host, gate, new[] { startup });
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.Apply(questKey, QuestNative.Start);

        Assert.Equal(new[] { "init" }, hits);

        session.QuestStages.Apply(questKey, QuestNative.Stop);
        session.QuestStages.Apply(questKey, QuestNative.Stop);

        Assert.Equal(new[] { "init", "shutdown" }, hits);
    }

    [Fact]
    public void AQuestScriptKeepsRunningAfterItUpdatesAnObjectiveGlobal()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form", null),
            TestHosts.Stub("Quest", "Form", "bool Function UpdateCurrentInstanceGlobal(Form aUpdateGlobal) native"),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("CountingQuestScript",
                "Scriptname CountingQuestScript extends Quest\n" +
                "Event OnQuestInit()\n" +
                "  If UpdateCurrentInstanceGlobal(Self)\n" +
                "    Probe.Hit(\"updated\")\n" +
                "  EndIf\n" +
                "  Probe.Hit(\"after\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        const string questKey = "000804:Test.esm";
        var none = Array.Empty<QuestStartupProperty>();
        var metadata = new QuestStartupMetadata(none, "", none, Array.Empty<QuestStartupFragment>(),
            Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(), none);
        var startup = new QuestStartupInput(questKey, true, new[] { "CountingQuestScript" }, 0, 0, "Test.esm", Metadata: metadata);

        using var session = new GameSession(host, gate, new[] { startup });
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.Apply(questKey, QuestNative.Start);

        Assert.Equal(new[] { "updated", "after" }, hits);
    }

    [Fact]
    public void NewGameQuestsCanStartOneStepAtATime()
    {
        var gate = TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("owner.engine_identity", "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"));
        var hits = new List<string>();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Quest", null),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("StepQuestScript",
                "Scriptname StepQuestScript extends Quest\n" +
                "Event OnQuestInit()\n" +
                "  Probe.Hit(\"init\")\n" +
                "EndEvent\n")));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            hits.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        string[] keys = ["000801:Test.esm", "000802:Test.esm", "000803:Test.esm"];
        var none = Array.Empty<QuestStartupProperty>();
        var metadata = new QuestStartupMetadata(none, "", none, Array.Empty<QuestStartupFragment>(),
            Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(), none);
        var startup = Array.ConvertAll(keys, key =>
            new QuestStartupInput(key, true, new[] { "StepQuestScript" }, 0, 0, "Test.esm", Metadata: metadata));

        using var session = new GameSession(host, gate, startup);
        session.BindQuestNatives(keys);
        using var steps = session.StartNewGameSteps().GetEnumerator();

        Assert.True(steps.MoveNext());
        Assert.Null(steps.Current);
        Assert.True(session.StartingNewGame);
        Assert.Empty(hits);

        QuestStartupResult? result = null;
        var count = 1;
        while (steps.MoveNext())
        {
            result = steps.Current;
            count++;
        }

        Assert.True(count > keys.Length);
        Assert.True(result!.Applied);
        Assert.Equal(keys.Length, result.Started);
        Assert.Equal(new[] { "init", "init", "init" }, hits);
        Assert.False(session.StartingNewGame);
        Assert.All(keys, key => Assert.Equal(QuestState.Running, session.QuestStages.StateOf(key)));
    }
}
