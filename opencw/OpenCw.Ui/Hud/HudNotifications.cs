using System.Collections.Generic;
using System;
using System.Text.RegularExpressions;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Hud;

public enum ToastKind
{
    Info,
    Success,
    Discovery,
    Quest,
    Objective,
    Warning,
    Error,
}

public sealed record ToastOptions
{
    public const int DefaultDisplayTimeMs = 5000;
    public const int DefaultShortDisplayTimeMs = 2500;
    public const int DefaultThrottleTimeMs = 5000;
    public const string DisplayTimeSetting = "iHUDElementDisplayTime";
    public const string ShortDisplayTimeSetting = "iHUDElementDisplayTimeShort";
    public const string ThrottleTimeIniKey = "uHUDMessageThrottleTimeMS";
    public const string ThrottleTimeIniSection = "Interface";
    public const string ThrottleTimeExeSetting = ThrottleTimeIniKey + ":" + ThrottleTimeIniSection;

    public int MaxVisible { get; init; } = 3;
    public int MaxPending { get; init; } = 12;
    public double FadeIn { get; init; } = 0.2;
    public double FadeOut { get; init; } = 0.35;
    public int DisplayTimeMs { get; init; } = DefaultDisplayTimeMs;
    public int ShortDisplayTimeMs { get; init; } = DefaultShortDisplayTimeMs;
    public int ThrottleTimeMs { get; init; } = DefaultThrottleTimeMs;

    public static ToastOptions Read(IRecordReader? reader, Fo4IniDocument? ini = null)
    {
        int displayMs = ReadDisplayMs(reader, DisplayTimeSetting, DefaultDisplayTimeMs);
        int shortMs = ReadDisplayMs(reader, ShortDisplayTimeSetting, DefaultShortDisplayTimeMs);
        int throttleMs = ReadThrottleMs(reader, ini);
        return new ToastOptions
        {
            DisplayTimeMs = displayMs,
            ShortDisplayTimeMs = Math.Min(shortMs, displayMs),
            ThrottleTimeMs = throttleMs,
        };
    }

    private static int ReadDisplayMs(IRecordReader? reader, string setting, int fallback)
    {
        if (reader is null) return fallback;
        try
        {
            return GmstSettings.Int(reader, setting) is { } value && value > 0 ? value : fallback;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return fallback;
        }
    }

    private static int ReadThrottleMs(IRecordReader? reader, Fo4IniDocument? ini)
    {
        if (ini is not null && ini.TryGetDouble(ThrottleTimeIniSection, ThrottleTimeIniKey, out var user) && double.IsFinite(user) && user >= 0)
            return (int)Math.Clamp(Math.Round(user), 0, int.MaxValue);
        if (reader is not null)
        {
            try
            {
                if (reader.EngineDefault(ThrottleTimeExeSetting) is { } engine && double.IsFinite(engine) && engine >= 0)
                    return (int)Math.Clamp(Math.Round(engine), 0, int.MaxValue);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return DefaultThrottleTimeMs;
            }
        }
        return DefaultThrottleTimeMs;
    }
}

public readonly record struct ToastView(int Id, string Text, ToastKind Kind, int Count, double Alpha, double Enter)
{
    public bool IsHelp { get; init; }

    public string DisplayText => Count > 1 ? $"{Text} (x{Count})" : Text;
}

public static class ButtonTags
{
    private static readonly Dictionary<string, string> Actions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Activate"] = "activate",
        ["Jump"] = "jump",
        ["Sprint"] = "sprint",
        ["Sneak"] = "sneak",
        ["PrimaryAttack"] = "attack",
        ["SecondaryAttack"] = "iron_sights",
        ["ReadyWeapon"] = "reload",
        ["Forward"] = "move_forward",
        ["Back"] = "move_back",
        ["StrafeLeft"] = "move_left",
        ["StrafeRight"] = "move_right",
        ["TogglePOV"] = "toggle_pov",
        ["ToggleAlwaysRun"] = "toggle_run",
        ["VATS"] = "vats",
        ["Pipboy"] = "ui_pipboy",
        ["Accept"] = "ui_accept",
    };

    private static readonly Dictionary<string, string> MouseButtons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Click"] = "LEFT MOUSE",
        ["Mouse2"] = "RIGHT MOUSE",
    };

    public static string Fill(string text, Func<string, string?> keyFor) =>
        Regex.Replace(text, @"\[(\w+)\]", match =>
        {
            var tag = match.Groups[1].Value;
            var key = MouseButtons.GetValueOrDefault(tag) ?? (Actions.TryGetValue(tag, out var action) ? keyFor(action) : null);
            return key is null ? match.Value : $"[{key}]";
        });
}

public sealed class ToastQueue
{
    private enum Phase
    {
        FadeIn,
        Hold,
        FadeOut,
        Done,
    }

    private sealed class Toast
    {
        public int Id;
        public string Text = "";
        public ToastKind Kind;
        public int Priority;
        public int Count = 1;
        public bool Merges = true;
        public double Hold;
        public bool ExplicitHold;
        public Phase Phase = Phase.FadeIn;
        public double Time;
    }

