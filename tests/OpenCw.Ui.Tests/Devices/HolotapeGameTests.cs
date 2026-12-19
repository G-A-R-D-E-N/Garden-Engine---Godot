using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy.Games;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class HolotapeGameTests
{
    static void Step(HolotapeGame game) => game.Tick(game.StepSeconds);

    [Fact]
    public void A_slow_frame_never_skips_a_relay_cue()
    {
        var game = new RelayEcho(new Random(1));

        game.Tick(0.8);

        Assert.Contains("#", game.Render());
    }

    [Fact]
    public void A_slow_frame_runs_every_step_it_covers()
    {
        var slow = HolotapeGames.Create(4, new Random(1));
        var fast = HolotapeGames.Create(4, new Random(1));
        slow.Tick(slow.StepSeconds * 3);
        for (var i = 0; i < 3; i++) Step(fast);
        Assert.Equal(fast.Render(), slow.Render());
    }

    static FakeRecordReader Tapes(params string[] programs)
    {
        var reader = new FakeRecordReader();
        for (var i = 0; i < programs.Length; i++)
        {
            var record = reader.Add($"{i + 1:X6}:a.esm", "NOTE", "ed_" + i, "Tape " + i);
            record.Scalars["NOTE\\Type"] = "2";
            record.Scalars["NOTE\\ProgramFile"] = programs[i];
        }
        return reader;
    }

    [Fact]
    public void Distinct_program_names_get_distinct_games_whatever_the_record_order()
    {
        var names = new[] { "e.bin", "a.bin", "c.bin", "b.bin", "d.bin", "A.BIN" };
        var forward = Tapes(names);
        var backward = Tapes(names.AsEnumerable().Reverse().ToArray());

        var picks = names.Take(5).Select(name => HolotapeGames.IndexFor(forward, name)).ToArray();

        Assert.Equal(Enumerable.Range(0, HolotapeGames.Count), picks.Order());
        Assert.Equal(picks, names.Take(5).Select(name => HolotapeGames.IndexFor(backward, name)));
        Assert.Equal(HolotapeGames.IndexFor(forward, "a.bin"), HolotapeGames.IndexFor(forward, "A.BIN\0"));
        var titles = Enumerable.Range(0, HolotapeGames.Count).Select(index => HolotapeGames.Create(index, new Random(1)).Title);
        Assert.Equal(HolotapeGames.Count, titles.Distinct().Count());
    }

    [Fact]
    public void Unlisted_or_missing_program_names_still_choose_a_stable_game()
    {
        foreach (var name in new[] { "unlisted.bin", "", null })
        {
            var index = HolotapeGames.IndexFor(null, name);
            Assert.InRange(index, 0, HolotapeGames.Count - 1);
            Assert.Equal(index, HolotapeGames.IndexFor(Tapes("a.bin"), name));
        }
    }

    [Fact]
    public void Cable_crawler_wins_after_ten_spools()
    {
        var game = new CableCrawler(new Random(1));
        for (var i = 0; i < 5000 && !game.Over; i++)
        {
            var (x, y) = game.Head;
            var right = y % 2 == 0;
            game.Press(x == 0 ? y == 0 ? MenuInputAction.Right : MenuInputAction.Up
                : right && x < CableCrawler.Width - 1 ? MenuInputAction.Right
                : !right && x > 1 ? MenuInputAction.Left
                : y == CableCrawler.Height - 1 ? MenuInputAction.Left
                : MenuInputAction.Down);
            Step(game);
        }

        Assert.True(game.Won);
        Assert.Equal(CableCrawler.Goal, game.Score);
    }

    [Fact]
    public void Cable_crawler_cannot_reverse_and_loses_at_the_wall()
    {
        var game = new CableCrawler(new Random(1));
        game.Press(MenuInputAction.Left);
        Step(game);
        Assert.Equal((6, 4), game.Head);

        for (var i = 0; i < CableCrawler.Width && !game.Over; i++)
            Step(game);

        Assert.True(game.Over);
        Assert.False(game.Won);
    }

    static void PlayRivets(RivetRain game, bool catching)
    {
        for (var i = 0; i < 500 && !game.Over; i++)
        {
            if (game.Rivets.Count > 0)
            {
                var low = game.Rivets.MaxBy(rivet => rivet.Y).X;
                var goal = catching ? Math.Clamp(low, 1, RivetRain.Width - 2)
                    : low < RivetRain.Width / 2 ? RivetRain.Width - 2 : 1;
                while (game.Tray != goal)
                    game.Press(game.Tray < goal ? MenuInputAction.Right : MenuInputAction.Left);
            }
            Step(game);
        }
    }

    [Fact]
    public void Rivet_rain_wins_on_catches_and_loses_on_three_drops()
    {
        var win = new RivetRain(new Random(1));
        PlayRivets(win, catching: true);
        Assert.True(win.Won);
        Assert.Equal(RivetRain.Goal, win.Score);

        var lose = new RivetRain(new Random(1));
        PlayRivets(lose, catching: false);
        Assert.True(lose.Over);
        Assert.False(lose.Won);
        Assert.Equal((0, RivetRain.Strikes), (lose.Score, lose.Misses));
    }

    static void Flip(BreakerBoard game, int cell)
    {
        while (game.Cursor % BreakerBoard.Size != cell % BreakerBoard.Size)
            game.Press(game.Cursor % BreakerBoard.Size < cell % BreakerBoard.Size ? MenuInputAction.Right : MenuInputAction.Left);
        while (game.Cursor != cell)
            game.Press(game.Cursor < cell ? MenuInputAction.Down : MenuInputAction.Up);
        game.Press(MenuInputAction.Accept);
    }

    [Fact]
    public void Breaker_board_wins_when_every_breaker_is_off()
    {
        var game = new BreakerBoard(new Random(1));
        var cells = Enumerable.Range(0, BreakerBoard.Size * BreakerBoard.Size).ToArray();
        var solution = Enumerable.Range(1, (1 << cells.Length) - 1)
            .First(set => cells.Where(cell => (set & (1 << cell)) != 0)
                .Aggregate(game.Lit, (lit, cell) => lit ^ BreakerBoard.Reach(cell)) == 0);

        foreach (var cell in cells.Where(cell => (solution & (1 << cell)) != 0))
            Flip(game, cell);

        Assert.True(game.Won);
        Assert.InRange(game.Score, BreakerBoard.Moves - cells.Length, BreakerBoard.Moves - 1);
    }

    [Fact]
    public void Breaker_board_loses_when_the_flips_run_out()
    {
        var game = new BreakerBoard(new Random(1));
        var cell = game.Lit == BreakerBoard.Reach(0) ? 1 : 0;

        for (var i = 0; i < BreakerBoard.Moves; i++)
            Flip(game, cell);

        Assert.True(game.Over);
        Assert.False(game.Won);
        Assert.Equal(0, game.Score);
    }

    static void Watch(RelayEcho game)
    {
        for (var i = 0; i < 100 && game.Showing; i++)
            Step(game);
    }

    [Fact]
    public void Relay_echo_wins_after_six_rounds_and_ignores_input_while_showing()
    {
        var game = new RelayEcho(new Random(1));
        game.Press(MenuInputAction.Up);
        game.Press(MenuInputAction.Down);
        Assert.False(game.Over);

        while (!game.Over)
        {
            Watch(game);
            foreach (var relay in game.Sequence.ToArray())
                game.Press(relay);
        }

        Assert.True(game.Won);
        Assert.Equal(RelayEcho.Goal, game.Score);
    }

    [Fact]
    public void Relay_echo_loses_on_a_wrong_relay()
    {
        var game = new RelayEcho(new Random(1));
        Watch(game);

        game.Press(game.Sequence[0] == MenuInputAction.Up ? MenuInputAction.Down : MenuInputAction.Up);

        Assert.True(game.Over);
        Assert.False(game.Won);
    }

    static void Vent(PressureValve game, bool inside)
    {
        for (var i = 0; i < 200 && game.InZone != inside; i++)
            Step(game);
        game.Press(MenuInputAction.Accept);
    }

    [Fact]
    public void Pressure_valve_wins_on_six_vents_and_loses_on_three_bursts()
    {
        var win = new PressureValve(new Random(1));
        for (var i = 0; i < PressureValve.Goal; i++)
            Vent(win, inside: true);
        Assert.True(win.Won);
        Assert.Equal(PressureValve.Goal, win.Score);

        var lose = new PressureValve(new Random(1));
        for (var i = 0; i < PressureValve.Strikes; i++)
            Vent(lose, inside: false);
        Assert.True(lose.Over);
        Assert.False(lose.Won);
    }
}
}
