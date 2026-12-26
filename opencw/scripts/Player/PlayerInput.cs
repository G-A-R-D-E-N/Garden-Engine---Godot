using System;
using Godot;
using System.Collections.Generic;

namespace OpenCommonwealth;

public partial class PlayerInput : Node
{
    internal static Vector2 ScaleLook(Vector2 look) => PlayerUi.LookScaler is { } scale ? scale(look) : look;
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
    public const string Grab = "grab";
    public const string CycleCarryAxis = "cycle_carry_axis";
    public const string Attack = "attack";
    public const string ActionIronSights = "iron_sights";
    public const string AutoMove = "auto_move";
    public const string ActionVats = "vats";
    public const string Walk = "walk_modifier";
    public const string Reload = "reload";
    public const string Throwable = "throwable";
    public const string Bash = "bash";
    public const string DrawWeapon = "draw_weapon";
    public const string QuickSave = "quick_save";
    public const string QuickLoad = "quick_load";
    public const string Wait = "wait";

    [Export] public float MoveDeadzone = 0.2f;
    [Export] public float LookDeadzone = 0.15f;

    [Export] public float LookCurve = 2f;

    public float WheelStepValue { get; set; } = 0.25f;

    private static readonly StringName MoveForwardSn = new(MoveForward);
    private static readonly StringName MoveBackSn = new(MoveBack);
    private static readonly StringName MoveLeftSn = new(MoveLeft);
    private static readonly StringName MoveRightSn = new(MoveRight);
    private static readonly StringName LookUpSn = new(LookUp);
    private static readonly StringName LookDownSn = new(LookDown);
    private static readonly StringName LookLeftSn = new(LookLeft);
    private static readonly StringName LookRightSn = new(LookRight);
    private static readonly StringName JumpSn = new(Jump);
    private static readonly StringName SprintSn = new(Sprint);
    private static readonly StringName SneakSn = new(Sneak);
    private static readonly StringName ToggleRunSn = new(ToggleRun);
    private static readonly StringName TogglePovSn = new(TogglePov);
    private static readonly StringName ToggleFreeSn = new(ToggleFree);
    private static readonly StringName ActivateSn = new(Activate);
    private static readonly StringName RotateCarriedSn = new(RotateCarried);
    private static readonly StringName GrabSn = new(Grab);
    private static readonly StringName CycleCarryAxisSn = new(CycleCarryAxis);
    private static readonly StringName AttackSn = new(Attack);
    private static readonly StringName ActionIronSightsSn = new(ActionIronSights);
    private static readonly StringName AutoMoveSn = new(AutoMove);
    private static readonly StringName ActionVatsSn = new(ActionVats);
    private static readonly StringName WalkSn = new(Walk);
    private static readonly StringName ReloadSn = new(Reload);
    private static readonly StringName ThrowableSn = new(Throwable);
    private static readonly StringName BashSn = new(Bash);
    private static readonly StringName DrawWeaponSn = new(DrawWeapon);

    private static readonly StringName[] SuppressibleActions =
    {
        JumpSn, SprintSn, SneakSn, ToggleRunSn, TogglePovSn, ToggleFreeSn,
        ActivateSn, AttackSn, ActionIronSightsSn, AutoMoveSn, ActionVatsSn, RotateCarriedSn, GrabSn, CycleCarryAxisSn, WalkSn, ReloadSn, DrawWeaponSn,
        ThrowableSn, BashSn,
    };

    private Vector2 _lookAccum;
    private float _wheel;
    private readonly HashSet<StringName> _held = new();
    private readonly HashSet<StringName> _suppressed = new();

    public int MouseMotionEvents;
    private bool _flashlightRequested;

    public void RequestFlashlightToggle() => _flashlightRequested = true;

    public override void _EnterTree()
    {
        SetProcessInput(true);
        SetProcessUnhandledInput(true);
    }

