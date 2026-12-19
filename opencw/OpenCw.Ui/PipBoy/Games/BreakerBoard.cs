using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed class BreakerBoard : HolotapeGame
{
    public const int Size = 4;
    public const int Moves = 30;
    private const int Scrambles = 6;

    public BreakerBoard(Random random)
    {
        while (Lit == 0)
        {
            foreach (var cell in Enumerable.Range(0, Size * Size).OrderBy(_ => random.Next()).Take(Scrambles))
                Lit ^= Reach(cell);
        }
        Score = Moves;
    }

    public override string Title => "BREAKER BOARD";

    public override string Help => "Flip a breaker to toggle it and its neighbours. Clear every #. Score is flips left.";

    public int Lit { get; private set; }

    public int Cursor { get; private set; }

    public static int Reach(int cell)
    {
        var mask = 1 << cell;
        if (cell % Size > 0)
            mask |= 1 << (cell - 1);
        if (cell % Size < Size - 1)
            mask |= 1 << (cell + 1);
        if (cell >= Size)
            mask |= 1 << (cell - Size);
        if (cell < Size * (Size - 1))
            mask |= 1 << (cell + Size);
        return mask;
    }

    public override string Render() =>
        string.Join("\n\n", Enumerable.Range(0, Size).Select(row =>
            string.Concat(Enumerable.Range(row * Size, Size).Select(Breaker))));

    protected override void OnPress(MenuInputAction action)
    {
        if (action == MenuInputAction.Left && Cursor % Size > 0)
            Cursor--;
        else if (action == MenuInputAction.Right && Cursor % Size < Size - 1)
            Cursor++;
        else if (action == MenuInputAction.Up && Cursor >= Size)
            Cursor -= Size;
        else if (action == MenuInputAction.Down && Cursor < Size * (Size - 1))
            Cursor += Size;
        else if (action == MenuInputAction.Accept)
            Flip();
    }

    private void Flip()
    {
        Lit ^= Reach(Cursor);
        Score--;
        if (Lit == 0)
            Finish(true);
        else if (Score == 0)
            Finish(false);
    }

    private string Breaker(int cell)
    {
        var mark = (Lit & (1 << cell)) != 0 ? '#' : '.';
        return cell == Cursor ? $">{mark}<" : $" {mark} ";
    }
}
