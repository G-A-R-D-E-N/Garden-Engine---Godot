using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class PipBoyQuestListTests
{
    static QuestSnapshot Snap(string id, bool completed = false, bool active = false, bool misc = false) =>
        new(id, id, completed, 10, new[] { new QuestStageLog(10, true, "go") }, null, active, misc);

    [Fact]
    public void An_objective_only_quest_is_listed_and_one_with_nothing_to_show_is_not()
    {
        var model = RecordQuestLog.Build(new[]
        {
            new QuestSnapshot("shown", "Shown", false, 10, System.Array.Empty<QuestStageLog>(), new[] { new QuestObjective("10", "Talk") }),
            new QuestSnapshot("unmarked", "Unmarked", false, 10, System.Array.Empty<QuestStageLog>()),
        });

        var quest = Assert.Single(model.Quests.Visible);
        Assert.Equal("shown", quest.Id);
        Assert.Equal(string.Empty, quest.Description);
        Assert.Equal("Talk", Assert.Single(quest.Objectives).Text);
    }

    [Theory]
    [InlineData(QuestSort.Recent)]
    [InlineData(QuestSort.Name)]
    [InlineData(QuestSort.Group)]
    public void Miscellaneous_quests_follow_the_others_and_completed_quests_come_last(QuestSort sort)
    {
        var model = RecordQuestLog.Build(new[] { Snap("done", completed: true), Snap("misc", misc: true), Snap("main") });
        model.SetStatusFilter(QuestStatusFilter.All);
        model.SetSort(sort);

        Assert.Equal(new[] { "main", "misc", "done" }, model.Quests.Visible.Select(q => q.Id).ToArray());
        Assert.Equal(RecordQuestLog.MiscellaneousGroup, model.Quests.Visible[1].Group);
    }

    [Fact]
    public void Every_active_quest_starts_marked_and_marks_toggle_independently()
    {
        var model = RecordQuestLog.Build(new[] { Snap("a", active: true), Snap("b", active: true), Snap("c"), Snap("done", completed: true, active: true) });
        var events = new System.Collections.Generic.List<QuestEvent>();
        model.TrackedChanged += events.Add;

        Assert.Equal(new[] { "b", "a" }, model.TrackedIds);
        Assert.True(model.Select("quest:c"));
        model.TrackCurrent();
        Assert.True(model.Select("quest:a"));
        model.TrackCurrent();

        Assert.Equal(new[] { "b", "c" }, model.TrackedIds);
        Assert.Equal(new[] { new QuestEvent(QuestEventKind.Track, "c"), new QuestEvent(QuestEventKind.Untrack, "a") }, events);
    }
}
