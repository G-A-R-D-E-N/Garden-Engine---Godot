using System.Collections.Generic;
using System;

namespace OpenCommonwealth.Services.Ui.Hud;

public enum DeathChoice
{
    LoadLast,
    LoadOther,
    MainMenu,
    Quit,
}

public enum DeathPhase
{
    Intro,
    Interactive,
    Confirming,
    Leaving,
    Done,
    Hidden,
}

public sealed record DeathInfo(string CauseText = "", bool HasLastSave = false, string LastSaveLabel = "",
                               bool CanLoadOther = false, double AutoReloadSeconds = 0);

public readonly record struct DeathAction(DeathChoice Choice, string Label, bool Enabled, bool Focused);

public sealed class FadeController
{
    private enum StepKind
    {
        ToBlack,
        Hold,
        ToClear,
    }

    private sealed class Step
    {
        public StepKind Kind;
        public double Duration;
        public double Remaining;
        public Action? Done;
    }

    private readonly Queue<Step> _steps = new();

    public FadeController(double initialAlpha = 0)
    {
        Alpha = double.IsFinite(initialAlpha) ? Math.Clamp(initialAlpha, 0, 1) : 0;
    }

    public double Alpha { get; private set; }

    public bool IsBlack => Alpha >= 1;

    public bool IsClear => Alpha <= 0;

    public bool IsBusy => _steps.Count > 0;

    public void FadeOut(double seconds, Action? onBlack = null) => Add(StepKind.ToBlack, seconds, onBlack);

    public void Hold(double seconds, Action? onDone = null) => Add(StepKind.Hold, seconds, onDone);

    public void FadeIn(double seconds, Action? onClear = null) => Add(StepKind.ToClear, seconds, onClear);

    public void Blink(double fadeOut, double hold, double fadeIn, Action? onBlack = null, Action? onClear = null)
    {
        FadeOut(fadeOut, onBlack);
        Hold(hold);
        FadeIn(fadeIn, onClear);
    }

    public void Cut(bool black)
    {
        _steps.Clear();
        Alpha = black ? 1 : 0;
    }

    public void Cancel() => _steps.Clear();

    public void Tick(double dt)
    {
        double left = double.IsFinite(dt) ? Math.Max(0, dt) : 0;
        while (_steps.Count > 0)
        {
            var step = _steps.Peek();
            if (!Consume(step, ref left)) return;
            _steps.Dequeue();
            step.Done?.Invoke();
        }
    }

    private void Add(StepKind kind, double seconds, Action? done)
    {
        double duration = double.IsFinite(seconds) ? Math.Max(0, seconds) : 0;
        _steps.Enqueue(new Step { Kind = kind, Duration = duration, Remaining = duration, Done = done });
    }

    private bool Consume(Step step, ref double left)
    {
        if (step.Kind == StepKind.Hold)
        {
            if (step.Remaining > left)
            {
                step.Remaining -= left;
                left = 0;
                return false;
            }
            left -= step.Remaining;
            step.Remaining = 0;
            return true;
        }

        double target = step.Kind == StepKind.ToBlack ? 1 : 0;
        if (step.Duration <= 0)
        {
            Alpha = target;
            return true;
        }
        double need = Math.Abs(target - Alpha) * step.Duration;
        if (need <= left)
        {
            Alpha = target;
            left -= need;
            return true;
        }
        Alpha += Math.Sign(target - Alpha) * left / step.Duration;
        left = 0;
        return false;
    }
}

public enum LoadingPhase
{
    Idle,
    Loading,
    Finished,
    Cancelled,
}

public sealed class LoadingModel
{
    private readonly double _minDisplay;
    private readonly double _tipSeconds;
    private readonly List<string> _tips = new();
    private int _tipIndex;
    private double _tipTime;
    private Action? _onFinished;

    public LoadingModel(double minDisplaySeconds = 1.5, double tipSeconds = 6)
    {
        _minDisplay = double.IsFinite(minDisplaySeconds) ? Math.Max(0, minDisplaySeconds) : 0;
        _tipSeconds = double.IsFinite(tipSeconds) ? Math.Max(0, tipSeconds) : 0;
    }

    public LoadingPhase Phase { get; private set; }

    public bool IsVisible => Phase == LoadingPhase.Loading;

    public bool WorkComplete { get; private set; }

    public string Title { get; private set; } = "";

    public double Progress { get; private set; }

    public double Elapsed { get; private set; }

    public string Tip => _tips.Count == 0 ? "" : _tips[_tipIndex];

    public int TipNumber => _tips.Count == 0 ? 0 : _tipIndex + 1;

    public void Begin(string? title, IReadOnlyList<string>? tips = null, int firstTip = 0, Action? onFinished = null)
    {
        _tips.Clear();
        if (tips is not null)
            foreach (var tip in tips)
                if (!string.IsNullOrWhiteSpace(tip)) _tips.Add(tip.Trim());
        _tipIndex = _tips.Count == 0 ? 0 : ((firstTip % _tips.Count) + _tips.Count) % _tips.Count;
        _tipTime = 0;
        Title = title?.Trim() ?? "";
        Progress = 0;
        Elapsed = 0;
        WorkComplete = false;
        _onFinished = onFinished;
        Phase = LoadingPhase.Loading;
    }

    public void SetProgress(double fraction)
    {
        if (Phase != LoadingPhase.Loading || double.IsNaN(fraction)) return;
        Progress = Math.Max(Progress, Math.Clamp(fraction, 0, 1));
    }

    public void Complete()
    {
        if (Phase != LoadingPhase.Loading) return;
        WorkComplete = true;
        Progress = 1;
        TryFinish();
    }

    public bool Cancel()
    {
        if (Phase != LoadingPhase.Loading) return false;
        Phase = LoadingPhase.Cancelled;
        _onFinished = null;
        return true;
    }

    public void NextTip()
    {
        if (_tips.Count == 0) return;
        _tipIndex = (_tipIndex + 1) % _tips.Count;
        _tipTime = 0;
    }

    public void Tick(double dt)
    {
        if (Phase != LoadingPhase.Loading || !double.IsFinite(dt) || dt <= 0) return;
        Elapsed += dt;
        if (_tipSeconds > 0 && _tips.Count > 1)
        {
            _tipTime += dt;
            int steps = (int)(_tipTime / _tipSeconds);
            _tipTime -= steps * _tipSeconds;
            _tipIndex = (_tipIndex + steps) % _tips.Count;
        }
        TryFinish();
    }

    private void TryFinish()
    {
        if (!WorkComplete || Elapsed < _minDisplay) return;
        Phase = LoadingPhase.Finished;
        var callback = _onFinished;
        _onFinished = null;
        callback?.Invoke();
    }
}
