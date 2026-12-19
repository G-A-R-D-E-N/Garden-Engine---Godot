using System;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed class PressureValve : HolotapeGame
{
    public const int Width = 21;
    public const int Goal = 6;
    public const int Strikes = 3;

    private readonly Random _random;
    private int _direction = 1;

    public PressureValve(Random random)
    {
        _random = random;
        PlaceZone();
    }

    public override string Title => "PRESSURE VALVE";

    public override string Help => "Vent (accept) while the needle | is inside the === band.";

    public override double StepSeconds => 0.07;

    public int Needle { get; private set; }

    public int ZoneStart { get; private set; }

    public int ZoneWidth => 5 - Score / 2;

    public int Misses { get; private set; }

    public bool InZone => Needle >= ZoneStart && Needle < ZoneStart + ZoneWidth;

    public override string Render()
    {
        var gauge = Blank(Width, 1);
        Array.Fill(gauge[0], '-');
        Array.Fill(gauge[0], '=', ZoneStart, ZoneWidth);
        gauge[0][Needle] = '|';
        return Boxed(gauge) + $"\nBursts {Misses}/{Strikes}";
    }

    protected override void OnPress(MenuInputAction action)
    {
        if (action != MenuInputAction.Accept)
            return;
        if (!InZone)
        {
            if (++Misses == Strikes)
                Finish(false);
        }
        else if (++Score == Goal)
            Finish(true);
        else
            PlaceZone();
    }

    protected override void Step()
    {
        if (Needle + _direction < 0 || Needle + _direction >= Width)
            _direction = -_direction;
        Needle += _direction;
    }

    private void PlaceZone() => ZoneStart = _random.Next(Width - ZoneWidth + 1);
}
