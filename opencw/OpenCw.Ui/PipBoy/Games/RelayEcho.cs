using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed class RelayEcho : HolotapeGame
{
    public const int Goal = 6;

    private static readonly MenuInputAction[] Relays =
        { MenuInputAction.Up, MenuInputAction.Down, MenuInputAction.Left, MenuInputAction.Right };

    private readonly Random _random;
    private readonly List<MenuInputAction> _sequence = new();
    private int _frame;
    private int _answered;

    public RelayEcho(Random random)
    {
        _random = random;
        Extend();
    }

    public override string Title => "RELAY ECHO";

    public override string Help => "Watch the relays click, then repeat them with the directions.";

    public override double StepSeconds => 0.4;

    protected override int MaxCatchUpSteps => 1;

    public IReadOnlyList<MenuInputAction> Sequence => _sequence;

    public bool Showing => _frame < _sequence.Count * 2;

    public override string Render()
    {
        MenuInputAction? lit = Showing && _frame % 2 == 1 ? _sequence[_frame / 2] : null;
        char Face(MenuInputAction relay, char arrow) => lit == relay ? '#' : arrow;
        var state = Showing ? "Watch" : $"Repeat {_answered}/{_sequence.Count}";
        return $"    [{Face(MenuInputAction.Up, '^')}]\n\n"
            + $"[{Face(MenuInputAction.Left, '<')}]     [{Face(MenuInputAction.Right, '>')}]\n\n"
            + $"    [{Face(MenuInputAction.Down, 'v')}]\n\n{state}";
    }

    protected override void OnPress(MenuInputAction action)
    {
        if (Showing || Array.IndexOf(Relays, action) < 0)
            return;
        if (action != _sequence[_answered])
            Finish(false);
        else if (++_answered == _sequence.Count)
        {
            if (++Score == Goal)
                Finish(true);
            else
                Extend();
        }
    }

    protected override void Step()
    {
        if (Showing)
            _frame++;
    }

    private void Extend()
    {
        _sequence.Add(Relays[_random.Next(Relays.Length)]);
        _frame = 0;
        _answered = 0;
    }
}
