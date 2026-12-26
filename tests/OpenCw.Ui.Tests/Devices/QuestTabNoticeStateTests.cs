using OpenCommonwealth.Services.Ui.PipBoy;
using Xunit;

namespace OpenCw.Ui.Tests.Devices;

public sealed class QuestTabNoticeStateTests
{
    [Fact]
    public void Notice_timer_selection_change_and_clear_behave_deterministically()
    {
        var state = new QuestTabNoticeState();
        Assert.False(state.HasNotice);
        Assert.False(state.IsTicking);
        Assert.False(state.Tick(0.5));

        state.Show("Target not found", 2.0, selectedIndex: 3);
        Assert.True(state.HasNotice);
        Assert.True(state.IsTicking);
        Assert.Equal("Target not found", state.Text);

        Assert.False(state.ClearIfSelectionChanged(3));
        Assert.False(state.Tick(1.2));
        Assert.True(state.IsTicking);
        Assert.True(state.Tick(0.8));
        Assert.False(state.HasNotice);
        Assert.False(state.IsTicking);
        Assert.Null(state.Text);

        state.Show("Missing", 3.0, selectedIndex: 1);
        Assert.True(state.ClearIfSelectionChanged(2));
        Assert.False(state.HasNotice);
        Assert.False(state.IsTicking);

        state.Show("Missing", 3.0, selectedIndex: 1);
        state.Clear();
        Assert.False(state.HasNotice);
        Assert.False(state.IsTicking);

        state.Show("NoTimer", double.NaN, selectedIndex: 0);
        Assert.True(state.HasNotice);
        Assert.False(state.IsTicking);
    }

    [Fact]
    public void Formatters_and_note_builder_match_expected_output()
    {
        Assert.Equal("Main, completed", QuestTabNoticeState.FormatQuestGroupLine("Main", completed: true, tracked: true));
        Assert.Equal("Main, tracked", QuestTabNoticeState.FormatQuestGroupLine("Main", completed: false, tracked: true));
        Assert.Equal("Side", QuestTabNoticeState.FormatQuestGroupLine("Side", completed: false, tracked: false));

        Assert.Equal("[x] Done (optional)", QuestTabNoticeState.FormatObjectiveLine("Done", completed: true, optional: true));
        Assert.Equal("[ ] Find key", QuestTabNoticeState.FormatObjectiveLine("Find key", completed: false, optional: false));

        Assert.False(QuestTabNoticeState.TryBuildNote("   ", out _, out _));
        Assert.True(QuestTabNoticeState.TryBuildNote("  short note  ", out var shortTitle, out var shortBody));
        Assert.Equal("short note", shortTitle);
        Assert.Equal("short note", shortBody);

        string longText = "0123456789012345678901234567890123456789";
        Assert.True(QuestTabNoticeState.TryBuildNote($"  {longText}  ", out var longTitle, out var longBody));
        Assert.Equal(QuestTabNoticeState.MaxNoteTitleLength, longTitle.Length);
        Assert.Equal(longText, longBody);
    }
}
