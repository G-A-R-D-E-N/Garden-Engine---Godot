using Godot;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Swf;

public sealed partial class SwfLooksMenu : SwfArtMenu
{
    private static readonly Dictionary<Key, string> KeyEvents = new()
    {
        [Key.F] = "F", [Key.B] = "B", [Key.E] = "Accept", [Key.X] = "X", [Key.A] = "KeyLeft", [Key.D] = "KeyRight",
        [Key.S] = "KeyDown", [Key.W] = "KeyUp", [Key.T] = "T", [Key.C] = "C", [Key.R] = "R", [Key.Space] = "Space",
        [Key.Enter] = "Done", [Key.KpEnter] = "Done", [Key.Escape] = "Cancel",
        [Key.Up] = "Up", [Key.Down] = "Down", [Key.Left] = "Left", [Key.Right] = "Right",
    };

    private static readonly Dictionary<MenuInputAction, string> PadEvents = new()
    {
        [MenuInputAction.Up] = "Up", [MenuInputAction.Down] = "Down", [MenuInputAction.Left] = "Left", [MenuInputAction.Right] = "Right",
        [MenuInputAction.Accept] = "Accept", [MenuInputAction.Back] = "Cancel", [MenuInputAction.Favourite] = "XButton",
        [MenuInputAction.Compare] = "YButton", [MenuInputAction.Sort] = "Done", [MenuInputAction.TabPrev] = "LShoulder",
        [MenuInputAction.TabNext] = "RShoulder", [MenuInputAction.PageUp] = "LTrigger", [MenuInputAction.PageDown] = "RTrigger",
    };

    private readonly CharacterCreatorController _creator;
    private readonly LooksModeController _modes;
    private readonly string _id;
    private readonly Action<float>? _onOrbit;
    private readonly SwfScroll _scroll = new();
    private SwfTranslations? _words;
    private Key _heldKey = Key.None;
    private double _heldFor;
    private bool _controllerShown;
    private bool _orbitDragging;

    public SwfLooksMenu(CharacterCreatorController creator, LooksModeController modes, string id = "looks_menu", Action<float>? onOrbit = null)
    {
        _creator = creator;
        _modes = modes;
        _id = id;
        _onOrbit = onOrbit;
    }

    public override string Id => _id;

    public override bool IsModal => true;

    public override bool PausesGame => false;

    public override bool CloseOnBack => false;

    public override bool RouteMouseToGui => true;

    protected override string Entry => LooksMenuArt.Movie;

    protected override bool Tinted => true;

    public override double? HintStageTop => LooksMenuArt.HintTop;

    public override bool HintsInArt => Shell?.HasNode(LooksMenuArt.ButtonHintBar) ?? false;

    private SwfTranslations Words => _words ??= SwfMovieSource.Translations();

    public override void _Ready()
    {
        base._Ready();
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;
        GrabFocus();
    }

    public override void _EnterTree()
    {
        _modes.Changed += Refresh;
        _creator.Finished += OnCreatorFinished;
    }

    public override void _ExitTree()
    {
        _modes.Changed -= Refresh;
        _creator.Finished -= OnCreatorFinished;
    }

    public override void SyncArtHints()
    {
        if (Shell is not null && _controllerShown != UsingController)
            Refresh();
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (!PadEvents.TryGetValue(action, out var name))
            return false;
        if (action is MenuInputAction.TabPrev or MenuInputAction.TabNext)
            _modes.SetBumper(0, true);
        return _modes.UserEvent(name, !UsingController);
    }

