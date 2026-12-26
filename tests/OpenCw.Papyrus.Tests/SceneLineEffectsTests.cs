using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class SceneLineEffectsTests
{
    const string Quest = "000800:Quests.esp";

    static readonly InfoVmadParse NoRows = new(null, [], [], null);

    static QuestStateMachine Machine(bool running = true)
    {
        var machine = new QuestStateMachine(TestHosts.Gate(
            new[] { QuestStateMachine.LifecycleKey, QuestRuntime.FragmentTimingKey }.Select(key => (key, "ENGINE_POLICY")).ToArray()));
        if (running)
            Assert.True(machine.Apply(Quest, QuestNative.Start));
        return machine;
    }

    static (bool Completed, string Detail) Completes(InfoFragmentRow row) => (true, "completed");

    [Fact]
    public void TheBeginStageIsSetAtOnceAndTheEndStageOnlyWhenTheLineEnds()
    {
        var machine = Machine();
        var warnings = new List<string>();

        var finish = SceneLineEffects.Begin(machine, Quest, 10, 30, NoRows, Completes, null, false, warnings.Add);

        Assert.Equal(10, machine.StageOf(Quest));
        finish();
        Assert.Equal(30, machine.StageOf(Quest));
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData(Quest)]
    [InlineData(null)]
    public void AStageThatCannotBeSetIsReported(string? quest)
    {
        var machine = Machine(running: false);
        var warnings = new List<string>();

        SceneLineEffects.Begin(machine, quest, 10, null, NoRows, Completes, null, false, warnings.Add);

        Assert.Equal(0, machine.StageOf(Quest));
        Assert.Contains("stage 10", Assert.Single(warnings));
    }

    [Fact]
    public void EachFragmentRunsOnItsOwnSideAndARefusalIsReported()
    {
        var parse = new InfoVmadParse("F_Info", [],
            [new InfoFragmentRow(false, "F_Info", "Fragment_Begin"), new InfoFragmentRow(true, "F_Info", "Fragment_End")], null);
        var calls = new List<string>();
        var warnings = new List<string>();

        var finish = SceneLineEffects.Begin(Machine(), Quest, null, null, parse,
            row => { calls.Add(row.Function); return (false, "refused " + row.Function); }, null, false, warnings.Add);

        Assert.Equal(new[] { "Fragment_Begin" }, calls);
        finish();
        Assert.Equal(new[] { "Fragment_Begin", "Fragment_End" }, calls);
        Assert.Equal(new[] { "refused Fragment_Begin", "refused Fragment_End" }, warnings);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void TheNextSceneStartsOnTheSideTheFlagNames(bool onEnd, int startsAtBegin)
    {
        var starts = 0;

        var finish = SceneLineEffects.Begin(Machine(), Quest, null, null, NoRows, Completes, () => starts++, onEnd, _ => { });

        Assert.Equal(startsAtBegin, starts);
        finish();
        Assert.Equal(1, starts);
    }
}