    public override void _ExitTree()
    {
        SetProcessInput(false);
        SetProcessUnhandledInput(false);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            _held.Clear();
            _suppressed.Clear();
            _bashThrow.Reset();
        }
    }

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
            if (wheel.ButtonIndex == MouseButton.WheelUp) _wheel += WheelStepValue;
            else if (wheel.ButtonIndex == MouseButton.WheelDown) _wheel -= WheelStepValue;
        }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Input.MouseMode != Input.MouseModeEnum.Captured) return;
        if (e is InputEventMouseMotion motion && MouseMotionEvents == 0)
            _lookAccum += motion.Relative;
    }

    private OpenCommonwealth.Services.Combat.TapOrHold? _reload;
    private readonly OpenCommonwealth.Services.Combat.SharedBashThrowGesture _bashThrow = new();

    public MovementIntent Poll()
    {
        if (_suppressed.Count > 0)
            _suppressed.RemoveWhere(static action => !Input.IsActionPressed(action));
        bool activateDown = ActionHeldNow(ActivateSn);
        bool activateReleased = !activateDown && _held.Contains(ActivateSn);
        bool grabDown = ActionHeldNow(GrabSn);
        if (grabDown) _held.Add(GrabSn); else _held.Remove(GrabSn);
        bool attackHeld = ActionHeldNow(AttackSn);
        bool attackReleased = !attackHeld && _held.Contains(AttackSn);
        bool attackPressed = ActionPressedNow(AttackSn);
        var bashThrow = _bashThrow.Poll(ActionHeldNow(BashSn), ActionHeldNow(ThrowableSn));

        bool readyHeld = ActionHeldNow(ReloadSn);
        bool readyReleased = !readyHeld && _held.Contains(ReloadSn);
        if (readyHeld) _held.Add(ReloadSn); else _held.Remove(ReloadSn);

        var drawPressed = ActionPressedNow(DrawWeaponSn);
        var reload = (_reload ??= OpenCommonwealth.Services.Combat.TapOrHold.Reload()).Poll(readyHeld, Time.GetTicksMsec() / 1000.0);

        var intent = new MovementIntent
        {
            Move = Input.GetVector(MoveLeftSn, MoveRightSn, MoveBackSn, MoveForwardSn, MoveDeadzone),
            Look = ScaleLook(_lookAccum),
            LookStick = ScaleLook(Curve(Input.GetVector(LookLeftSn, LookRightSn, LookUpSn, LookDownSn, LookDeadzone))),
            Elevate = (ActionHeldNow(JumpSn) ? 1f : 0f) - (ActionHeldNow(SneakSn) ? 1f : 0f),
            WantJump = ActionPressedNow(JumpSn),
            WantSprint = ActionHeldNow(SprintSn),
            WantWalk = ActionHeldNow(WalkSn),
            ToggleSneak = ActionPressedNow(SneakSn),
            ToggleRun = ActionPressedNow(ToggleRunSn),
            TogglePov = ActionPressedNow(TogglePovSn),
            ToggleFree = ActionPressedNow(ToggleFreeSn),
            Activate = ActionPressedNow(ActivateSn),
            HoldActivate = activateDown,
            ActivateReleased = activateReleased,
            WantThrow = attackPressed,
            FireHeld = attackHeld,
            FireReleased = attackReleased,
            ThrowableHeld = bashThrow.ThrowableHeld,
            ThrowableReleased = bashThrow.ThrowableReleased,
            WantBash = bashThrow.WantBash,
            WantReload = reload.Tap,
            ReadyReleased = readyReleased,
            WantDraw = drawPressed || reload.Hold,
            RotateCarried = ActionHeldNow(RotateCarriedSn),
            HoldGrab = grabDown,
            CycleCarryAxis = ActionPressedNow(CycleCarryAxisSn),
            WantIronSights = ActionHeldNow(ActionIronSightsSn),
            ToggleAutoMove = ActionPressedNow(AutoMoveSn),
            ToggleVats = ActionPressedNow(ActionVatsSn),
            ToggleFlashlight = _flashlightRequested,
            CarryDistanceDelta = _wheel,
        };

        _flashlightRequested = false;
        _lookAccum = Vector2.Zero;
        _wheel = 0f;
        return intent;
    }

    private bool ActionPressedNow(StringName action)
    {
        bool down = ActionHeldNow(action);
        bool edge = down && !_held.Contains(action);
        if (down) _held.Add(action); else _held.Remove(action);
        return edge;
    }

    private bool ActionHeldNow(StringName action) => !_suppressed.Contains(action) && Input.IsActionPressed(action);

    public void SuppressHeldActions(bool keepCarryHold = false)
    {
        _reload?.Reset();
        _bashThrow.Reset();
        for (int i = 0; i < SuppressibleActions.Length; i++)
        {
            var action = SuppressibleActions[i];
            if (keepCarryHold && (action == GrabSn || action == ActivateSn)) continue;
            if (Input.IsActionPressed(action)) _suppressed.Add(action);
        }
        _held.Clear();
        _flashlightRequested = false;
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
        AddBinding(MoveForward, Key.W, JoyAxis.LeftY, -1f);
        AddBinding(MoveBack, Key.S, JoyAxis.LeftY, 1f);
        AddBinding(MoveLeft, Key.A, JoyAxis.LeftX, -1f);
        AddBinding(MoveRight, Key.D, JoyAxis.LeftX, 1f);

        AddBinding(LookLeft, null, JoyAxis.RightX, -1f);
        AddBinding(LookRight, null, JoyAxis.RightX, 1f);
        AddBinding(LookUp, null, JoyAxis.RightY, -1f);
        AddBinding(LookDown, null, JoyAxis.RightY, 1f);

        AddBinding(Jump, Key.Space, JoyButton.A);
        AddBinding(Sprint, Key.Shift, JoyButton.LeftStick);
        AddBinding(Sneak, Key.C, JoyButton.B, Key.Ctrl);
        AddBinding(ToggleRun, Key.Capslock, JoyButton.DpadUp);
        AddBinding(Walk, null, null);
        AddBinding(TogglePov, Key.V, JoyButton.RightStick);
        AddBinding(ToggleFree, Key.Backslash, null);
        AddBinding(Activate, Key.E, JoyButton.X);
        AddBinding(RotateCarried, Key.R, JoyButton.DpadLeft);
        AddBinding(Grab, Key.Z, JoyButton.RightShoulder);
        AddBinding(CycleCarryAxis, Key.X, JoyButton.DpadUp);
        AddBinding(AutoMove, Key.Pageup, JoyButton.DpadRight);
        AddBinding(ActionVats, Key.Q, JoyButton.Y);
        AddBinding(Reload, Key.R, JoyButton.DpadDown);
        AddBinding(Throwable, Key.G, null);
        AddBinding(Bash, Key.Alt, null);
        AddBinding(DrawWeapon, null, JoyButton.LeftShoulder);
        AddBinding(QuickSave, Key.F5, null);
        AddBinding(QuickLoad, Key.F9, null);
        AddBinding(Wait, Key.T, null);
        AddMouse(Attack, MouseButton.Left, JoyAxis.TriggerRight);
        AddMouse(ActionIronSights, MouseButton.Right, JoyAxis.TriggerLeft);
    }

    private static void AddMouse(string action, MouseButton button, JoyAxis trigger)
    {
        if (!BeginActionRepeat(action, 0.5f)) return;
        InputMap.ActionAddEvent(action, new InputEventMouseButton { Device = -1, ButtonIndex = button });
        InputMap.ActionAddEvent(action, new InputEventJoypadMotion { Device = -1, Axis = trigger, AxisValue = 1f });
    }

    private static void AddBinding(string action, Key? key, JoyAxis axis, float axisValue)
    {
        if (!BeginActionRepeat(action, 0.2f)) return;
        AddKey(action, key);
        InputMap.ActionAddEvent(action, new InputEventJoypadMotion
        {
            Device = -1,
            Axis = axis,
            AxisValue = axisValue,
        });
    }

    private static void AddBinding(string action, Key? key, JoyButton? button, Key? altKey = null)
    {
        if (!BeginActionRepeat(action, 0.5f)) return;
        AddKey(action, key);
        AddKey(action, altKey);
        if (button.HasValue)
            InputMap.ActionAddEvent(action, new InputEventJoypadButton { Device = -1, ButtonIndex = button.Value });
    }

    private static bool BeginActionRepeat(string action, float deadzone)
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
            RotateCarried, Grab, CycleCarryAxis, Attack, ActionIronSights, AutoMove, ActionVats,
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
