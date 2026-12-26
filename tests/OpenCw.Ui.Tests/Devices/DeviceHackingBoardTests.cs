using OpenCommonwealth.Services.Ui.Terminals;
using Xunit;

namespace OpenCw.Ui.Tests.Devices;

public sealed class DeviceHackingBoardTests
{
    private static IEnumerable<HackingHit> Hits(HackingBoard board, HackingHitKind kind) =>
        Enumerable.Range(0, board.Geometry.Cells).Select(board.HitAt).Where(h => h?.Kind == kind).Select(h => h!.Value).Distinct();

    private static string Text(HackingBoard board, HackingHit hit) =>
        new(Enumerable.Range(hit.Start, hit.Length).Select(board.CellAt).ToArray());

    [Fact]
    public void A_word_sharing_no_letter_with_the_others_is_left_off_the_board()
    {
        string[] pool = ["AAAA", "AAAB", "AABB", "ABBB", "ZZZZ"];
        for (var seed = 0; seed < 50; seed++)
        {
            var board = new HackingBoard(pool, 3, 4, seed);
            var words = Hits(board, HackingHitKind.Word).Select(h => Text(board, h)).ToList();

            Assert.Equal(3, words.Count);
            Assert.DoesNotContain("ZZZZ", words);
        }
    }

    [Fact]
    public void Brackets_stay_live_for_one_attempt_reset_when_no_dud_is_left()
    {
        var resetAfterNoDuds = 0;
        for (var seed = 0; seed < 50; seed++)
        {
            var board = new HackingBoard(["COLD", "CORD"], 2, 4, seed);
            var brackets = Hits(board, HackingHitKind.Bracket).ToList();
            if (brackets.Count < 2 || board.Select(brackets[0]).Kind != HackingGuessKind.DudRemoved) continue;
            var remaining = Hits(board, HackingHitKind.Bracket).ToList();
            Assert.NotEmpty(remaining);
            var reset = board.Select(remaining[0]);
            Assert.Equal(HackingGuessKind.AttemptsRestored, reset.Kind);
            Assert.Equal(board.MaxAttempts, board.AttemptsRemaining);
            Assert.Empty(Hits(board, HackingHitKind.Bracket));
            resetAfterNoDuds++;
        }
        Assert.True(resetAfterNoDuds > 0);
    }
}
