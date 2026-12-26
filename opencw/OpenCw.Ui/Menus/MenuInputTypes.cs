using System.Collections.Generic;
using System.Linq;
using System;

namespace OpenCommonwealth.Services.Ui.Menus;

public enum MenuInputAction
{
    Up,
    Down,
    Left,
    Right,
    Accept,
    Back,
    PageUp,
    PageDown,
    Search,
    Sort,
    Compare,
    Favourite,
    TabPrev,
    TabNext,
    SwitchView,
}

public sealed record MenuHint(MenuInputAction Action, string Label);

public enum MenuDevice
{
    Keyboard,
    Controller,
    Mouse,
}

public enum MenuKey
{
    None,
    Up,
    Down,
    Left,
    Right,
    Enter,
    Space,
    Escape,
    Backspace,
    PageUp,
    PageDown,
    Tab,
    Slash,
    F,
    S,
    C,
    Q,
    E,
    R,
    T,
    V,
    Z,
}

public enum MenuPadButton
{
    None,
    DpadUp,
    DpadDown,
    DpadLeft,
    DpadRight,
    A,
    B,
    X,
    Y,
    LeftShoulder,
    RightShoulder,
    Start,
    Back,
    LeftStick,
}

public enum MenuPadAxis
{
    None,
    LeftX,
    LeftY,
    TriggerLeft,
    TriggerRight,
}

public enum MenuMouseButton
{
    None,
    Left,
    Right,
    Middle,
    X1,
    X2,
    WheelUp,
    WheelDown,
    WheelLeft,
    WheelRight,
}

[Flags]
public enum MenuModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
}

public enum MenuPhase
{
    Press,
    Release,
    Pulse,
}

public readonly record struct MenuActionChange(MenuInputAction Action, MenuPhase Phase);

public readonly record struct MenuInputEvent
{
    public MenuDevice Device { get; init; }
    public MenuKey Key { get; init; }
    public MenuPadButton Pad { get; init; }
    public MenuPadAxis Axis { get; init; }
    public MenuMouseButton Mouse { get; init; }
    public bool Pressed { get; init; }
    public bool Echo { get; init; }
    public double Value { get; init; }
    public MenuModifiers Modifiers { get; init; }

    public static MenuInputEvent FromKey(MenuKey key, bool pressed, MenuModifiers modifiers = MenuModifiers.None, bool echo = false) =>
        new() { Device = MenuDevice.Keyboard, Key = key, Pressed = pressed, Modifiers = modifiers, Echo = echo };

    public static MenuInputEvent FromPad(MenuPadButton button, bool pressed) =>
        new() { Device = MenuDevice.Controller, Pad = button, Pressed = pressed };

    public static MenuInputEvent FromAxis(MenuPadAxis axis, double value) =>
        new() { Device = MenuDevice.Controller, Axis = axis, Value = value };

    public static MenuInputEvent FromMouse(MenuMouseButton button, bool pressed, MenuModifiers modifiers = MenuModifiers.None) =>
        new() { Device = MenuDevice.Mouse, Mouse = button, Pressed = pressed, Modifiers = modifiers };
}

public readonly record struct KeyBinding(MenuKey Key, MenuModifiers Modifiers, MenuInputAction Action, string Label);

public readonly record struct PadBinding(MenuPadButton Button, MenuInputAction Action, string Label);

public readonly record struct AxisBinding(MenuPadAxis Axis, bool Positive, MenuInputAction Action, string Label);

public readonly record struct MouseBinding(MenuMouseButton Button, MenuModifiers Modifiers, MenuInputAction Action, string Label);

public static class MenuInputBindings
{
    public static IReadOnlyList<KeyBinding> Keyboard { get; } =
    [
        new(MenuKey.Up, MenuModifiers.None, MenuInputAction.Up, "Up"),
        new(MenuKey.Down, MenuModifiers.None, MenuInputAction.Down, "Down"),
        new(MenuKey.Left, MenuModifiers.None, MenuInputAction.Left, "Left"),
        new(MenuKey.Right, MenuModifiers.None, MenuInputAction.Right, "Right"),
        new(MenuKey.Enter, MenuModifiers.None, MenuInputAction.Accept, "Enter"),
        new(MenuKey.Space, MenuModifiers.None, MenuInputAction.Accept, "Space"),
        new(MenuKey.Escape, MenuModifiers.None, MenuInputAction.Back, "Esc"),
        new(MenuKey.Backspace, MenuModifiers.None, MenuInputAction.Back, "Backspace"),
        new(MenuKey.PageUp, MenuModifiers.None, MenuInputAction.PageUp, "PgUp"),
        new(MenuKey.PageDown, MenuModifiers.None, MenuInputAction.PageDown, "PgDn"),
        new(MenuKey.Slash, MenuModifiers.None, MenuInputAction.Search, "/"),
        new(MenuKey.F, MenuModifiers.Ctrl, MenuInputAction.Search, "Ctrl+F"),
        new(MenuKey.S, MenuModifiers.None, MenuInputAction.Sort, "S"),
        new(MenuKey.C, MenuModifiers.None, MenuInputAction.Compare, "C"),
        new(MenuKey.F, MenuModifiers.None, MenuInputAction.Favourite, "F"),
        new(MenuKey.Tab, MenuModifiers.Shift, MenuInputAction.TabPrev, "Shift+Tab"),
        new(MenuKey.Q, MenuModifiers.None, MenuInputAction.TabPrev, "Q"),
        new(MenuKey.Tab, MenuModifiers.None, MenuInputAction.TabNext, "Tab"),
        new(MenuKey.E, MenuModifiers.None, MenuInputAction.TabNext, "E"),
        new(MenuKey.R, MenuModifiers.None, MenuInputAction.SwitchView, "R"),
        new(MenuKey.Z, MenuModifiers.None, MenuInputAction.SwitchView, "Z"),
    ];

