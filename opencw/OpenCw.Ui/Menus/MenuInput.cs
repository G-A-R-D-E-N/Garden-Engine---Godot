using System.Collections.Generic;
using System;

namespace OpenCommonwealth.Services.Ui.Menus;

public sealed class MenuInputDriver
{
    private static readonly IReadOnlyList<MenuInputAction> NoActions = Array.Empty<MenuInputAction>();

    private readonly MenuInputMapper _mapper = new();
    private readonly MenuInputRepeater _repeater;
    private readonly Dictionary<MenuInputAction, int> _down = new();

    public MenuInputDriver(MenuRepeatTiming? timing = null) => _repeater = new MenuInputRepeater(timing);

    public MenuDevice LastDevice { get; private set; } = MenuDevice.Keyboard;

    public IReadOnlyList<KeyBinding>? KeyOverrides
    {
        get => _mapper.KeyOverrides;
        set => _mapper.KeyOverrides = value;
    }

    public bool UsingController => LastDevice == MenuDevice.Controller;

    public IReadOnlyList<MenuInputAction> Handle(MenuInputEvent e)
    {
        var changes = _mapper.Map(e);
        if (changes.Count == 0) return NoActions;
        LastDevice = e.Device;
        List<MenuInputAction>? actions = null;
        foreach (var change in changes)
        {
            switch (change.Phase)
            {
                case MenuPhase.Pulse:
                    (actions ??= new()).Add(change.Action);
                    break;
                case MenuPhase.Press:
                    _down[change.Action] = _down.GetValueOrDefault(change.Action) + 1;
                    if (_down[change.Action] == 1)
                    {
                        (actions ??= new()).Add(change.Action);
                        _repeater.Press(change.Action);
                    }
                    break;
                case MenuPhase.Release:
                    Release(change.Action);
                    break;
            }
        }
        return actions ?? NoActions;
    }

    public IReadOnlyList<MenuInputAction> Advance(double delta) => _repeater.Advance(delta);

    public void NoteDevice(MenuDevice device) => LastDevice = device;

    public void Reset()
    {
        _mapper.Reset();
        _repeater.Clear();
        _down.Clear();
    }

    private void Release(MenuInputAction action)
    {
        if (!_down.TryGetValue(action, out var count)) return;
        if (count > 1)
        {
            _down[action] = count - 1;
            return;
        }
        _down.Remove(action);
        _repeater.Release(action);
    }
}

public sealed class MenuInputMapper
{
    public const double AxisPress = 0.5;
    public const double AxisRelease = 0.35;

    private static readonly IReadOnlyList<MenuActionChange> None = Array.Empty<MenuActionChange>();

    private readonly Dictionary<(MenuDevice Device, int Code), MenuInputAction> _held = new();
    private readonly Dictionary<(MenuPadAxis Axis, bool Positive), MenuInputAction> _axisHeld = new();

    public IReadOnlyList<KeyBinding>? KeyOverrides { get; set; }

    public IReadOnlyList<MenuActionChange> Map(MenuInputEvent e) => e.Device switch
    {
        MenuDevice.Keyboard => MapKey(e),
        MenuDevice.Controller => e.Axis != MenuPadAxis.None ? MapAxis(e) : MapPad(e),
        MenuDevice.Mouse => MapMouse(e),
        _ => None,
    };

    public void Reset()
    {
        _held.Clear();
        _axisHeld.Clear();
    }

    private IReadOnlyList<MenuActionChange> MapKey(MenuInputEvent e)
    {
        if (e.Key == MenuKey.None || e.Echo) return None;
        var action = FindKey(e.Key, e.Modifiers);
        return Track((MenuDevice.Keyboard, (int)e.Key), e.Pressed, action);
    }

    private IReadOnlyList<MenuActionChange> MapPad(MenuInputEvent e)
    {
        if (e.Pad == MenuPadButton.None) return None;
        MenuInputAction? action = null;
        foreach (var binding in MenuInputBindings.Pad)
        {
            if (binding.Button == e.Pad) { action = binding.Action; break; }
        }
        return Track((MenuDevice.Controller, (int)e.Pad), e.Pressed, action);
    }

    private IReadOnlyList<MenuActionChange> MapMouse(MenuInputEvent e)
    {
        if (e.Mouse == MenuMouseButton.None) return None;
        var action = FindMouse(e.Mouse, e.Modifiers);
        if (IsWheel(e.Mouse))
        {
            if (!e.Pressed || action is not { } wheel) return None;
            return new[] { new MenuActionChange(wheel, MenuPhase.Pulse) };
        }
        return Track((MenuDevice.Mouse, (int)e.Mouse), e.Pressed, action);
    }

