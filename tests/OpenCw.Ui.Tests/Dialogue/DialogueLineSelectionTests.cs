using System.Linq;
using OpenCommonwealth.Services.Dialogue;
using Radicle.Interop;
using Xunit;
using DialogueInfo = Radicle.Interop.DialogueInfo;

namespace OpenCw.Ui.Tests;

public sealed class DialogueLineSelectionTests
{
    private static readonly ushort Random = DialogueRules.InfoRandom;
    private static readonly ushort RandomEnd = (ushort)(DialogueRules.InfoRandom | DialogueRules.InfoRandomEnd);

    private static FormKey Key(uint id) => new("Fallout4.esm", id);

    private static DialogueInfoData Line(uint id, ushort flags = 0, uint? group = null, ushort? groupFlags = null)
    {
        var info = new DialogueInfo(flags, null, null, null, null, null, group is { } head ? Key(head) : null, null, null,
            new DialogueText(Radicle.Interop.Native.NameKind.Absent, null, 0), [], []);
        return new DialogueInfoData(Key(id), info, [], null, [], GroupFlags: groupFlags);
    }

    private static uint? Pick(int roll, params DialogueInfoData[] lines) =>
        DialogueRules.SelectLine(lines, _ => true, count => System.Math.Min(roll, count - 1))?.Key.LocalId;

    [Fact]
    public void The_record_schema_names_the_reply_flags_the_selection_reads()
    {
        var bits = new[] { DialogueRules.InfoRandom, DialogueRules.InfoNeedsActivation, DialogueRules.InfoRandomEnd };
        Assert.DoesNotContain((ushort)0, bits);
        Assert.Equal(bits.Length, bits.Distinct().Count());
    }

    [Fact]
    public void Random_lines_pool_until_a_plain_line_or_a_random_end()
    {
        Assert.Equal(1u, Pick(9, Line(1), Line(2, Random)));
        Assert.Equal(2u, Pick(9, Line(1, Random), Line(2, Random), Line(3)));
        Assert.Equal(1u, Pick(9, Line(1, RandomEnd), Line(2, Random)));
        Assert.Null(Pick(0));
    }

    [Fact]
    public void A_group_is_one_candidate_and_is_searched_again_for_its_line()
    {
        var first = Line(1, group: 9, groupFlags: Random);
        var second = Line(2, group: 9, groupFlags: Random);
        Assert.Equal(3u, Pick(1, first, second, Line(3, Random)));
        Assert.Equal(1u, Pick(0, first, second, Line(3, Random)));
    }

    [Fact]
    public void A_round_holds_said_lines_back_and_starts_over_when_all_were_said()
    {
        var said = new SaidLines();
        var lines = new[] { Line(1), Line(2) };
        uint? Next() => DialogueRules.SelectLine(lines, _ => true, _ => 0, said)?.Key.LocalId;

        said.Mark(Key(1), 5);
        Assert.Equal(2u, Next());
        said.Mark(Key(2), 6);
        Assert.Equal(1u, Next());
        Assert.False(said.InRound(Key(2)));
    }

    [Theory]
    [InlineData((ushort)0, 2u)]
    [InlineData(DialogueRules.GroupRepeats, 1u)]
    public void A_group_holds_its_said_lines_back_unless_its_head_lets_them_repeat(ushort head, uint second)
    {
        var said = new SaidLines();
        var lines = new[] { Line(1, group: 9, groupFlags: head), Line(2, group: 9, groupFlags: head) };
        uint? Next()
        {
            var picked = DialogueRules.SelectLine(lines, _ => true, _ => 0, groups: said);
            if (picked is not null) said.Speak(picked, 1);
            return picked?.Key.LocalId;
        }

        Assert.Equal(1u, Next());
        var loaded = new SaidLines();
        loaded.Apply(said.Sections());
        said = loaded;
        Assert.Equal(second, Next());
        Assert.Equal(1u, Next());
        Assert.False(said.Said(Key(9)));
    }

    [Fact]
    public void A_spent_group_keeps_its_holds_when_another_group_is_picked()
    {
        var said = new SaidLines();
        var lines = new[] { Line(1, group: 9, groupFlags: Random), Line(2, group: 10, groupFlags: Random) };
        said.Speak(lines[0] with { GroupFlags = DialogueRules.GroupMarksSaid }, 1);

        var picked = DialogueRules.SelectLine(lines, _ => true, count => count - 1, groups: said);

        Assert.Equal(2u, picked!.Key.LocalId);
        Assert.True(said.HeldInGroup(Key(1)));
    }

    [Fact]
    public void Only_a_head_that_asks_marks_its_group_as_said()
    {
        var said = new SaidLines();
        said.Speak(Line(1, group: 9, groupFlags: DialogueRules.GroupMarksSaid), 1);
        Assert.True(said.Said(Key(9)));
    }

    [Fact]
    public void A_fresh_line_without_the_preference_is_taken_before_the_round_starts_over()
    {
        var said = new SaidLines();
        var lines = new[] { Line(1), Line(2) };
        uint? Next() => DialogueRules.SelectLine(lines, _ => true, _ => 0, said, line => line.Key.LocalId == 1)?.Key.LocalId;

        Assert.Equal(1u, Next());
        said.Mark(Key(1), 5);
        Assert.Equal(2u, Next());
        said.Mark(Key(2), 6);
        Assert.Equal(1u, Next());
    }

    [Fact]
    public void Resetting_a_quest_forgets_only_its_lines()
    {
        var said = new SaidLines();
        said.Speak(Line(1, group: 9, groupFlags: DialogueRules.GroupMarksSaid) with { Quest = Key(100) }, 1);
        said.Speak(Line(2) with { Quest = Key(200) }, 1);
        var loaded = new SaidLines();
        loaded.Apply(said.Sections());

        loaded.ForgetQuest(Key(100));

        Assert.False(loaded.Said(Key(1)) || loaded.InRound(Key(1)) || loaded.HeldInGroup(Key(1)) || loaded.Said(Key(9)));
        Assert.True(loaded.Said(Key(2)));
    }

    [Fact]
    public void Said_lines_survive_a_save()
    {
        var said = new SaidLines();
        said.Mark(Key(1), 10);
        said.Mark(Key(2), null);

        var loaded = new SaidLines();
        loaded.Apply(said.Sections());

        Assert.True(loaded.Said(Key(1)));
        Assert.True(loaded.Said(Key(2)));
        Assert.True(loaded.InRound(Key(2)));
        Assert.True(loaded.SaidWithin(Key(1), 24, 33));
        Assert.False(loaded.SaidWithin(Key(1), 24, 34));
        Assert.False(loaded.SaidWithin(Key(2), 24, 11));
        Assert.Empty(new SaidLines().Sections().Keys.ToArray());
    }
}
