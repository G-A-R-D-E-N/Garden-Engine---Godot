namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using QuestRuntime = OpenCommonwealth.Services.Papyrus.Quest.QuestRuntime;
using QuestStartupInput = OpenCommonwealth.Services.Papyrus.Quest.QuestStartupInput;

public sealed class StoryEventRaiseTests : HostFixture
{
    private const string Quest = "000800:QuestProbe.esp";
    private const string Killer = "000802:QuestProbe.esp";

    private static PapyrusValue Reference(string key) => PapyrusValue.FromObject(new EngineObjectReference(key));

    [Fact]
    public void AKillEventExposesItsMembersWhileDispatching()
    {
        var quest = new FormKey("QuestProbe.esp", 0x800u);
        var tree = new StoryManagerTree(new[]
        {
            StoryTreeNode.Event(StoryEventData.KillActor, new[] { 1 }),
            StoryTreeNode.Quest(new[] { new StoryQuestEntry(quest, null) }),
        }, new[] { 0 });
        var queue = new StoryEventQueue();
        PapyrusValue? seen = null;
        var context = new StoryDispatchContext((_, _) => RuleVerdict.True, _ => false, () => 0, _ =>
        {
            if (queue.Dispatching!.TryGet(StoryEventData.MemberCode("R2"), out var value)) seen = value;
            return true;
        });
        var names = new List<string>();

        Assert.True(queue.Enqueue(tree, StoryEventData.KillActor, "OnKillActor", new[] { Reference("000801:QuestProbe.esp"), Reference(Killer) }, context));
        queue.Drain(_ => true, (_, name, _) => names.Add(name));

        Assert.Equal(Killer, Assert.IsType<EngineObjectReference>(seen!.Value.Reference).Identity);
        Assert.Equal("OnKillActor", Assert.Single(names));
        Assert.Null(queue.Dispatching);
    }

    [Fact]
    public void EventFillsSatisfyARequiredAliasAndAreForcedBeforeTheQuestStarts()
    {
        var gate = TestHosts.Gate(
            (QuestRuntime.StartupOrderingKey, "ENGINE_POLICY"), (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY"),
            (QuestRuntime.AliasFillKey, "ENGINE_POLICY"), (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            ("vmad.value_binding", "ENGINE_POLICY"), ("owner.engine_identity", "ENGINE_POLICY"));
        var host = Track(TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form")));
        using var session = new GameSession(host, gate, Array.Empty<QuestStartupInput>());
        session.DecodeQuest = _ => new QuestStartupInput(Quest, false, Array.Empty<string>(), 0, 1, "QuestProbe.esp",
            Metadata: new QuestStartupMetadata(Array.Empty<QuestStartupProperty>(), "", Array.Empty<QuestStartupProperty>(),
                Array.Empty<QuestStartupFragment>(), new[] { 0 }, Array.Empty<QuestStartupAliasScript>(), Array.Empty<QuestStartupProperty>()));
        var forced = new Dictionary<int, string>();
        session.RequiredQuestAliases = _ => new[] { new RequiredAlias(0, "MatchingReferenceEvent", 0), new RequiredAlias(1, "ForcedReference", 1) };
        var held = new HashSet<int>();
        Func<string, int, string?> probe = (_, alias) => forced.TryGetValue(alias, out var key) ? key : alias == 1 ? Killer : null;
        session.ProbeQuestAlias = probe;
        session.ResolveQuestAlias = (owner, alias) => { held.Add(alias); return probe(owner, alias); };
        session.QuestHoldsAliases = _ => forced.Count > 0;
        session.ForceQuestAlias = (_, alias, key) => forced[alias] = key;
        session.ClearQuestAliases = _ => forced.Clear();
        session.EventAliasFills = (_, _) => new Dictionary<int, string> { [0] = Killer };
        var data = StoryEventData.From(StoryEventData.KillActor, Array.Empty<PapyrusValue>());

        Assert.False(session.CanStartStoryQuest(Quest));
        Assert.True(session.CanStartStoryQuest(Quest, data));
        Assert.True(session.StartStoryQuest(Quest, data).Applied);
        Assert.Equal(Killer, forced[0]);
        Assert.Contains(1, held);
    }

    [Fact]
    public void ARepeatedAttackIsReportedOnce()
    {
        var ledger = new CrimeLedger();
        var reported = 0;
        ledger.Reported += (_, _, _) => reported++;

        ledger.Report(CrimeKind.Attack, Killer, Killer, 1, Killer, witnessed: false);
        ledger.Report(CrimeKind.Attack, Killer, Killer, 1, Killer, witnessed: false);

        Assert.Equal(1, reported);
    }
}
}
