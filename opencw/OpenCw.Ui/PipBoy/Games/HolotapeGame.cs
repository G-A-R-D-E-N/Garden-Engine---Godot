using System;
using System.Linq;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public abstract class HolotapeGame
{
    private double _elapsed;

    public abstract string Title { get; }

    public abstract string Help { get; }

    public virtual double StepSeconds => 0;

    protected virtual int MaxCatchUpSteps => 4;

    public int Score { get; protected set; }

    public bool Over { get; private set; }

    public bool Won { get; private set; }

    public ProgramEventDispatcher Events { get; } = new();

    public ProgramTweenScheduler Tweens { get; } = new();

    public TutorialMovieRegistry Movies { get; } = new();

    public ProgramSoundEvaluation EvaluateSound(
        ProgramSoundDescriptor? descriptor,
        double elapsedSeconds = 0.0,
        double durationSeconds = 1.0) =>
        ProgramSoundEvaluator.Evaluate(descriptor, elapsedSeconds, durationSeconds);

    public void Press(MenuInputAction action)
    {
        if (Over || Events.IsViewFailed)
            return;
        if (Events.Dispatch("Press", action).ViewFailed)
            return;
        OnPress(action);
    }

    public void Tick(double seconds)
    {
        if (Over || !(seconds > 0))
            return;
        Tweens.Tick(seconds);
        if (StepSeconds <= 0)
            return;
        _elapsed += Math.Min(seconds, MaxCatchUpSteps * StepSeconds);
        while (!Over && _elapsed >= StepSeconds)
        {
            _elapsed -= StepSeconds;
            Step();
        }
    }

    public abstract string Render();

    protected abstract void OnPress(MenuInputAction action);

    protected virtual void Step()
    {
    }

    protected void Finish(bool won)
    {
        Over = true;
        Won = won;
        Tweens.DisposeOwner("game");
        Movies.Clear();
    }

    protected static char[][] Blank(int width, int height) =>
        Enumerable.Range(0, height).Select(_ => new string(' ', width).ToCharArray()).ToArray();

    protected static string Boxed(char[][] rows)
    {
        var edge = "+" + new string('-', rows[0].Length) + "+";
        return string.Join('\n', rows.Select(row => "|" + new string(row) + "|").Prepend(edge).Append(edge));
    }
}