    public static IReadOnlyList<PadBinding> Pad { get; } =
    [
        new(MenuPadButton.DpadUp, MenuInputAction.Up, "Up"),
        new(MenuPadButton.DpadDown, MenuInputAction.Down, "Down"),
        new(MenuPadButton.DpadLeft, MenuInputAction.Left, "Left"),
        new(MenuPadButton.DpadRight, MenuInputAction.Right, "Right"),
        new(MenuPadButton.A, MenuInputAction.Accept, "A"),
        new(MenuPadButton.B, MenuInputAction.Back, "B"),
        new(MenuPadButton.Back, MenuInputAction.Search, "View"),
        new(MenuPadButton.Start, MenuInputAction.Sort, "Menu"),
        new(MenuPadButton.Y, MenuInputAction.Compare, "Y"),
        new(MenuPadButton.X, MenuInputAction.Favourite, "X"),
        new(MenuPadButton.LeftShoulder, MenuInputAction.TabPrev, "LB"),
        new(MenuPadButton.RightShoulder, MenuInputAction.TabNext, "RB"),
        new(MenuPadButton.LeftStick, MenuInputAction.SwitchView, "LS"),
    ];

    public static IReadOnlyList<AxisBinding> Axes { get; } =
    [
        new(MenuPadAxis.LeftY, false, MenuInputAction.Up, "Stick up"),
        new(MenuPadAxis.LeftY, true, MenuInputAction.Down, "Stick down"),
        new(MenuPadAxis.LeftX, false, MenuInputAction.Left, "Stick left"),
        new(MenuPadAxis.LeftX, true, MenuInputAction.Right, "Stick right"),
        new(MenuPadAxis.TriggerLeft, true, MenuInputAction.PageUp, "LT"),
        new(MenuPadAxis.TriggerRight, true, MenuInputAction.PageDown, "RT"),
    ];

    public static IReadOnlyList<MouseBinding> Mouse { get; } =
    [
        new(MenuMouseButton.WheelUp, MenuModifiers.None, MenuInputAction.Up, "Wheel up"),
        new(MenuMouseButton.WheelDown, MenuModifiers.None, MenuInputAction.Down, "Wheel down"),
        new(MenuMouseButton.WheelUp, MenuModifiers.Shift, MenuInputAction.Left, "Shift+Wheel up"),
        new(MenuMouseButton.WheelDown, MenuModifiers.Shift, MenuInputAction.Right, "Shift+Wheel down"),
        new(MenuMouseButton.WheelLeft, MenuModifiers.None, MenuInputAction.Left, "Wheel left"),
        new(MenuMouseButton.WheelRight, MenuModifiers.None, MenuInputAction.Right, "Wheel right"),
        new(MenuMouseButton.WheelUp, MenuModifiers.Ctrl, MenuInputAction.PageUp, "Ctrl+Wheel up"),
        new(MenuMouseButton.WheelDown, MenuModifiers.Ctrl, MenuInputAction.PageDown, "Ctrl+Wheel down"),
        new(MenuMouseButton.Left, MenuModifiers.None, MenuInputAction.Accept, "Click"),
        new(MenuMouseButton.Right, MenuModifiers.None, MenuInputAction.Back, "Right click"),
        new(MenuMouseButton.Left, MenuModifiers.Alt, MenuInputAction.Search, "Alt+Click"),
        new(MenuMouseButton.Left, MenuModifiers.Shift, MenuInputAction.Sort, "Shift+Click"),
        new(MenuMouseButton.Left, MenuModifiers.Ctrl, MenuInputAction.Compare, "Ctrl+Click"),
        new(MenuMouseButton.Middle, MenuModifiers.None, MenuInputAction.Favourite, "Middle click"),
        new(MenuMouseButton.X1, MenuModifiers.None, MenuInputAction.TabPrev, "Mouse back"),
        new(MenuMouseButton.X2, MenuModifiers.None, MenuInputAction.TabNext, "Mouse forward"),
        new(MenuMouseButton.Middle, MenuModifiers.Shift, MenuInputAction.SwitchView, "Shift+Middle click"),
    ];

    public static bool Replaces(IReadOnlyList<KeyBinding>? overrides, MenuInputAction action) =>
        overrides is not null && overrides.Any(b => b.Action == action);

    public static string? PrimaryLabel(MenuInputAction action, MenuDevice device, IReadOnlyList<KeyBinding>? overrides = null) => device switch
    {
        MenuDevice.Keyboard => (Replaces(overrides, action) ? overrides!.Where(b => b.Action == action) : Keyboard.Where(b => b.Action == action)).Select(b => b.Label).FirstOrDefault(),
        MenuDevice.Controller => Pad.Where(b => b.Action == action).Select(b => b.Label)
            .Concat(Axes.Where(b => b.Action == action).Select(b => b.Label)).FirstOrDefault(),
        MenuDevice.Mouse => Mouse.Where(b => b.Action == action).Select(b => b.Label).FirstOrDefault(),
        _ => throw new ArgumentOutOfRangeException(nameof(device), device, null),
    };

    public static MenuPadButton? PadButtonFor(MenuInputAction action) =>
        Pad.Where(b => b.Action == action).Select(b => (MenuPadButton?)b.Button).FirstOrDefault();
}
