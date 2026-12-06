using Godot;
using System.Collections.Generic;

namespace OpenCommonwealth;

public partial class PlayerInput : Node
{
    public const string MoveForward = "move_forward";
    public const string MoveBack = "move_back";
    public const string MoveLeft = "move_left";
    public const string MoveRight = "move_right";
    public const string LookUp = "look_up";
    public const string LookDown = "look_down";
    public const string LookLeft = "look_left";
    public const string LookRight = "look_right";
    public const string Jump = "jump";
    public const string Sprint = "sprint";
    public const string Sneak = "sneak";
    public const string ToggleRun = "toggle_run";
    public const string TogglePov = "toggle_pov";
    public const string ToggleFree = "toggle_free";
    public const string Activate = "activate";
    public const string RotateCarried = "rotate_carried";
    public const string Attack = "attack";
    public const string IronSights = "iron_sights";
    public const string AutoMove = "auto_move";
    public const string Vats = "vats";
    public const string Walk = "walk_modifier";
    public const string Reload = "reload";
    public const string DrawWeapon = "draw_weapon";
    public const string QuickSave = "quick_save";
    public const string QuickLoad = "quick_load";

    [Export] public float MoveDeadzone = 0.2f;
    [Export] public float LookDeadzone = 0.15f;

    [Export] public float LookCurve = 2f;
    [Export] public float WheelStep = 0.25f;

    private Vector2 _lookAccum;
    private float _wheel;
    private readonly HashSet<string> _held = new();
    private readonly HashSet<string> _suppressed = new();

    public int MouseMotionEvents;

    public override void _Ready()
    {
        EnsureActions();
        SetProcessInput(true);
        SetProcessUnhandledInput(true);
        LogBindings();
    }

    public override void _Input(InputEvent e)
    {
        if (Input.MouseMode != Input.MouseModeEnum.Captured) return;

        if (e is InputEventMouseMotion motion)
        {
            MouseMotionEvents++;
            _lookAccum += motion.Relative;
        }
        else if (e is InputEventMouseButton wheel && wheel.Pressed)
        {
            if (wheel.ButtonIndex == MouseButton.WheelUp) _wheel += WheelStep;
            else if (wheel.ButtonIndex == MouseButton.WheelDown) _wheel -= WheelStep;
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Input.MouseMode != Input.MouseModeEnum.Captured) return;
        if (e is InputEventMouseMotion motion && MouseMotionEvents == 0)
            _lookAccum += motion.Relative;
    }

    public MovementIntent Poll()
    {
        _suppressed.RemoveWhere(action => !Input.IsActionPressed(action));
        bool activateDown = Down(Activate);
        bool activateReleased = !activateDown && _held.Contains(Activate);

        var intent = new MovementIntent
        {
            Move = Input.GetVector(MoveLeft, MoveRight, MoveBack, MoveForward, MoveDeadzone),
            Look = GameSettings.ScaleLook(_lookAccum),
            LookStick = GameSettings.ScaleLook(Curve(Input.GetVector(LookLeft, LookRight, LookUp, LookDown, LookDeadzone))),
            Elevate = (Down(Jump) ? 1f : 0f) - (Down(Sneak) ? 1f : 0f),
            WantJump = Pressed(Jump),
            WantSprint = Down(Sprint),
            WantWalk = Down(Walk),
            ToggleSneak = Pressed(Sneak),
            ToggleRun = Pressed(ToggleRun),
            TogglePov = Pressed(TogglePov),
            ToggleFree = Pressed(ToggleFree),
            Activate = Pressed(Activate),
            HoldActivate = activateDown,
            ActivateReleased = activateReleased,
            WantThrow = Pressed(Attack),
            FireHeld = Down(Attack),
            WantReload = Pressed(Reload),
            WantDraw = Pressed(DrawWeapon),
            RotateCarried = Down(RotateCarried),
            WantIronSights = Down(IronSights),
            ToggleAutoMove = Pressed(AutoMove),
            ToggleVats = Pressed(Vats),
            CarryDistanceDelta = _wheel,
        };

        _lookAccum = Vector2.Zero;
        _wheel = 0f;
        return intent;
    }

    private bool Pressed(string action)
    {
        bool down = Down(action);
        bool edge = down && !_held.Contains(action);
        if (down) _held.Add(action); else _held.Remove(action);
        return edge;
    }

    private bool Down(string action) => !_suppressed.Contains(action) && Input.IsActionPressed(action);

    public void SuppressHeldActions()
    {
        foreach (var action in new[] { Jump, Sprint, Sneak, ToggleRun, TogglePov, ToggleFree,
                     Activate, Attack, IronSights, AutoMove, Vats, RotateCarried, Walk, Reload, DrawWeapon })
            if (Input.IsActionPressed(action)) _suppressed.Add(action);
        _held.Clear();
        _lookAccum = Vector2.Zero;
        _wheel = 0f;
    }

    private Vector2 Curve(Vector2 stick)
    {
        double magnitude = stick.Length();
        if (magnitude <= 0.0) return Vector2.Zero;
        return stick.Normalized() * (float)Mathf.Pow(magnitude, LookCurve);
    }