    private IReadOnlyList<MenuActionChange> MapAxis(MenuInputEvent e)
    {
        double value = double.IsFinite(e.Value) ? e.Value : 0.0;
        List<MenuActionChange>? changes = null;
        foreach (var binding in MenuInputBindings.Axes)
        {
            if (binding.Axis != e.Axis) continue;
            var key = (binding.Axis, binding.Positive);
            var magnitude = binding.Positive ? value : -value;
            var held = _axisHeld.ContainsKey(key);
            if (!held && magnitude >= AxisPress)
            {
                _axisHeld[key] = binding.Action;
                (changes ??= new()).Add(new MenuActionChange(binding.Action, MenuPhase.Press));
            }
            else if (held && magnitude < AxisRelease)
            {
                _axisHeld.Remove(key);
                (changes ??= new()).Add(new MenuActionChange(binding.Action, MenuPhase.Release));
            }
        }
        return changes ?? None;
    }

    private IReadOnlyList<MenuActionChange> Track((MenuDevice, int) code, bool pressed, MenuInputAction? action)
    {
        if (pressed)
        {
            if (action is not { } found || _held.ContainsKey(code)) return None;
            _held[code] = found;
            return new[] { new MenuActionChange(found, MenuPhase.Press) };
        }
        if (!_held.Remove(code, out var released)) return None;
        return new[] { new MenuActionChange(released, MenuPhase.Release) };
    }

    private static bool IsWheel(MenuMouseButton button) =>
        button is MenuMouseButton.WheelUp or MenuMouseButton.WheelDown
            or MenuMouseButton.WheelLeft or MenuMouseButton.WheelRight;

    private MenuInputAction? FindKey(MenuKey key, MenuModifiers modifiers)
    {
        var overrides = KeyOverrides;
        if (overrides is not null)
        {
            foreach (var binding in overrides)
            {
                if (binding.Key == key && binding.Modifiers == modifiers) return binding.Action;
            }
        }
        foreach (var binding in MenuInputBindings.Keyboard)
        {
            if (binding.Key == key && binding.Modifiers == modifiers && !MenuInputBindings.Replaces(overrides, binding.Action)) return binding.Action;
        }
        return null;
    }

    private static MenuInputAction? FindMouse(MenuMouseButton button, MenuModifiers modifiers)
    {
        foreach (var binding in MenuInputBindings.Mouse)
        {
            if (binding.Button == button && binding.Modifiers == modifiers) return binding.Action;
        }
        return null;
    }
}

public sealed record MenuRepeatTiming(double InitialDelay = 0.4, double Interval = 0.08);

public sealed class MenuInputRepeater
{
    private const int MaxFiresPerAdvance = 10;

    private static readonly IReadOnlyList<MenuInputAction> NoActions = Array.Empty<MenuInputAction>();

    private readonly MenuRepeatTiming _timing;
    private readonly List<MenuInputAction> _held = new();
    private double _timeToNext;

    public MenuInputRepeater(MenuRepeatTiming? timing = null) => _timing = timing ?? new MenuRepeatTiming();

    public static bool IsRepeatable(MenuInputAction action) =>
        action is MenuInputAction.Up or MenuInputAction.Down or MenuInputAction.Left or MenuInputAction.Right
            or MenuInputAction.PageUp or MenuInputAction.PageDown;

    public void Press(MenuInputAction action)
    {
        if (!IsRepeatable(action) || _held.Contains(action)) return;
        _held.Add(action);
        _timeToNext = _timing.InitialDelay;
    }

    public void Release(MenuInputAction action)
    {
        var index = _held.LastIndexOf(action);
        if (index < 0) return;
        var wasActive = index == _held.Count - 1;
        _held.RemoveAt(index);
        if (wasActive && _held.Count > 0) _timeToNext = _timing.InitialDelay;
    }

    public void Clear() => _held.Clear();

    public IReadOnlyList<MenuInputAction> Advance(double delta)
    {
        if (_held.Count == 0 || !double.IsFinite(delta) || delta <= 0) return NoActions;
        var active = _held[^1];
        _timeToNext -= delta;
        if (_timeToNext > 0) return NoActions;
        var fired = new List<MenuInputAction>();
        while (_timeToNext <= 0 && fired.Count < MaxFiresPerAdvance)
        {
            fired.Add(active);
            _timeToNext += Math.Max(_timing.Interval, 0.001);
        }
        if (_timeToNext <= 0) _timeToNext = Math.Max(_timing.Interval, 0.001);
        return fired;
    }
}
