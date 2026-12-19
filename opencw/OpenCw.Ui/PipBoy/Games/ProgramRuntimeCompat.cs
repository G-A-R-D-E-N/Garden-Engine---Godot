using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public sealed record ProgramEventListener(
    string EventType,
    string Name,
    int ExpectedArity,
    Action<IReadOnlyList<object?>> Invoke,
    bool AllowZeroArgCompat = false);

public readonly record struct ProgramDispatchResult(
    int InvokedCount,
    bool ViewFailed,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed class ProgramEventDispatcher
{
    public const string ArgumentError1063 = "ArgumentError1063";

    private readonly List<ProgramEventListener> _listeners = [];

    public bool IsViewFailed { get; private set; }

    public string? LastError { get; private set; }

    public void Register(ProgramEventListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        _listeners.Add(listener);
    }

    public ProgramDispatchResult Dispatch(string eventType, params object?[] args)
    {
        if (IsViewFailed)
            return new ProgramDispatchResult(0, true, "ViewFailed", LastError ?? "View is in sticky failed state.");

        var invoked = 0;
        var snapshot = _listeners.ToArray();
        foreach (var listener in snapshot)
        {
            if (!string.Equals(listener.EventType, eventType, StringComparison.Ordinal))
                continue;

            var received = args.Length;
            if (listener.ExpectedArity != received)
            {
                if (listener.AllowZeroArgCompat && listener.ExpectedArity == 0 && received == 1)
                {
                    invoked += InvokeGuarded(listener, Array.Empty<object?>(), out var failResult);
                    if (failResult is { } failure)
                        return failure;
                    continue;
                }

                IsViewFailed = true;
                LastError = $"{ArgumentError1063} at {listener.Name}: expected {listener.ExpectedArity} arguments, received {received}.";
                return new ProgramDispatchResult(invoked, true, ArgumentError1063, LastError);
            }

            invoked += InvokeGuarded(listener, args, out var runtimeFailure);
            if (runtimeFailure is { } runtimeFail)
                return runtimeFail;
        }

        return new ProgramDispatchResult(invoked, false);
    }

    private int InvokeGuarded(ProgramEventListener listener, IReadOnlyList<object?> callArgs, out ProgramDispatchResult? failure)
    {
        try
        {
            listener.Invoke(callArgs);
            failure = null;
            return 1;
        }
        catch (Exception ex)
        {
            IsViewFailed = true;
            LastError = $"{ex.GetType().Name} at {listener.Name}: {ex.Message}";
            failure = new ProgramDispatchResult(0, true, ex.GetType().Name, LastError);
            return 0;
        }
    }
}

public sealed class ProgramTweenScheduler
{
    private sealed class ScheduledTween(string ownerId, double remainingSeconds, Action onComplete)
    {
        public string OwnerId { get; } = ownerId;
        public double RemainingSeconds { get; set; } = remainingSeconds;
        public Action OnComplete { get; } = onComplete;
        public bool Cancelled { get; set; }
    }

    private readonly List<ScheduledTween> _tweens = [];
    private readonly HashSet<string> _disposedOwners = new(StringComparer.Ordinal);

    public int ActiveCount
    {
        get
        {
            var count = 0;
            foreach (var t in _tweens)
                if (!t.Cancelled) count++;
            return count;
        }
    }

    public bool IsDisposed(string ownerId) => _disposedOwners.Contains(ownerId);

    public void Schedule(string ownerId, double delaySeconds, Action onComplete)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentNullException.ThrowIfNull(onComplete);
        if (_disposedOwners.Contains(ownerId))
            return;
        _tweens.Add(new ScheduledTween(ownerId, Math.Max(0.0, double.IsFinite(delaySeconds) ? delaySeconds : 0.0), onComplete));
    }

    public int DisposeOwner(string ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
            return 0;
        _disposedOwners.Add(ownerId);
        var cancelled = 0;
        foreach (var tween in _tweens)
        {
            if (!tween.Cancelled && string.Equals(tween.OwnerId, ownerId, StringComparison.Ordinal))
            {
                tween.Cancelled = true;
                cancelled++;
            }
        }
        return cancelled;
    }

    public int Tick(double deltaSeconds)
    {
        if (!(deltaSeconds > 0.0) || !double.IsFinite(deltaSeconds))
            return 0;

        var due = new List<ScheduledTween>();
        foreach (var tween in _tweens)
        {
            if (tween.Cancelled || _disposedOwners.Contains(tween.OwnerId))
            {
                tween.Cancelled = true;
                continue;
            }
            tween.RemainingSeconds -= deltaSeconds;
            if (tween.RemainingSeconds <= 0.0)
                due.Add(tween);
        }

        var executed = 0;
        foreach (var tween in due)
        {
            if (tween.Cancelled || _disposedOwners.Contains(tween.OwnerId))
                continue;
            tween.Cancelled = true;
            tween.OnComplete();
            executed++;
        }

        _tweens.RemoveAll(t => t.Cancelled);
        return executed;
    }
}