    public static void EnsureActions()
    {
        Add(MoveForward, Key.W, JoyAxis.LeftY, -1f);
        Add(MoveBack, Key.S, JoyAxis.LeftY, 1f);
        Add(MoveLeft, Key.A, JoyAxis.LeftX, -1f);
        Add(MoveRight, Key.D, JoyAxis.LeftX, 1f);

        Add(LookLeft, null, JoyAxis.RightX, -1f);
        Add(LookRight, null, JoyAxis.RightX, 1f);
        Add(LookUp, null, JoyAxis.RightY, -1f);
        Add(LookDown, null, JoyAxis.RightY, 1f);

        Add(Jump, Key.Space, JoyButton.A);
        Add(Sprint, Key.Shift, JoyButton.LeftStick);
        Add(Sneak, Key.C, JoyButton.B, Key.Ctrl);
        Add(ToggleRun, Key.Capslock, JoyButton.DpadUp);
        Add(Walk, Key.Alt, null);
        Add(TogglePov, Key.V, JoyButton.RightStick);
        Add(ToggleFree, Key.Backslash, null);
        Add(Activate, Key.E, JoyButton.X);
        Add(RotateCarried, Key.R, JoyButton.DpadLeft);
        Add(AutoMove, Key.Z, JoyButton.DpadRight);
        Add(Vats, Key.Q, JoyButton.Y);
        Add(Reload, Key.R, JoyButton.DpadDown);
        Add(DrawWeapon, Key.F, JoyButton.LeftShoulder);
        Add(QuickSave, Key.F5, null);
        Add(QuickLoad, Key.F9, null);
        AddMouse(Attack, MouseButton.Left, JoyAxis.TriggerRight);
        AddMouse(IronSights, MouseButton.Right, JoyAxis.TriggerLeft);
    }

    private static void AddMouse(string action, MouseButton button, JoyAxis trigger)
    {
        if (!Begin(action, 0.5f)) return;
        InputMap.ActionAddEvent(action, new InputEventMouseButton { Device = -1, ButtonIndex = button });
        InputMap.ActionAddEvent(action, new InputEventJoypadMotion { Device = -1, Axis = trigger, AxisValue = 1f });
    }

    private static void Add(string action, Key? key, JoyAxis axis, float axisValue)
    {
        if (!Begin(action, 0.2f)) return;
        AddKey(action, key);
        InputMap.ActionAddEvent(action, new InputEventJoypadMotion
        {
            Device = -1,
            Axis = axis,
            AxisValue = axisValue,
        });
    }

    private static void Add(string action, Key? key, JoyButton? button, Key? altKey = null)
    {
        if (!Begin(action, 0.5f)) return;
        AddKey(action, key);
        AddKey(action, altKey);
        if (button.HasValue)
            InputMap.ActionAddEvent(action, new InputEventJoypadButton { Device = -1, ButtonIndex = button.Value });
    }

    private static bool Begin(string action, float deadzone)
    {
        if (InputMap.HasAction(action)) return false;
        InputMap.AddAction(action, deadzone);
        return true;
    }

    private static void AddKey(string action, Key? key)
    {
        if (key.HasValue)
            InputMap.ActionAddEvent(action, new InputEventKey { Device = -1, PhysicalKeycode = key.Value });
    }

    private static void LogBindings()
    {
        string[] actions =
        {
            MoveForward, MoveBack, MoveLeft, MoveRight,
            LookLeft, LookRight, LookUp, LookDown,
            Jump, Sprint, Sneak, ToggleRun, TogglePov, ToggleFree, Activate,
            RotateCarried, Attack, IronSights, AutoMove, Vats,
        };

        foreach (var action in actions)
        {
            if (!InputMap.HasAction(action))
            {
                GD.PushWarning($"[PlayerInput] action '{action}' is missing.");
                continue;
            }
            var names = new List<string>();
            foreach (var e in InputMap.ActionGetEvents(action)) names.Add(e.AsText());
            GD.Print($"[PlayerInput] {action} (deadzone {InputMap.ActionGetDeadzone(action):0.00}): {string.Join(", ", names)}");
        }
    }
}

public enum MoveMode { Walk, Run, Sprint, Sneak, Swim }

public enum MoveDriver { ControlsDriven, AnimationDriven, AnimationDrivenAllowRotation }

public enum CameraMode { FirstPerson, ThirdPerson, Free, IronSights, Dialogue, Furniture, Mount, Vats, CharGen }

public struct MovementIntent
{
    public Vector2 Move;
    public Vector2 Look;
    public Vector2 LookStick;
    public float Elevate;
    public float CarryDistanceDelta;
    public bool WantJump;
    public bool WantSprint;
    public bool WantWalk;
    public bool ToggleSneak;
    public bool ToggleRun;
    public bool TogglePov;
    public bool ToggleFree;
    public bool Activate;
    public bool HoldActivate;
    public bool ActivateReleased;
    public bool WantThrow;
    public bool FireHeld;
    public bool WantReload;
    public bool WantDraw;
    public bool RotateCarried;
    public bool WantIronSights;
    public bool ToggleAutoMove;
    public bool ToggleVats;
}