    public override void _Process(double delta)
    {
        if (_heldKey == Key.None)
            return;
        if (!Repeatable(_heldKey))
        {
            _heldKey = Key.None;
            return;
        }
        if (_modes.Sculpting)
        {
            _modes.HoldRepeat(KeyEvents[_heldKey], delta);
            return;
        }
        _heldFor += delta;
        _modes.SetBumper(_heldFor, false);
        _modes.RepeatEvent(KeyEvents[_heldKey]);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationFocusExit || what == NotificationWMWindowFocusOut)
            _heldKey = Key.None;
    }

    private bool Repeatable(Key code) => _modes.Sculpting
        ? code is Key.A or Key.D or Key.S or Key.W or Key.Up or Key.Down or Key.Left or Key.Right
        : _modes.Mode == LooksMode.Feature && _modes.Feature == LooksFeature.Extras && code is Key.A or Key.D;

    protected override void Refresh()
    {
        _controllerShown = UsingController;
        base.Refresh();
    }

    protected override SwfBindings Bindings() => LooksMenuArt.Build(_modes, Words, UsingController, _scroll);

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventKey key)
        {
            HandleKey(key);
            return;
        }
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel)
        {
            if (_modes.Sculpting)
                _modes.UserEvent(wheel.ButtonIndex == MouseButton.WheelUp ? "PageUp" : "PageDown", true);
            AcceptEvent();
            return;
        }
        if (input is InputEventMouseMotion motion)
        {
            HandleMotion(motion);
            return;
        }
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } click)
            HandleClick(click);
    }

    private void HandleKey(InputEventKey key)
    {
        var code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code is Key.Q or Key.Tab or Key.Pageup or Key.Pagedown or Key.Backspace && !key.CtrlPressed && !key.AltPressed)
        {
            AcceptEvent();
            return;
        }
        if (!KeyEvents.TryGetValue(code, out var name) || key.CtrlPressed || key.AltPressed)
            return;
        AcceptEvent();
        if (!key.Pressed)
        {
            if (code == _heldKey)
                _heldKey = Key.None;
            return;
        }
        if (key.Echo)
            return;
        (GetParent() as MenuHost)?.Router.Note(MenuDevice.Keyboard);
        _heldKey = Repeatable(code) ? code : Key.None;
        _heldFor = 0;
        _modes.BeginHold();
        _modes.SetBumper(0, true);
        _modes.UserEvent(name, true);
    }

    private void HandleMotion(InputEventMouseMotion motion)
    {
        if (_orbitDragging)
        {
            _onOrbit?.Invoke((float)(-motion.Relative.X * CharGenCamera.DragSensitivity));
            AcceptEvent();
            return;
        }
        if (motion.ButtonMask.HasFlag(MouseButtonMask.Left) && TrianglePoint(motion.Position) is { } point)
        {
            _modes.WeightPointChange(point.X, point.Y);
            AcceptEvent();
            return;
        }
        if (RowAt(motion.Position) is var hover and >= 0)
            _modes.SelectRow(hover);
    }

    private void HandleClick(InputEventMouseButton click)
    {
        if (!click.Pressed)
        {
            _orbitDragging = false;
            return;
        }
        if (TrianglePoint(click.Position) is { } point)
        {
            _modes.WeightPointChange(point.X, point.Y);
        }
        else if (RowAt(click.Position) is var row and >= 0)
        {
            _modes.SelectRow(row);
            _modes.PressRow();
        }
        else
        {
            _orbitDragging = _onOrbit is not null;
        }
        AcceptEvent();
    }

    private (double X, double Y)? TrianglePoint(Vector2 view)
    {
        if (Shell is null || !_modes.TriangleVisible || !Shell.TryNodeToView(LooksMenuArt.WeightTriangle, out var map))
            return null;
        var local = map.AffineInverse() * view;
        if (local.X < 0 || local.Y < 0 || local.X > LooksModeController.TriangleSize || local.Y > LooksModeController.TriangleSize)
            return null;
        return LooksMenuArt.TrianglePoint(local.X, local.Y);
    }

    private int RowAt(Vector2 point)
    {
        if (Shell is null || !_modes.PanelVisible || !HasTemplate(LooksMenuArt.EntryTemplate))
            return -1;
        var window = LooksMenuArt.Window(_scroll, LooksMenuArt.Rows(_modes, Words));
        for (var i = 0; i < window.Rows.Count; i++)
        {
            if (RowRectInView(i).HasPoint(point))
                return window.First + i;
        }
        return -1;
    }

    private Rect2 RowRectInView(int visibleRow)
    {
        if (Shell is null)
            return default;
        if (Shell.TryNodeToView(LooksMenuArt.List, out var listMap))
        {
            var (lx, ly, lw, lh) = LooksMenuArt.LocalRowRect(visibleRow);
            return listMap * new Rect2((float)lx, (float)ly, (float)lw, (float)lh);
        }
        var (x, y, w, h) = LooksMenuArt.RowRect(visibleRow);
        return Shell.StageToView * new Rect2((float)x, (float)y, (float)w, (float)h);
    }

    private void OnCreatorFinished(bool confirmed) => (GetParent() as MenuHost)?.Stack.Remove(this);
}
