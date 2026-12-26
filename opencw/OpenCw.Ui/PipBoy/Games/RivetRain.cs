using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed class RivetRain : HolotapeGame
{
    public const int Width = 15;
    public const int Height = 10;
    public const int Goal = 15;
    public const int Strikes = 3;
    private const int Spacing = 4;

    private readonly Random _random;
    private readonly List<(int X, int Y)> _rivets = new();
    private int _column = Width / 2;
    private int _sinceDrop = Spacing - 1;

    public RivetRain(Random random) => _random = random;

    public override string Title => "RIVET RAIN";

    public override string Help => "Move the tray left and right to catch the rivets.";

    public override double StepSeconds => 0.25;

    public int Tray { get; private set; } = Width / 2;

    public int Misses { get; private set; }

    public IReadOnlyList<(int X, int Y)> Rivets => _rivets;

    public override string Render()
    {
        var cells = Blank(Width, Height);
        foreach (var (x, y) in _rivets)
            cells[y][x] = 'v';
        cells[Height - 1][Tray - 1] = '\\';
        cells[Height - 1][Tray] = '_';
        cells[Height - 1][Tray + 1] = '/';
        return Boxed(cells) + $"\nDropped {Misses}/{Strikes}";
    }

    protected override void OnPress(MenuInputAction action)
    {
        if (action == MenuInputAction.Left)
            Tray = Math.Max(1, Tray - 1);
        else if (action == MenuInputAction.Right)
            Tray = Math.Min(Width - 2, Tray + 1);
    }

    protected override void Step()
    {
        for (var i = _rivets.Count - 1; i >= 0; i--)
        {
            var fallen = (X: _rivets[i].X, Y: _rivets[i].Y + 1);
            if (fallen.Y < Height - 1)
            {
                _rivets[i] = fallen;
                continue;
            }
            _rivets.RemoveAt(i);
            if (Math.Abs(fallen.X - Tray) <= 1)
                Score++;
            else
                Misses++;
        }
        if (Misses >= Strikes)
            Finish(false);
        else if (Score >= Goal)
            Finish(true);
        else if (++_sinceDrop >= Spacing)
        {
            _sinceDrop = 0;
            _column = Math.Clamp(_column + _random.Next(-6, 7), 0, Width - 1);
            _rivets.Add((_column, 0));
        }
    }
}
