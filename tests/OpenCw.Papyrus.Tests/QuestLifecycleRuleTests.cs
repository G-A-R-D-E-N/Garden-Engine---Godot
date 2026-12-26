using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class QuestLifecycleRuleTests
{
    private const string Quest = "000800:Test.esm";

    private static QuestStateMachine Machine(bool startGameEnabled = false)
    {
        var machine = new QuestStateMachine(TestHosts.Gate(
            (QuestStateMachine.LifecycleKey, "ENGINE_POLICY"),
            (QuestRuntime.FragmentTimingKey, "ENGINE_POLICY")));
        machine.BindFragments(Quest, new[]
        {
            new QuestStartupFragment(200, 0, "QF_Probe", "Fragment_Stage_0200_Item_00"),
            new QuestStartupFragment(300, 0, "QF_Probe", "Fragment_Stage_0300_Item_00"),
        });
        machine.StageRules = _ => new QuestStageRules(new HashSet<int> { 10, 200, 300 }, false, new[] { 300, 200 }, startGameEnabled);
        return machine;
    }

    [Fact]
    public void SettingALowerStageMarksItDoneAndKeepsTheCurrentStage()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 300));

        Assert.True(machine.Apply(Quest, QuestNative.SetStage, 10));

        Assert.Equal(300, machine.StageOf(Quest));
        Assert.True(machine.StageDone(Quest, 10));
    }

    [Fact]
    public void StopRunsTheShutdownStagesBeforeTheQuestCountsAsStopped()
    {
        var machine = Machine();
        var stopped = 0;
        machine.QuestStopped += _ => stopped++;
        Assert.True(machine.Apply(Quest, QuestNative.Start));

        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.Equal(QuestState.Stopping, machine.StateOf(Quest));
        Assert.False(machine.Apply(Quest, QuestNative.SetStage, 10));
        Assert.False(machine.StageDone(Quest, 300));
        Assert.Empty(machine.RunningQuests());
        Assert.Equal(new[] { Quest }, machine.RunningOrStoppingQuests());

        machine.AdvanceShutdowns(_ => false);
        Assert.Equal(new[] { 300, 200 }, machine.Capture().QueuedOrEmpty.Select(fragment => fragment.Stage));
        machine.AdvanceShutdowns(_ => false);
        Assert.Equal(QuestState.Stopping, machine.StateOf(Quest));
        Assert.Equal(0, stopped);

        machine.TakeQueuedFragments();
        machine.AdvanceShutdowns(_ => true);
        Assert.Equal(QuestState.Stopping, machine.StateOf(Quest));
        machine.AdvanceShutdowns(_ => false);
        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));
        Assert.Equal(1, stopped);
    }

    [Fact]
    public void ASaveMadeWhileStoppingResumesAndAStartWaitsForTheShutdown()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.True(machine.Apply(Quest, QuestNative.Start));

        var restored = Machine();
        restored.Restore(QuestStateSave.Deserialize(QuestStateSave.Serialize(machine.Capture())));
        Assert.Equal(QuestState.Stopping, restored.StateOf(Quest));
        var stopped = 0;
        restored.QuestStopped += _ => stopped++;

        restored.AdvanceShutdowns(_ => false);
        Assert.True(restored.StageDone(Quest, 200));
        restored.TakeQueuedFragments();
        restored.AdvanceShutdowns(_ => false);

        Assert.Equal(1, stopped);
        Assert.Equal(QuestState.Running, restored.StateOf(Quest));
    }

    [Fact]
    public void AStartAskedForByAnEarlierShutdownStageIsKept()
    {
        const string Other = "000801:Test.esm";
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Other, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.True(machine.Apply(Other, QuestNative.Stop));
        machine.StageSet += (quest, _, _) => { if (quest == Quest) machine.Apply(Other, QuestNative.Start); };

        for (var pass = 0; pass < 3; pass++)
        {
            machine.TakeQueuedFragments();
            machine.AdvanceShutdowns(_ => false);
        }

        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));
        Assert.Equal(QuestState.Running, machine.StateOf(Other));
    }

    [Theory]
    [InlineData(QuestNative.Stop, QuestState.Stopped)]
    [InlineData(QuestNative.Reset, QuestState.NotStarted)]
    public void AStopListenerThatRestartsTheQuestLetsTheLaterOnesDropTheOldRunFirst(QuestNative native, QuestState ended)
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, native));
        var asked = false;
        var seen = new List<QuestState>();
        machine.QuestStopped += quest =>
        {
            if (asked) return;
            asked = true;
            Assert.True(machine.Apply(quest, QuestNative.Start));
            Assert.Equal(QuestState.Running, machine.StateOf(quest));
            Assert.True(machine.Apply(quest, QuestNative.SetStage, 10));
        };
        machine.QuestStopped += quest => seen.Add(machine.StateOf(quest));

        for (var pass = 0; pass < 3; pass++)
        {
            machine.TakeQueuedFragments();
            machine.AdvanceShutdowns(_ => false);
        }

        Assert.Equal(new[] { ended }, seen);
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
        Assert.True(machine.StageDone(Quest, 10));
    }

    private static void FinishShutdowns(QuestStateMachine machine)
    {
        for (var pass = 0; pass < 6; pass++)
        {
            machine.TakeQueuedFragments();
            machine.AdvanceShutdowns(_ => false);
        }
    }

    [Fact]
    public void ASecondStopListenerThatRestartsTheQuestKeepsItsProgress()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        var started = new List<bool>();
        machine.QuestStopped += quest => started.Add(machine.Apply(quest, QuestNative.Start));
        machine.QuestStopped += quest =>
        {
            started.Add(machine.Apply(quest, QuestNative.Start));
            Assert.True(machine.Apply(quest, QuestNative.SetStage, 10));
        };

        FinishShutdowns(machine);

        Assert.Equal(new[] { true, false }, started);
        Assert.True(machine.StageDone(Quest, 10));
    }

    [Fact]
    public void ARestartFromAStopListenerStillDropsTheResetRun()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        var resets = 0;
        var atRestart = new List<(int Resets, bool OldStageDone)>();
        machine.QuestReset += _ => resets++;
        machine.QuestStopped += quest =>
        {
            Assert.True(machine.Apply(quest, QuestNative.Start));
            atRestart.Add((resets, machine.StageDone(quest, 300)));
        };

        FinishShutdowns(machine);

        Assert.Equal(new[] { (1, false) }, atRestart);
        Assert.Equal(1, resets);
        Assert.Equal(QuestState.Running, machine.StateOf(Quest));
    }

    [Fact]
    public void AStopListenerThatThrowsDoesNotKeepTheResetRun()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        var resets = 0;
        machine.QuestReset += _ => resets++;
        machine.QuestStopped += _ => throw new InvalidOperationException("listener");

        Assert.Throws<InvalidOperationException>(() => FinishShutdowns(machine));

        Assert.Equal(1, resets);
        Assert.False(machine.StageDone(Quest, 300));
    }

    [Fact]
    public void AResetCleanupThatAlsoThrowsKeepsTheStopListenerException()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        machine.QuestReset += _ => throw new InvalidOperationException("cleanup");
        machine.QuestStopped += _ => throw new InvalidOperationException("listener");

        var error = Assert.Throws<InvalidOperationException>(() => FinishShutdowns(machine));

        Assert.Equal("listener", error.Message);
    }

    [Fact]
    public void ALaterStopFromAStopListenerWinsOverTheSavedStart()
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        Assert.True(machine.Apply(Quest, QuestNative.Stop));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        var asked = false;
        machine.QuestStopped += quest =>
        {
            if (asked) return;
            asked = true;
            Assert.True(machine.Apply(quest, QuestNative.Start));
            Assert.True(machine.Apply(quest, QuestNative.Stop));
        };

        FinishShutdowns(machine);

        Assert.Equal(QuestState.Stopped, machine.StateOf(Quest));
    }

    [Theory]
    [InlineData(QuestNative.Stop)]
    [InlineData(QuestNative.Reset)]
    public void StartingAShutdownEndsTheRunWhoseFragmentsAreInHand(QuestNative native)
    {
        var machine = Machine();
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        var run = machine.EndedRuns(Quest);

        Assert.True(machine.Apply(Quest, native));

        Assert.Equal(QuestState.Stopping, machine.StateOf(Quest));
        Assert.Equal(run + 1, machine.EndedRuns(Quest));
    }

    [Fact]
    public void AQuestResetThroughShutdownStagesIsAnnouncedAgain()
    {
        var machine = Machine();
        var announced = 0;
        machine.QuestAnnounced += _ => announced++;
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        machine.SetObjectiveDisplayed(Quest, 1);

        Assert.True(machine.Apply(Quest, QuestNative.Reset));
        for (var pass = 0; pass < 3; pass++)
        {
            machine.TakeQueuedFragments();
            machine.AdvanceShutdowns(_ => false);
        }
        Assert.Equal(QuestState.NotStarted, machine.StateOf(Quest));
        Assert.True(machine.Apply(Quest, QuestNative.Start));
        machine.SetObjectiveDisplayed(Quest, 1);

        Assert.Equal(2, announced);
    }

    [Theory]
    [InlineData(false, QuestState.Stopping)]
    [InlineData(true, QuestState.NotStarted)]
    public void ResetShutsDownOnlyAQuestThatIsNotStartGameEnabled(bool startGameEnabled, QuestState expected)
    {
        var machine = Machine(startGameEnabled);
        Assert.True(machine.Apply(Quest, QuestNative.Start));

        Assert.True(machine.Apply(Quest, QuestNative.Reset));

        Assert.Equal(expected, machine.StateOf(Quest));
    }
}
