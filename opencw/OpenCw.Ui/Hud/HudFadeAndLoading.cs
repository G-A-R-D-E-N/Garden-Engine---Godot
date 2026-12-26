using System.Collections.Generic;
using System.Linq;
using System;
using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Hud;

public enum DeathChoice
{
    LoadLast,
    LoadOther,
    ReturnToMainMenu,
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

    public bool White { get; set; }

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

public readonly record struct LoadingCard(string Tip, string? ModelId, string? TransformId = null, string? Id = null)
{
    public uint? FormId => RecordKey.TryParse(Id, out _, out uint local) ? local : null;
}

public readonly record struct LoadingPose(float X, float Y, float Z, float RotationX, float RotationY, float RotationZ, float Scale);

public sealed class LoadingHudSuppression
{
    private HudState? _hiddenState;
    private int? _hideToken;

    public bool IsSuppressed => _hideToken is not null;

    public void Sync(HudState? state, bool active)
    {
        if (active && state is not null)
        {
            if (_hideToken is not null && ReferenceEquals(_hiddenState, state))
                return;
            Release();
            _hiddenState = state;
            _hideToken = state.PushHidden();
            return;
        }
        Release();
    }

    public void Release()
    {
        if (_hiddenState is { } state && _hideToken is { } token)
            state.PopHidden(token);
        _hiddenState = null;
        _hideToken = null;
    }
}

public static class LoadingCards
{
    public const uint NoRotationFlag = 1u << 15;

    public static IReadOnlyList<LoadingCard> Read(IRecordReader records) =>
        records.Winners("LSCR")
            .Where(id => records.ConditionCount(id) == 0)
            .Select(id => new LoadingCard(records.Text(id, "LSCR\\Description")?.Trim() ?? "", records.FormLinks(id, "NNAM").FirstOrDefault(),
                records.FormLinks(id, "TNAM").FirstOrDefault(), id))
            .Where(card => card.Tip.Length > 0)
            .ToList();

    public static string? Model(IRecordReader records, string id) =>
        records.Signature(id) is { } signature && records.Scalar(id, signature + "\\Model") is { Length: > 0 } model ? model : null;

    public static bool AllowRotation(IRecordReader records, string id) =>
        records.RecordFlags(id) is not { } flags || (flags & NoRotationFlag) == 0;

    public static LoadingLimits Limits(IRecordReader records, string id) => new(
        Number(records, id, "LSCR\\RotationMin") ?? -180f, Number(records, id, "LSCR\\RotationMax") ?? 180f,
        Number(records, id, "LSCR\\ZoomMin") ?? -1f, Number(records, id, "LSCR\\ZoomMax") ?? 1f,
        AllowRotation(records, id));

    private static float? Number(IRecordReader records, string id, string path) =>
        float.TryParse(records.Scalar(id, path), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    public static LoadingPose? Pose(IRecordReader records, string transformId)
    {
        float? Field(string name) => Number(records, transformId, "TRNS\\" + name);

        return Field("PositionX") is { } x && Field("PositionY") is { } y && Field("PositionZ") is { } z
            ? new LoadingPose(x, y, z, Field("RotationX") ?? 0f, Field("RotationY") ?? 0f, Field("RotationZ") ?? 0f, Field("Scale") ?? 1f)
            : null;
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

    public void SetTips(IReadOnlyList<string>? tips, int firstTip = 0)
    {
        _tips.Clear();
        if (tips is not null)
            foreach (var tip in tips)
                if (!string.IsNullOrWhiteSpace(tip)) _tips.Add(tip.Trim());
        _tipIndex = _tips.Count == 0 ? 0 : ((firstTip % _tips.Count) + _tips.Count) % _tips.Count;
        _tipTime = 0;
    }

    public void Begin(string? title, IReadOnlyList<string>? tips = null, int firstTip = 0, Action? onFinished = null)
    {
        SetTips(tips, firstTip);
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
            double steps = Math.Floor(_tipTime / _tipSeconds);
            if (double.IsFinite(steps))
            {
                if (steps > 0)
                {
                    _tipTime %= _tipSeconds;
                    _tipIndex = (_tipIndex + (int)(steps % _tips.Count)) % _tips.Count;
                }
            }
            else
            {
                _tipTime = 0;
                _tipIndex = (_tipIndex + 1) % _tips.Count;
            }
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
