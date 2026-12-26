using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class QuestEventRelayTests
{
    [Fact]
    public void StageAndItemEventsReachQuestAliasAndRemoteListeners()
    {
        const string questKey = "01ED86:Fallout4.esm";
        const string actorRefKey = "001A2B3C:Fallout4.esm";
        var gate = TestHosts.DefaultGate();
        var heard = new List<string>();
        var host = TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form"),
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("ReferenceAlias"),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("StageQuest", "Scriptname StageQuest extends Quest\n" +
                "Event OnStageSet(int auiStageID, int auiItemID)\n  Probe.Hit(\"own\")\nEndEvent\n"),
            new ScriptSpec("StageListener", "Scriptname StageListener extends Form\n" +
                "Event Quest.OnStageSet(Quest akSender, int auiStageID, int auiItemID)\n  Probe.Hit(\"remote\")\nEndEvent\n"),
            new ScriptSpec("ItemAlias", "Scriptname ItemAlias extends ReferenceAlias\n" +
                "Event OnItemAdded(Form akBaseItem, int aiItemCount, ObjectReference akItemReference, ObjectReference akSourceContainer)\n" +
                "  Probe.Hit(\"alias-item\")\nEndEvent\n"));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            heard.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(),
            new[] { 42 }, new[] { new QuestStartupAliasScript(42, "ItemAlias") }, Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(questKey, true, new[] { "StageQuest" }, 0, 1, "Fallout4.esm", Metadata: metadata);
        using var session = new GameSession(host, gate, new[] { startup });
        var registrations = new EventRegistrations();
        session.RemoteEventRegistrations = registrations;
        session.ResolveQuestAlias = (_, aliasId) => aliasId == 42 ? actorRefKey : null;
        session.BindQuestNatives(new[] { questKey });
        Assert.True(session.StartNewGame().Applied);
        session.QuestStages.Apply(questKey, QuestNative.Start);
        var listener = host.Attach("StageListener");
        Assert.True(host.Initialize(listener).Completed);
        registrations.Add(listener, "RemoteEvent", $"{questKey}|OnStageSet");
        registrations.Add(host.Instances.Single(instance => instance.ScriptName == "ItemAlias"),
            ScriptEventNativeAdapters.InventoryFilterKind, "none");

        session.QuestStages.Apply(questKey, QuestNative.SetStage, 10);
        session.QuestStages.Apply(questKey, QuestNative.SetStage, 10);
        var items = new ReferenceItemEvents(registrations);
        items.ItemAdded(actorRefKey, "000B02:Fallout4.esm", 1, null);
        items.Drain(host);

        Assert.Equal(new[] { "own", "remote", "alias-item" }, heard);
        Assert.Contains("000A10:Fallout4.esm", Listening(session, registrations, listener));
    }

    [Fact]
    public void AStartupFlaggedStageStartsAGameTimeTimerThatReachesOnTimerGameTime()
    {
        const string questKey = "01ED86:Fallout4.esm";
        var gate = TestHosts.Gate((ReferenceTimerNativeAdapters.SystemKey, "APPROXIMATED"));
        var heard = new List<string>();
        var host = TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("ScriptObject", null, "Function StartTimerGameTime(float afInterval, int aiTimerID = 0) native"),
            TestHosts.Stub("Form", "ScriptObject"),
            TestHosts.Stub("Quest", "Form"),
            TestHosts.Stub("Probe", null, "Function Hit(string tag) global native"),
            new ScriptSpec("DailyQuest", "Scriptname DailyQuest extends Quest\n" +
                "Event OnStageSet(int auiStageID, int auiItemID)\n  If auiStageID == 10\n    StartTimerGameTime(24.0, 5)\n  EndIf\nEndEvent\n" +
                "Event OnTimerGameTime(int aiTimerID)\n  Probe.Hit(\"daily\")\n  StartTimerGameTime(24.0, 5)\nEndEvent\n"));
        host.RegisterNative(new NativeId("Probe", "Hit"), args =>
        {
            heard.Add(args[0].Text ?? "");
            return PapyrusValue.None;
        });
        var gameTimers = new ScriptTimers(ScriptTimers.GameTimeHandlerName);
        new ReferenceTimerNativeAdapters(host, gate, new ScriptTimers(), gameTimers).Bind();
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(), Array.Empty<QuestStartupFragment>(),
            Array.Empty<int>(), Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>());
        var startup = new QuestStartupInput(questKey, true, new[] { "DailyQuest" }, 0, 0, "Fallout4.esm", Metadata: metadata,
            Stages: new[] { new QuestStartupStage(5, false, 0), new QuestStartupStage(10, true, 0) });
        using var session = new GameSession(host, gate, new[] { startup });
        session.BindQuestNatives(new[] { questKey });

        Assert.True(session.StartNewGame().Applied);

        Assert.Equal(10, session.QuestStages.StageOf(questKey));
        Assert.Equal(1, gameTimers.Count);
        Assert.Equal(0, gameTimers.Deliver(host, 23.0));
        Assert.Empty(heard);
        Assert.Equal(1, gameTimers.Deliver(host, 1.0));
        Assert.Equal(new[] { "daily" }, heard);
        Assert.Equal(1, gameTimers.Count);
        Assert.Equal(1, gameTimers.Deliver(host, 24.0));
        Assert.Equal(new[] { "daily", "daily" }, heard);
    }

    private static IReadOnlySet<string> Listening(GameSession session, EventRegistrations registrations, ScriptInstance listener)
    {
        registrations.Add(listener, "RemoteEvent", "000A10:Fallout4.esm|OnDeath");
        return session.AliasReferencesHandling("OnDeath");
    }
}
