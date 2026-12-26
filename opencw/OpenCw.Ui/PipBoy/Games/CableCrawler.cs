using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed class CableCrawler : HolotapeGame
{
    public const int Width = 20;
    public const int Height = 10;
    public const int Goal = 10;

    private readonly Random _random;
    private readonly List<(int X, int Y)> _cable = new() { (3, 4), (4, 4), (5, 4) };
    private (int X, int Y) _heading = (1, 0);
    private (int X, int Y) _turn = (1, 0);

    public CableCrawler(Random random)
    {
        _random = random;
        DropSpool();
    }

    public override string Title => "CABLE CRAWLER";

    public override string Help => "Steer the cable (@) to each spool (*). Do not cross it.";

    public override double StepSeconds => 0.18;

    public (int X, int Y) Head => _cable[^1];

    public (int X, int Y) Spool { get; private set; }

    public override string Render()
    {
        var cells = Blank(Width, Height);
        cells[Spool.Y][Spool.X] = '*';
        foreach (var (x, y) in _cable)
            cells[y][x] = 'o';
        cells[Head.Y][Head.X] = '@';
        return Boxed(cells);
    }

    protected override void OnPress(MenuInputAction action)
    {
        var turn = action switch
        {
            MenuInputAction.Up => (0, -1),
            MenuInputAction.Down => (0, 1),
            MenuInputAction.Left => (-1, 0),
            MenuInputAction.Right => (1, 0),
            _ => _turn,
        };
        if (turn != (-_heading.X, -_heading.Y))
            _turn = turn;
    }

    protected override void Step()
    {
        _heading = _turn;
        var head = (X: Head.X + _heading.X, Y: Head.Y + _heading.Y);
        var eats = head == Spool;
        if (!eats)
            _cable.RemoveAt(0);
        if (head.X < 0 || head.X >= Width || head.Y < 0 || head.Y >= Height || _cable.Contains(head))
        {
            Finish(false);
            return;
        }
        _cable.Add(head);
        if (!eats)
            return;
        if (++Score == Goal)
            Finish(true);
        else
            DropSpool();
    }

    private void DropSpool()
    {
        var free = Enumerable.Range(0, Width * Height)
            .Select(cell => (X: cell % Width, Y: cell / Width))
            .Where(cell => !_cable.Contains(cell))
            .ToArray();
        Spool = free[_random.Next(free.Length)];
    }
}
