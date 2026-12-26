using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Terminals;
using Xunit;

namespace OpenCw.Ui.Tests.Devices;

public sealed class HackingStoryEventTests
{
    private sealed class Source(IHackingSession hack) : ITerminalSource
    {
        public TerminalOpening Open(string terminalId) => new(TerminalOpenStatus.Locked, Hack: hack);
        public TerminalNode? Node(string terminalId, string nodeId) => null;
        public bool IsValid(string terminalId) => true;
        public void EntryRun(string terminalId, string nodeId, string entryId) { }
        public void HackFinished(string terminalId, HackingOutcome outcome) { }
    }

    [Fact]
    public void EveryPasswordGuessIsReportedAndBracketsAreNot()
    {
        var board = new HackingBoard(["PASS", "WORD", "TEST", "HACK"], 4, 4, 3);
        var flow = TerminalFlowModel.TryOpen(new Source(board), "000010:Test.esm", out _)!;
        var results = new List<bool>();
        flow.PasswordGuessed += results.Add;
        flow.Tick(0.05);
        flow.Tick(1e12);
        var hack = flow.Hack!;
        hack.Tick(1e12);

        int cells = board.Geometry.Columns * board.Geometry.CellsPerColumn;
        var brackets = 0;
        for (int i = 0; i < cells; i++)
            if (board.HitAt(i) is { Kind: HackingHitKind.Bracket })
            {
                hack.Hover(i);
                hack.Handle(MenuInputAction.Accept);
                brackets++;
            }
        Assert.True(brackets > 0);
        Assert.Empty(results);

        var words = 0;
        var picked = new HashSet<int>();
        for (int i = 0; i < cells && hack.Phase == HackingPhase.Playing; i++)
            if (board.HitAt(i) is { Kind: HackingHitKind.Word } hit && picked.Add(hit.Start))
            {
                hack.Hover(i);
                hack.Handle(MenuInputAction.Accept);
                words++;
            }

        Assert.Equal(words, results.Count);
        Assert.True(results[^1]);
        Assert.DoesNotContain(true, results.GetRange(0, results.Count - 1));
    }
}
