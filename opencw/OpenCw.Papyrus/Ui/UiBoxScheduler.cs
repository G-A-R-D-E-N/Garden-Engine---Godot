using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OpenCommonwealth.Services.Papyrus.Ui;

public sealed class UiBoxRequest
{
    private static readonly (string Text, int ButtonIndex)[] Ok = { ("OK", 0) };

    public UiBoxRequest(string text, Action<int>? answer = null, CancellationToken cancelled = default,
        IReadOnlyList<string>? buttons = null, IReadOnlyList<(string Text, int ButtonIndex)>? choices = null)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        Answer = answer;
        Cancelled = cancelled;
        var labelled = choices is not null
            ? choices.Where(choice => !string.IsNullOrWhiteSpace(choice.Text)).ToArray()
            : (buttons ?? Array.Empty<string>())
                .Select((label, index) => (Text: label, ButtonIndex: index))
                .Where(choice => !string.IsNullOrWhiteSpace(choice.Text))
                .ToArray();
        Choices = labelled.Length > 0 ? labelled : Ok;
    }

    public string Text { get; }
    public IReadOnlyList<(string Text, int ButtonIndex)> Choices { get; }
    public Action<int>? Answer { get; }
    public CancellationToken Cancelled { get; }
}

public interface IUiBoxHost
{
    bool Present(UiBoxRequest request);
    void Close();
}

public sealed class UiBoxScheduler
{
    public const int MaxQueued = 64;

    private readonly object _gate = new();
    private readonly LinkedList<UiBoxRequest> _pending = new();
    private readonly IUiBoxHost _host;
    private UiBoxRequest? _active;
    private bool _closedSeen;
    private bool _stopped;
    private int _dropped;

    public UiBoxScheduler(IUiBoxHost host) => _host = host ?? throw new ArgumentNullException(nameof(host));

    public UiBoxScheduler(Func<UiBoxRequest, bool> present, Action close)
        : this(new CallbackHost(present, close))
    {
    }

    private sealed class CallbackHost : IUiBoxHost
    {
        private readonly Func<UiBoxRequest, bool> _present;
        private readonly Action _close;

        public CallbackHost(Func<UiBoxRequest, bool> present, Action close)
        {
            _present = present ?? throw new ArgumentNullException(nameof(present));
            _close = close ?? throw new ArgumentNullException(nameof(close));
        }

        public bool Present(UiBoxRequest request) => _present(request);
        public void Close() => _close();
    }

    public int Queued { get { lock (_gate) return _pending.Count; } }
    public int Dropped { get { lock (_gate) return _dropped; } }
    public UiBoxRequest? Active { get { lock (_gate) return _active; } }

    public bool Enqueue(UiBoxRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            if (_stopped) return false;
            PruneCancelled();
            if (_pending.Count >= MaxQueued)
            {
                _dropped++;
                return false;
            }
            _pending.AddLast(request);
            return true;
        }
    }

    private void PruneCancelled()
    {
        var node = _pending.First;
        while (node is not null)
        {
            var next = node.Next;
            if (node.Value.Cancelled.IsCancellationRequested) _pending.Remove(node);
            node = next;
        }
    }

    public void Pump()
    {
        UiBoxRequest? dismissed = null;
        var close = false;
        lock (_gate)
        {
            if (_stopped) return;
            if (_active is { } active)
            {
                if (active.Cancelled.IsCancellationRequested)
                {
                    close = true;
                    Release();
                }
                else if (_closedSeen)
                {
                    dismissed = active;
                    Release();
                }
            }
        }
        if (close) _host.Close();
        dismissed?.Answer?.Invoke(UiServices.Dismissed);
        PresentNext();
    }

    public void Answered(UiBoxRequest request, int choice)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_active, request)) return;
            Release();
        }
        if (!request.Cancelled.IsCancellationRequested) request.Answer?.Invoke(choice);
    }

    public void NoteClosed()
    {
        lock (_gate)
        {
            if (_active is not null) _closedSeen = true;
        }
    }

    public void Clear()
    {
        bool hadActive;
        lock (_gate)
        {
            _stopped = true;
            hadActive = _active is not null;
            Release();
            _pending.Clear();
        }
        if (hadActive) _host.Close();
    }

    private void PresentNext()
    {
        UiBoxRequest next;
        lock (_gate)
        {
            if (_stopped || _active is not null) return;
            while (_pending.First is { } head && head.Value.Cancelled.IsCancellationRequested) _pending.RemoveFirst();
            if (_pending.First is not { } first) return;
            next = first.Value;
            _pending.RemoveFirst();
            _active = next;
            _closedSeen = false;
        }
        bool shown;
        try
        {
            shown = _host.Present(next);
        }
        catch
        {
            Answered(next, UiServices.Dismissed);
            throw;
        }
        if (!shown) Return(next);
    }

    private void Return(UiBoxRequest request)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_active, request)) return;
            Release();
            if (!_stopped) _pending.AddFirst(request);
        }
    }

    private void Release()
    {
        _active = null;
        _closedSeen = false;
    }
}