    private readonly ToastOptions _options;
    private readonly List<Toast> _visible = new();
    private readonly List<Toast> _pending = new();
    private readonly List<ToastView> _view = new();
    private readonly List<(string Text, ToastKind Kind, double Remaining)> _throttled = new();
    private int _nextId = 1;

    public ToastQueue(ToastOptions? options = null)
    {
        _options = options ?? new ToastOptions();
        if (_options.MaxVisible < 1) throw new ArgumentOutOfRangeException(nameof(options), "MaxVisible must be at least 1.");
        if (_options.MaxPending < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxPending cannot be negative.");
    }

    public IReadOnlyList<ToastView> Visible => _view;

    public int PendingCount => _pending.Count;

    private static readonly Dictionary<ToastKind, int> PriorityOfByToastKind = new()
    {
        [ToastKind.Error] = 5,
        [ToastKind.Warning] = 4,
        [ToastKind.Quest] = 3,
        [ToastKind.Objective] = 3,
        [ToastKind.Discovery] = 2,
        [ToastKind.Success] = 1,
    };

    public static int PriorityOf(ToastKind kind) =>
        PriorityOfByToastKind.GetValueOrDefault(kind, 0);

    public void Show(string text) => Show(text, ToastKind.Info);

    public void Show(string text, ToastKind kind) => Enqueue(text, kind);

    public int Enqueue(string text, ToastKind kind, int? priority = null, double? holdSeconds = null, bool merge = true)
    {
        string trimmed = text?.Trim() ?? "";
        if (trimmed.Length == 0) return -1;
        int rank = priority ?? PriorityOf(kind);

        var existing = merge ? Find(_visible, trimmed, kind) ?? Find(_pending, trimmed, kind) : null;
        if (existing is not null)
        {
            existing.Count++;
            existing.Priority = Math.Max(existing.Priority, rank);
            if (existing.Phase is Phase.Hold or Phase.FadeOut)
            {
                existing.Phase = Phase.Hold;
                existing.Time = 0;
            }
            RecordThrottle(trimmed, kind);
            Settle();
            return existing.Id;
        }
        if (merge && IsThrottled(trimmed, kind))
            return -1;
        if (merge)
            RecordThrottle(trimmed, kind);

        bool explicitHold = holdSeconds is { } given && double.IsFinite(given) && given > 0;
        bool hasMore = _pending.Count > 0 || _visible.Count >= _options.MaxVisible;
        var toast = new Toast
        {
            Id = _nextId++,
            Text = trimmed,
            Kind = kind,
            Priority = rank,
            Merges = merge,
            ExplicitHold = explicitHold,
            Hold = HoldFor(holdSeconds, hasMore),
        };
        _pending.Add(toast);
        Settle();
        return toast.Id;
    }

    public bool ShowsHelp => _visible.Exists(t => !t.Merges);

    public bool Contains(int id) => _visible.Exists(t => t.Id == id) || _pending.Exists(t => t.Id == id);

    public void Dismiss(int id)
    {
        if (_pending.RemoveAll(t => t.Id == id) > 0) Rebuild();
        foreach (var toast in _visible)
            if (toast.Id == id && toast.Phase != Phase.FadeOut) StartFadeOut(toast);
        Rebuild();
    }

    public void Clear()
    {
        _visible.Clear();
        _pending.Clear();
        _throttled.Clear();
        Rebuild();
    }

    public void Tick(double dt)
    {
        if (dt > 0)
        {
            TickThrottled(dt);
            ShortenVisibleIfQueued();
            for (int i = _visible.Count - 1; i >= 0; i--)
            {
                Advance(_visible[i], dt);
                if (_visible[i].Phase == Phase.Done) _visible.RemoveAt(i);
            }
        }
        Promote();
        Rebuild();
    }

    private static Toast? Find(List<Toast> list, string text, ToastKind kind)
    {
        foreach (var toast in list)
            if (toast.Merges && toast.Kind == kind && toast.Phase != Phase.Done && string.Equals(toast.Text, text, StringComparison.Ordinal)) return toast;
        return null;
    }

    private double DisplayHoldSeconds => Math.Max(0, _options.DisplayTimeMs) / 1000.0;

    private double ShortHoldSeconds
    {
        get
        {
            double display = DisplayHoldSeconds;
            double shortHold = Math.Max(0, _options.ShortDisplayTimeMs) / 1000.0;
            if (shortHold <= 0) return display;
            return display > 0 ? Math.Min(shortHold, display) : shortHold;
        }
    }

    private double ThrottleSeconds => Math.Max(0, _options.ThrottleTimeMs) / 1000.0;

    private double HoldFor(double? explicitHold, bool hasMore)
    {
        if (explicitHold is { } given && double.IsFinite(given) && given > 0) return given;
        return hasMore ? ShortHoldSeconds : DisplayHoldSeconds;
    }

    private void ShortenVisibleIfQueued()
    {
        if (_pending.Count == 0) return;
        double shortHold = ShortHoldSeconds;
        foreach (var toast in _visible)
            if (!toast.ExplicitHold && toast.Phase is Phase.FadeIn or Phase.Hold && toast.Hold > shortHold)
                toast.Hold = shortHold;
    }

    private bool IsThrottled(string text, ToastKind kind)
    {
        if (_options.ThrottleTimeMs <= 0) return false;
        for (int i = 0; i < _throttled.Count; i++)
            if (_throttled[i].Kind == kind && string.Equals(_throttled[i].Text, text, StringComparison.Ordinal))
                return true;
        return false;
    }

    private void RecordThrottle(string text, ToastKind kind)
    {
        double seconds = ThrottleSeconds;
        if (seconds <= 0) return;
        for (int i = 0; i < _throttled.Count; i++)
        {
            if (_throttled[i].Kind == kind && string.Equals(_throttled[i].Text, text, StringComparison.Ordinal))
            {
                _throttled[i] = (text, kind, seconds);
                return;
            }
        }
        _throttled.Add((text, kind, seconds));
    }

    private void TickThrottled(double dt)
    {
        for (int i = _throttled.Count - 1; i >= 0; i--)
        {
            double next = _throttled[i].Remaining - dt;
            if (next <= 0) _throttled.RemoveAt(i);
            else _throttled[i] = (_throttled[i].Text, _throttled[i].Kind, next);
        }
    }

    private void TrimPending()
    {
        while (_pending.Count > _options.MaxPending && _pending.Count > 0)
        {
            int worst = 0;
            for (int i = 1; i < _pending.Count; i++)
                if (_pending[i].Priority < _pending[worst].Priority) worst = i;
            _pending.RemoveAt(worst);
        }
    }

    private void Settle()
    {
        Promote();
        TrimPending();
        Preempt();
        Rebuild();
    }

    private void Promote()
    {
        while (_visible.Count < _options.MaxVisible && _pending.Count > 0)
        {
            int best = 0;
            for (int i = 1; i < _pending.Count; i++)
                if (_pending[i].Priority > _pending[best].Priority) best = i;
            _visible.Add(_pending[best]);
            _pending.RemoveAt(best);
        }
    }

    private void Preempt()
    {
        if (_pending.Count == 0 || _visible.Count < _options.MaxVisible) return;
        Toast? victim = null;
        int fading = 0;
        foreach (var toast in _visible)
        {
            if (toast.Phase == Phase.FadeOut) fading++;
            else if (victim is null || toast.Priority < victim.Priority) victim = toast;
        }
        if (victim is null) return;

        int outranking = 0;
        foreach (var toast in _pending)
            if (toast.Priority > victim.Priority) outranking++;
        if (outranking > fading) StartFadeOut(victim);
    }

    private void StartFadeOut(Toast toast)
    {
        double alpha = AlphaOf(toast);
        toast.Phase = Phase.FadeOut;
        toast.Time = _options.FadeOut * (1 - alpha);
    }

    private static readonly Dictionary<Phase, (Phase Next, Func<ToastQueue, Toast, double> Duration)> Transitions = new()
    {
        [Phase.FadeIn] = (Phase.Hold, static (queue, _) => queue._options.FadeIn),
        [Phase.Hold] = (Phase.FadeOut, static (_, toast) => toast.Hold),
        [Phase.FadeOut] = (Phase.Done, static (queue, _) => queue._options.FadeOut),
    };

    private void Advance(Toast toast, double dt)
    {
        toast.Time += dt;
        while (Transitions.TryGetValue(toast.Phase, out var transition))
        {
            double duration = transition.Duration(this, toast);
            if (toast.Time < duration) return;
            toast.Phase = transition.Next;
            if (toast.Phase == Phase.Done) return;
            toast.Time -= duration;
        }
    }

    private static readonly Dictionary<Phase, Func<ToastQueue, Toast, double>> PhaseAlpha = new()
    {
        [Phase.FadeIn] = static (queue, toast) => queue._options.FadeIn > 0 ? Math.Min(1, toast.Time / queue._options.FadeIn) : 1,
        [Phase.FadeOut] = static (queue, toast) => queue._options.FadeOut > 0 ? Math.Max(0, 1 - toast.Time / queue._options.FadeOut) : 0,
        [Phase.Done] = static (_, _) => 0,
    };

    private double AlphaOf(Toast toast) =>
        PhaseAlpha.TryGetValue(toast.Phase, out var alpha) ? alpha(this, toast) : 1;

    private double EnterOf(Toast toast) => toast.Phase == Phase.FadeIn
        ? (_options.FadeIn > 0 ? Math.Min(1, toast.Time / _options.FadeIn) : 1)
        : 1;

    private void Rebuild()
    {
        _view.Clear();
        foreach (var toast in _visible)
            _view.Add(new ToastView(toast.Id, toast.Text, toast.Kind, toast.Count, AlphaOf(toast), EnterOf(toast)) { IsHelp = !toast.Merges });
    }
}
