using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class StartupPriorityAndBudgetTests
{
    private static readonly QuestStartupMetadata EmptyMetadata = new(
        Array.Empty<QuestStartupProperty>(),
        "",
        Array.Empty<QuestStartupProperty>(),
        Array.Empty<QuestStartupFragment>(),
        Array.Empty<int>(),
        Array.Empty<QuestStartupAliasScript>(),
        Array.Empty<QuestStartupProperty>());

    private static QuestStartupInput MakeInput(string quest)
    {
        var plugin = quest[(quest.IndexOf(':') + 1)..];
        return new QuestStartupInput(quest, true, Array.Empty<string>(), 0, 0, plugin, Metadata: EmptyMetadata);
    }

    [Fact]
    public void StartNewGameStepsPrioritizesOpeningQuestThenCoreThenDlc()
    {
        const string opening = "01ED86:Fallout4.esm";
        var inputs = new[]
        {
            MakeInput("000800:DLCRobot.esm"),
            MakeInput("000100:Fallout4.esm"),
            MakeInput("000900:DLCNukaWorld.esm"),
            MakeInput(opening),
            MakeInput("000200:Fallout4.esm"),
            MakeInput("000A00:DLCCoast.esm"),
        };

        var ordered = SessionQuestCoordinator.PrioritizeStartup(inputs, opening);

        Assert.Equal(
            new[]
            {
                opening,
                "000100:Fallout4.esm",
                "000200:Fallout4.esm",
                "000800:DLCRobot.esm",
                "000900:DLCNukaWorld.esm",
                "000A00:DLCCoast.esm",
            },
            ordered.Select(item => item.Quest).ToArray());
    }

    [Fact]
    public void StartNewGameStepsAttachesOpeningQuestBeforeCoreAndDlc()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        var inputs = new[]
        {
            MakeInput("000A00:DLCCoast.esm"),
            MakeInput("000200:Fallout4.esm"),
            MakeInput("000900:DLCNukaWorld.esm"),
            MakeInput(opening),
            MakeInput("000100:Fallout4.esm"),
            MakeInput("000800:DLCRobot.esm"),
        };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, inputs) { OpeningQuest = opening };

        var result = session.StartNewGameSteps().Last();

        Assert.NotNull(result);
        Assert.True(result!.Applied);
        Assert.Equal(
            new[]
            {
                opening,
                "000100:Fallout4.esm",
                "000200:Fallout4.esm",
                "000800:DLCRobot.esm",
                "000900:DLCNukaWorld.esm",
                "000A00:DLCCoast.esm",
            },
            session.Quests.Started.ToArray());
    }

    [Fact]
    public void RunQueuedFragmentsYieldsAfterZeroBudgetAndCompletesAcrossFrames()
    {
        var gate = TestHosts.DefaultGate();
        const string quest = "000123:Fallout4.esm";
        var script = new ScriptSpec("QF_BudgetTest",
            "Scriptname QF_BudgetTest extends Quest\n" +
            "Int Property Count Auto\n" +
            "Function Fragment_10()\n  Count = Count + 1\nEndFunction\n" +
            "Function Fragment_20()\n  Count = Count + 1\nEndFunction\n" +
            "Function Fragment_30()\n  Count = Count + 1\nEndFunction\n");
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"), script);
        var fragments = new[]
        {
            new QuestStartupFragment(10, 0, "QF_BudgetTest", "Fragment_10"),
            new QuestStartupFragment(20, 0, "QF_BudgetTest", "Fragment_20"),
            new QuestStartupFragment(30, 0, "QF_BudgetTest", "Fragment_30"),
        };
        var metadata = new QuestStartupMetadata(
            Array.Empty<QuestStartupProperty>(),
            "QF_BudgetTest",
            Array.Empty<QuestStartupProperty>(),
            fragments,
            Array.Empty<int>(),
            Array.Empty<QuestStartupAliasScript>(),
            Array.Empty<QuestStartupProperty>());
        var input = new QuestStartupInput(quest, true, Array.Empty<string>(), fragments.Length, 0, "Fallout4.esm", Metadata: metadata);
        using var session = new GameSession(host, gate, new[] { input });
        session.StartNewGame();
        session.QuestStages.Apply(quest, QuestNative.SetStage, 10);
        session.QuestStages.Apply(quest, QuestNative.SetStage, 20);
        session.QuestStages.Apply(quest, QuestNative.SetStage, 30);

        Assert.Equal(3, session.QuestStages.QueuedFragments);
        Assert.Equal(1, session.RunQueuedFragments(TimeSpan.Zero));
        Assert.Equal(2, session.QuestStages.QueuedFragments);
        Assert.Equal(1, session.RunQueuedFragments(TimeSpan.Zero));
        Assert.Equal(1, session.QuestStages.QueuedFragments);
        Assert.Equal(1, session.RunQueuedFragments(TimeSpan.Zero));
        Assert.Equal(0, session.QuestStages.QueuedFragments);
        Assert.Equal(3, session.FragmentsRun);
    }

    [Fact]
    public void PapyrusFrameBudgetClampsRemainingAndSkipsStepOnceExpired()
    {
        var budget = TimeSpan.FromMilliseconds(8);

        Assert.Equal(TimeSpan.FromMilliseconds(5), PapyrusFrameBudget.Remaining(TimeSpan.FromMilliseconds(3), budget));
        Assert.True(PapyrusFrameBudget.HasBudget(TimeSpan.FromMilliseconds(3), budget));

        Assert.Equal(TimeSpan.Zero, PapyrusFrameBudget.Remaining(TimeSpan.FromMilliseconds(8), budget));
        Assert.False(PapyrusFrameBudget.HasBudget(TimeSpan.FromMilliseconds(8), budget));

        Assert.Equal(TimeSpan.Zero, PapyrusFrameBudget.Remaining(TimeSpan.FromMilliseconds(15), budget));
        Assert.False(PapyrusFrameBudget.HasBudget(TimeSpan.FromMilliseconds(15), budget));

        Assert.Equal(TimeSpan.Zero, PapyrusFrameBudget.Remaining(TimeSpan.FromMilliseconds(5), TimeSpan.Zero));
        Assert.True(PapyrusFrameBudget.HasBudget(TimeSpan.FromMilliseconds(5), TimeSpan.Zero));
    }

    [Fact]
    public void OnDemandStartupStartsOnlyOpeningQuestAndWakesDormantQuestsOnTouch()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dlcQuest = "000900:DLCNukaWorld.esm";
        const string sideQuest = "000200:Fallout4.esm";
        var inputs = new[]
        {
            MakeInput(dlcQuest),
            MakeInput(sideQuest),
            MakeInput(opening),
        };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, inputs)
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };

        var result = session.StartNewGameSteps().Last();

        Assert.NotNull(result);
        Assert.True(result!.Applied);
        Assert.Equal(new[] { opening }, session.Quests.Started.ToArray());
        Assert.Equal(2, session.DormantStartupCount);
        Assert.True(session.IsDormantQuest(dlcQuest));
        Assert.True(session.IsDormantQuest(sideQuest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(opening));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dlcQuest));

        session.QuestStages.BeforeQuestAccessed?.Invoke(sideQuest);

        Assert.False(session.IsDormantQuest(sideQuest));
        Assert.True(session.IsDormantQuest(dlcQuest));
        Assert.Equal(1, session.DormantStartupCount);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(sideQuest));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dlcQuest));

        Assert.True(session.WakeDormantQuest(dlcQuest));
        Assert.Equal(0, session.DormantStartupCount);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(dlcQuest));
    }

    [Fact]
    public void AStoryEventForcesItsAliasesBeforeTheDormantQuestWakes()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000200:Fallout4.esm";
        const string target = "000999:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(dormant) with { Aliases = 1, Metadata = EmptyMetadata with { Aliases = new[] { 0 } } }, MakeInput(opening) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var forced = new Dictionary<int, string>();
        var forcedWhileDormant = false;
        session.ResolveQuestAlias = (_, alias) => forced.GetValueOrDefault(alias);
        session.ProbeQuestAlias = session.ResolveQuestAlias;
        session.RequiredQuestAliases = _ => new[] { new RequiredAlias(0, "MatchingReferenceEvent", 0) };
        session.ForceQuestAlias = (_, alias, key) =>
        {
            forced[alias] = key;
            forcedWhileDormant = session.IsDormantQuest(dormant);
        };
        session.ClearQuestAliases = _ => forced.Clear();
        session.EventAliasFills = (_, _) => new Dictionary<int, string> { [0] = target };

        var result = session.StartStoryQuest(dormant, StoryEventData.From(StoryEventData.KillActor, Array.Empty<PapyrusValue>()));

        Assert.True(result.Applied);
        Assert.True(forcedWhileDormant);
        Assert.Equal(target, forced[0]);
    }

    [Fact]
    public void CheckingADormantStoryQuestFillsItsAliasesWithoutStartingOrHoldingAnything()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000200:Fallout4.esm";
        const string target = "000999:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(dormant) with { Aliases = 2, Metadata = EmptyMetadata with { Aliases = new[] { 0, 1 } } }, MakeInput(opening) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var fills = new List<AliasFillDef> { new(dormant, 0, true, target) };
        var held = new List<string>();
        var resolver = new QuestAliasResolver(_ => fills, fill => fill.Target) { OnReferenceHeld = held.Add };
        session.ResolveQuestAlias = resolver.Resolve;
        session.ProbeQuestAlias = resolver.Probe;
        session.RequiredQuestAliases = _ => new[] { new RequiredAlias(0, "SpecificReference", 0), new RequiredAlias(1, "SpecificReference", 1) };

        Assert.False(session.CanStartStoryQuest(dormant));
        fills.Add(new AliasFillDef(dormant, 1, true, target));
        Assert.True(session.CanStartStoryQuest(dormant));

        Assert.True(session.IsDormantQuest(dormant));
        Assert.DoesNotContain(dormant, session.Quests.Started);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dormant));
        Assert.Empty(resolver.ActiveSlotsFor(target));
        Assert.Empty(held);
    }

    [Fact]
    public void ParkedStartEnabledQuestsStartOnBudgetedFramesWithoutBeingTouched()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string first = "000200:Fallout4.esm";
        const string second = "000900:DLCNukaWorld.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(second), MakeInput(first), MakeInput(opening) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        session.RunQueuedFragments();
        Assert.Equal(2, session.DormantStartupCount);

        session.RunQueuedFragments(TimeSpan.Zero);
        Assert.Equal(1, session.DormantStartupCount);
        session.RunQueuedFragments(TimeSpan.Zero);

        Assert.Equal(0, session.DormantStartupCount);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(first));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(second));
    }

    [Fact]
    public void ParkedQuestThatCannotStartDoesNotBlockTheRestOfTheQueue()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string broken = "000200:Fallout4.esm";
        const string good = "000900:DLCNukaWorld.esm";
        var brokenInput = MakeInput(broken) with { Scripts = new[] { "MissingQuestScript" } };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { brokenInput, MakeInput(good), MakeInput(opening) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var frame = TimeSpan.FromSeconds(1);

        session.RunQueuedFragments(frame);
        Assert.True(session.IsDormantQuest(good));

        session.RunQueuedFragments(frame);
        session.RunQueuedFragments(frame);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(good));
        Assert.True(session.IsDormantQuest(broken));
        Assert.Equal(1, session.DormantStartupCount);
    }

    [Fact]
    public void ARefusedParkedQuestIsTriedAgainAndCanStart()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string flaky = "000201:Fallout4.esm";
        var input = MakeInput(flaky) with { Scripts = new[] { "FlakyQuestScript" } };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"),
            new ScriptSpec("FlakyQuestScript", TestHosts.FailingOnInitSource("FlakyQuestScript")));
        var calls = 0;
        host.RegisterNative(TestHosts.BoomNative("FlakyQuestScript"),
            _ => calls++ == 0 ? throw new InvalidOperationException("boom") : PapyrusValue.None);
        using var session = new GameSession(host, gate, new[] { input, MakeInput(opening) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var frame = TimeSpan.FromSeconds(1);

        session.RunQueuedFragments(frame);
        Assert.True(session.IsDormantQuest(flaky));

        session.RunQueuedFragments(frame);
        session.RunQueuedFragments(frame);
        Assert.False(session.IsDormantQuest(flaky));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void LoadingASaveDropsStageEventsStillWaitingForScripts()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000308:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Quest", "Form", "Bool Function IsRunning() native"),
            TestHosts.Stub("Probe", null, "Quest Function Target() global native"),
            new ScriptSpec("Checker", "Scriptname Checker\nBool Function Check()\n  Return Probe.Target().IsRunning()\nEndFunction\n"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(dormant) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);
        host.RegisterNative(new NativeId("Probe", "Target"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(
                OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm(dormant)) { ScriptType = "Quest" }));
        host.RegisterNative(new NativeId("Quest", "IsRunning"),
            (_, _) => PapyrusValue.FromBool(live.IsQuestRunning(dormant)), NativeTargetKind.EngineObject, "Quest");
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var checker = host.Attach("Checker");
        Assert.True(host.Initialize(checker).Completed);
        Assert.True(host.RunEvent(checker, "Check").Completed);
        session.QuestStages.Apply(dormant, QuestNative.SetStage, 10);
        Assert.Contains(session.CaptureDormantStartup().Held, held => held.Stage);

        SessionRestore.Apply(session, null, null, new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(opening, QuestState.Running, null, Array.Empty<int>()),
        }));

        Assert.DoesNotContain(session.CaptureDormantStartup().Held, held => held.Stage);
    }

    [Fact]
    public void LiveQuestSceneServiceWakesDormantQuestOnReadAndPreservesDormancyAcrossStartGameQuests()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormantA = "000201:Fallout4.esm";
        const string dormantB = "000202:DLCNukaWorld.esm";
        var inputs = new[] { MakeInput(opening), MakeInput(dormantA), MakeInput(dormantB) };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, inputs)
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(dormantA));
        Assert.True(session.IsDormantQuest(dormantB));

        session.StartGameQuests(new HashSet<string>(StringComparer.Ordinal) { opening });
        Assert.True(session.IsDormantQuest(dormantA));
        Assert.True(session.IsDormantQuest(dormantB));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dormantA));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dormantB));

        Assert.True(live.IsQuestRunning(dormantA));
        Assert.False(session.IsDormantQuest(dormantA));
        Assert.True(session.IsDormantQuest(dormantB));
    }

    [Fact]
    public void FailedDormantWakeRemainsRetryableAndDoesNotReportStartSuccess()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string missingScriptQuest = "000301:Fallout4.esm";
        var missingInput = MakeInput(missingScriptQuest) with { Scripts = new[] { "MissingQuestScript" } };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), missingInput })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(missingScriptQuest));

        var failuresBeforeWake = session.QuestStartFailures.Count;
        Assert.False(session.WakeDormantQuest(missingScriptQuest));
        Assert.True(session.IsDormantQuest(missingScriptQuest));
        Assert.Equal(failuresBeforeWake + 1, session.QuestStartFailures.Count);

        var explicitStart = session.StartQuest(missingScriptQuest);
        Assert.False(explicitStart.Applied);
        Assert.True(session.IsDormantQuest(missingScriptQuest));
    }

    [Fact]
    public void StartingGameQuestsAgainDoesNotQueueAModWakeTwice()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string modQuest = "000301:Mod.esp";
        var missingInput = MakeInput(modQuest) with { Scripts = new[] { "MissingQuestScript" } };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), missingInput })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
            VanillaPlugins = new[] { "Fallout4.esm" },
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        session.StartGameQuests(new HashSet<string>(StringComparer.Ordinal) { opening });
        var failuresBeforeWake = session.QuestStartFailures.Count;

        for (var frame = 0; frame < 4; frame++) session.RunQueuedFragments(TimeSpan.Zero);

        Assert.Equal(failuresBeforeWake + 1, session.QuestStartFailures.Count);
        Assert.True(session.IsDormantQuest(modQuest));
    }

    [Fact]
    public void ASaveRestoreWithNoKnownOpeningQuestStillDefersUnrecordedQuests()
    {
        var gate = TestHosts.DefaultGate();
        const string first = "000210:Fallout4.esm";
        const string second = "000211:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(first), MakeInput(second) })
        {
            OnDemandStartup = true,
        };

        session.StartGameQuests();

        Assert.Equal(2, session.DormantStartupCount);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(first));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(second));
    }

    [Fact]
    public void ASaveRestoreWithNoKnownOpeningQuestStillStopsQuestsTheSaveDidNotRun()
    {
        var gate = TestHosts.DefaultGate();
        const string first = "000210:Fallout4.esm";
        const string second = "000211:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(first), MakeInput(second) })
        {
            OnDemandStartup = true,
        };
        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var stopped = new List<string>();

        var failures = session.StopQuestsAbsentFrom(new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal), stopped);

        Assert.Empty(failures);
        Assert.Equal(new[] { first, second }, stopped.OrderBy(quest => quest, StringComparer.Ordinal));
    }

    [Fact]
    public void SaveLoadRollbackRestoresDormantQuestWakeOnAccess()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000302:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(dormant) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(dormant));

        var saveStages = new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(opening, QuestState.Running, null, Array.Empty<int>()),
            new QuestStateEntry(dormant, QuestState.Running, null, Array.Empty<int>()),
        });
        var transaction = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        SessionRestore.Register(transaction, session, null, null, saveStages);
        transaction.Add(OpenCommonwealth.Services.Papyrus.Save.LoadStage.Scripts, "synthetic failure",
            () => throw new InvalidOperationException("forced rollback"), null, OpenCommonwealth.Services.Papyrus.Save.LoadStage.Quests);

        var runResult = transaction.Run();
        Assert.False(runResult.Succeeded);
        Assert.True(session.IsDormantQuest(dormant));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dormant));

        Assert.True(live.IsQuestRunning(dormant));
        Assert.False(session.IsDormantQuest(dormant));
    }

    [Fact]
    public void SaveLoadRestoreClearsDormantEntryForExplicitlyRecordedNotStartedQuest()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000303:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(dormant) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(dormant));

        var saveStages = new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(opening, QuestState.Running, null, Array.Empty<int>()),
            new QuestStateEntry(dormant, QuestState.NotStarted, null, Array.Empty<int>()),
        });
        SessionRestore.Apply(session, null, null, saveStages);

        Assert.False(session.IsDormantQuest(dormant));
        Assert.False(live.IsQuestRunning(dormant));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dormant));
    }

    [Fact]
    public void NonStartGameEnabledQuestStaysOutOfDormantRegistryAndCanStartExplicitly()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string nonSge = "000304:Fallout4.esm";
        var nonSgeInput = MakeInput(nonSge) with { StartGameEnabled = false };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), nonSgeInput })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.False(session.IsDormantQuest(nonSge));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(nonSge));

        var started = session.StartQuest(nonSge);
        Assert.True(started.Applied);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(nonSge));
    }

    [Fact]
    public void LoadingOpeningOnlySaveAfterWakingDormantQuestAbandonsAttachmentAndRestoresDormancy()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000305:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(dormant) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(dormant));
        var openingOnlySnapshot = session.QuestStages.Capture();

        Assert.True(session.WakeDormantQuest(dormant));
        Assert.Contains(dormant, session.Quests.Started);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(dormant));

        SessionRestore.Apply(session, null, null, openingOnlySnapshot);

        Assert.DoesNotContain(dormant, session.Quests.Started);
        Assert.True(session.IsDormantQuest(dormant));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dormant));
    }

    [Fact]
    public void PapyrusScriptCallingIsRunningOnDormantQuestWakesSafelyInsideNativeCallback()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dormant = "000306:Fallout4.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Quest", "Form", "Bool Function IsRunning() native"),
            TestHosts.Stub("Probe", null, "Quest Function Target() global native"),
            new ScriptSpec("Checker", "Scriptname Checker\nBool Function Check()\n  Return Probe.Target().IsRunning()\nEndFunction\n"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(dormant) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);
        host.RegisterNative(new OpenCommonwealth.Services.Papyrus.Vm.NativeId("Probe", "Target"),
            _ => OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue.FromObject(
                new OpenCommonwealth.Services.Papyrus.Vm.EngineObjectReference(
                    OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm(dormant)) { ScriptType = "Quest" }));
        host.RegisterNative(new OpenCommonwealth.Services.Papyrus.Vm.NativeId("Quest", "IsRunning"),
            (self, _) =>
            {
                var key = (self.Reference as OpenCommonwealth.Services.Papyrus.Vm.EngineObjectReference)?.Owner?.BaseFormKey ?? "";
                return OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue.FromBool(live.IsQuestRunning(key));
            }, OpenCommonwealth.Services.Papyrus.Vm.NativeTargetKind.EngineObject, "Quest");

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(dormant));

        var checker = host.Attach("Checker");
        Assert.True(host.Initialize(checker).Completed);
        var result = host.RunEvent(checker, "Check");
        Assert.True(result.Completed, result.Message);
        Assert.Equal(OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue.FromBool(true), result.Value);
        Assert.False(session.IsDormantQuest(dormant));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(dormant));

        session.TickScenes(() => { });
        Assert.Contains(dormant, session.Quests.Started);
    }

    [Fact]
    public void FailedDeferredInCallbackWakeRestoresDormancyForRetry()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string missing = "000307:Fallout4.esm";
        var missingInput = MakeInput(missing) with { Scripts = new[] { "MissingQuestScript" } };
        var host = TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("Quest", "Form", "Bool Function IsRunning() native"),
            TestHosts.Stub("Probe", null, "Quest Function Target() global native"),
            new ScriptSpec("Checker", "Scriptname Checker\nBool Function Check()\n  Return Probe.Target().IsRunning()\nEndFunction\n"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), missingInput })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);
        host.RegisterNative(new OpenCommonwealth.Services.Papyrus.Vm.NativeId("Probe", "Target"),
            _ => OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue.FromObject(
                new OpenCommonwealth.Services.Papyrus.Vm.EngineObjectReference(
                    OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm(missing)) { ScriptType = "Quest" }));
        host.RegisterNative(new OpenCommonwealth.Services.Papyrus.Vm.NativeId("Quest", "IsRunning"),
            (self, _) =>
            {
                var key = (self.Reference as OpenCommonwealth.Services.Papyrus.Vm.EngineObjectReference)?.Owner?.BaseFormKey ?? "";
                return OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue.FromBool(live.IsQuestRunning(key));
            }, OpenCommonwealth.Services.Papyrus.Vm.NativeTargetKind.EngineObject, "Quest");

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        var checker = host.Attach("Checker");
        Assert.True(host.Initialize(checker).Completed);
        Assert.True(host.RunEvent(checker, "Check").Completed);

        session.TickScenes(() => { });
        Assert.DoesNotContain(missing, session.Quests.Started);
        Assert.True(session.IsDormantQuest(missing));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(missing));
        Assert.False(live.IsQuestRunning(missing));
        Assert.Equal(0, live.GetQuestStage(missing));
    }

    [Fact]
    public void OnDemandStartupParksAllSgeQuestsWhenOpeningQuestIsNotInQuestStartup()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string baseQuest = "000210:Fallout4.esm";
        const string dlcQuest = "000910:DLCNukaWorld.esm";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(baseQuest), MakeInput(dlcQuest) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
        };
        var live = new LiveQuestSceneService(() => session, () => null, () => null);

        var result = session.StartNewGameSteps().Last();
        Assert.NotNull(result);
        Assert.True(result!.Applied);
        Assert.Empty(session.Quests.Started);
        Assert.Equal(2, session.DormantStartupCount);
        Assert.True(session.IsDormantQuest(baseQuest));
        Assert.True(session.IsDormantQuest(dlcQuest));

        session.StartGameQuests();
        Assert.Equal(2, session.DormantStartupCount);
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(baseQuest));
        Assert.Equal(QuestState.NotStarted, session.QuestStages.StateOf(dlcQuest));

        Assert.True(live.IsQuestRunning(baseQuest));
        Assert.False(session.IsDormantQuest(baseQuest));
        Assert.True(session.IsDormantQuest(dlcQuest));
    }

    [Fact]
    public void ModQuestsWakeOnePerPumpBeforeParkedVanillaQuestsStart()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string dlcQuest = "000900:DLCNukaWorld.esm";
        const string modA = "000800:ModA.esp";
        const string modB = "000801:ModB.esl";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(dlcQuest), MakeInput(modA), MakeInput(modB) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
            VanillaPlugins = new[] { "Fallout4.esm", "dlcnukaworld.esm" },
        };

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.Equal(3, session.DormantStartupCount);

        session.RunQueuedFragments();
        Assert.Equal(3, session.DormantStartupCount);

        session.RunQueuedFragments(TimeSpan.Zero);
        Assert.Equal(2, session.DormantStartupCount);

        session.RunQueuedFragments(TimeSpan.Zero);
        Assert.Equal(1, session.DormantStartupCount);
        Assert.True(session.IsDormantQuest(dlcQuest));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(modA));
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(modB));

        session.RunQueuedFragments(TimeSpan.Zero);
        Assert.Equal(0, session.DormantStartupCount);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(dlcQuest));
    }

    [Fact]
    public void SaveLoadRollbackDoesNotReplayConsumedModWakeAttempt()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string modQuest = "000810:ModA.esp";
        var missingInput = MakeInput(modQuest) with { Scripts = new[] { "MissingQuestScript" } };
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), missingInput })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
            VanillaPlugins = new[] { "Fallout4.esm" },
        };

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        session.RunQueuedFragments(TimeSpan.Zero);
        Assert.True(session.IsDormantQuest(modQuest));

        var saveStages = new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(opening, QuestState.Running, null, Array.Empty<int>()),
        });
        var transaction = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        SessionRestore.Register(transaction, session, null, null, saveStages);
        transaction.Add(OpenCommonwealth.Services.Papyrus.Save.LoadStage.Scripts, "synthetic failure",
            () => throw new InvalidOperationException("forced rollback"), null, OpenCommonwealth.Services.Papyrus.Save.LoadStage.Quests);
        Assert.False(transaction.Run().Succeeded);
        Assert.True(session.IsDormantQuest(modQuest));

        var failuresAfterRollback = session.QuestStartFailures.Count;
        session.RunQueuedFragments(TimeSpan.Zero);
        Assert.Equal(failuresAfterRollback, session.QuestStartFailures.Count);
        Assert.True(session.IsDormantQuest(modQuest));
    }

    [Fact]
    public void SaveLoadRollbackKeepsAPendingModWake()
    {
        var gate = TestHosts.DefaultGate();
        const string opening = "01ED86:Fallout4.esm";
        const string modQuest = "000800:ModA.esp";
        var host = TestHosts.Create(HostKind.Radicle, gate, TestHosts.Stub("Form"), TestHosts.Stub("Quest", "Form"));
        using var session = new GameSession(host, gate, new[] { MakeInput(opening), MakeInput(modQuest) })
        {
            OpeningQuest = opening,
            OnDemandStartup = true,
            VanillaPlugins = new[] { "Fallout4.esm" },
        };

        Assert.True(session.StartNewGameSteps().Last()!.Applied);
        Assert.True(session.IsDormantQuest(modQuest));

        var saveStages = new QuestStateSnapshot(new[]
        {
            new QuestStateEntry(opening, QuestState.Running, null, Array.Empty<int>()),
        });
        var transaction = new OpenCommonwealth.Services.Papyrus.Save.LoadTransaction();
        SessionRestore.Register(transaction, session, null, null, saveStages);
        transaction.Add(OpenCommonwealth.Services.Papyrus.Save.LoadStage.Scripts, "synthetic failure",
            () => throw new InvalidOperationException("forced rollback"), null, OpenCommonwealth.Services.Papyrus.Save.LoadStage.Quests);
        Assert.False(transaction.Run().Succeeded);

        for (int pump = 0; pump < 3; pump++)
            session.RunQueuedFragments(TimeSpan.Zero);
        Assert.Equal(QuestState.Running, session.QuestStages.StateOf(modQuest));
    }
}
