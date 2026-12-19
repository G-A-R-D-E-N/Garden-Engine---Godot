using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Vats;

public partial class VatsMenu : MenuView
{
    private const double TriggerPress = 0.7;
    private const double TriggerRelease = 0.3;
    private const double StickPress = 0.5;
    private const double StickRelease = 0.35;

    private static readonly IReadOnlyDictionary<Key, VatsCommand> KeyCommands = new Dictionary<Key, VatsCommand>
    {
        [Key.W] = VatsCommand.PartUp,
        [Key.S] = VatsCommand.PartDown,
        [Key.Q] = VatsCommand.Queue,
        [Key.A] = VatsCommand.CyclePrevious,
        [Key.D] = VatsCommand.CycleNext,
        [Key.Enter] = VatsCommand.Accept,
        [Key.KpEnter] = VatsCommand.Accept,
        [Key.E] = VatsCommand.Accept,
        [Key.Space] = VatsCommand.Critical,
    };

    private static readonly IReadOnlyDictionary<JoyButton, VatsCommand> PadCommands = new Dictionary<JoyButton, VatsCommand>
    {
        [JoyButton.DpadUp] = VatsCommand.PartUp,
        [JoyButton.DpadDown] = VatsCommand.PartDown,
        [JoyButton.LeftShoulder] = VatsCommand.CyclePrevious,
        [JoyButton.RightShoulder] = VatsCommand.CycleNext,
        [JoyButton.A] = VatsCommand.Accept,
        [JoyButton.X] = VatsCommand.Critical,
    };

    private readonly VatsMenuModel _model;
    private readonly VatsCanvas _canvas;
    private readonly VatsMenuLifecycle _lifecycle;
    private SwfStageView? _art;
    private SwfTranslations _words = SwfTranslations.Empty;
    private string _artSignature = string.Empty;
    private readonly Key _openingKey;
    private readonly JoyButton _openingPad;
    private bool _returnKey;
    private bool _returnPad;
    private bool _trigger;
    private bool _up;
    private bool _down;
    private bool _right;
    private bool _left;

    public VatsMenu(VatsMenuModel model, Key openingKey = Key.Q, JoyButton openingPad = JoyButton.Y)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _lifecycle = new VatsMenuLifecycle(model, RemoveFromStack, outcome => Finished?.Invoke(outcome));
        _openingKey = openingKey;
        _openingPad = openingPad;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
        _canvas = new VatsCanvas { Name = "Canvas", Model = model };
        AddChild(_canvas);
        _canvas.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public event Action<VatsOutcome>? Finished;

    public override string Id => "vats_menu";

    public override bool IsModal => true;

    public override bool CloseOnBack => false;

    public VatsMenuModel Model => _model;

    public Action<double>? PlaybackTick { get; set; }

    public bool SlowsWorld { get; init; }

    public bool PausesWorld => !SlowsWorld || _model.Phase == VatsPhase.Playback;

    public override bool HandleAction(MenuInputAction action) => true;

    public bool ArtActive => _art is not null;

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_art is not null, _art?.HasNode(VatsArt.HintBar) ?? false);

    public override void SyncArtHints()
    {
        if (_art is not null)
            Sync();
    }

    public override void _Ready() => TryAddArt();

    private void TryAddArt()
    {
        var art = SwfArtLayer.TryCreate(this, VatsArt.Movie, "VatsMenuArt", true, VatsArt.Required);
        if (art is null)
            return;
        if (!art.HasTemplate(VatsArt.PartTemplate) || !art.HasTemplateNode(VatsArt.PartTemplate, VatsArt.ChanceField) || !Array.TrueForAll(VatsArt.BracketTemplates, art.HasTemplate))
        {
            SwfArtLayer.Fail(VatsArt.Movie);
            art.QueueFree();
            return;
        }
        _art = art;
        _words = SwfMovieSource.Translations();
        MoveChild(art, 0);
        _canvas.ArtActive = true;
        _canvas.Visible = false;
        Sync();
    }

    public override void OnOpened()
    {
        _model.Changed -= Sync;
        _model.Changed += Sync;
        _lifecycle.Attach();
        _model.Begin();
        ArmIfReleased();
        Sync();
    }

    public override void OnClosed()
    {
        try { _lifecycle.StackRemoved(); }
        finally
        {
            _model.Changed -= Sync;
            base.OnClosed();
        }
    }

    public override void _Process(double delta)
    {
        if (_model.Phase == VatsPhase.Closed)
            return;
        ArmIfReleased();
        PlaybackTick?.Invoke(delta);
        _model.Refresh();
    }

    public override void _Input(InputEvent input)
    {
        if (_model.Phase == VatsPhase.Closed || !IsVisibleInTree() || (GetParent() as MenuHost)?.TopView != this)
            return;
        switch (input)
        {
            case InputEventKey key:
                if (!key.Echo)
                    HandleKey(key);
                break;
            case InputEventJoypadButton pad:
                HandlePad(pad);
                break;
            case InputEventJoypadMotion motion:
                HandleAxis(motion);
                break;
            case InputEventMouseMotion motion:
                if (_canvas.PartAt(motion.Position) is { } hovered)
                    _model.SelectPart(hovered);
                break;
            case InputEventMouseButton click:
                if (click.Pressed && click.ButtonIndex == MouseButton.Left && _canvas.PartAt(click.Position) is { } part)
                    _model.QueuePart(part);
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }

    private void HandleKey(InputEventKey key)
    {
        Key code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code is Key.Tab or Key.Escape)
        {
            if (key.Pressed)
                _returnKey = true;
            else if (_returnKey)
            {
                _returnKey = false;
                _model.Handle(VatsCommand.Return);
            }
            return;
        }
        if (!key.Pressed)
            return;
        if (KeyCommands.TryGetValue(code, out var command))
            _model.Handle(command);
    }

    private void HandlePad(InputEventJoypadButton pad)
    {
        if (pad.ButtonIndex == JoyButton.B)
        {
            if (pad.Pressed)
                _returnPad = true;
            else if (_returnPad)
            {
                _returnPad = false;
                _model.Handle(VatsCommand.Return);
            }
            return;
        }
        if (!pad.Pressed)
            return;
        if (PadCommands.TryGetValue(pad.ButtonIndex, out var command))
            _model.Handle(command);
    }

    private void HandleAxis(InputEventJoypadMotion motion)
    {
        double value = motion.AxisValue;
        if (motion.Axis == JoyAxis.TriggerRight)
        {
            if (Edge(ref _trigger, value, TriggerPress, TriggerRelease))
                _model.Handle(VatsCommand.Queue);
        }
        else if (motion.Axis == JoyAxis.LeftY)
        {
            if (Edge(ref _up, -value, StickPress, StickRelease))
                _model.Handle(VatsCommand.PartUp);
            if (Edge(ref _down, value, StickPress, StickRelease))
                _model.Handle(VatsCommand.PartDown);
        }
        else if (motion.Axis == JoyAxis.RightX)
        {
            if (Edge(ref _right, value, StickPress, StickRelease))
                _model.Handle(VatsCommand.CycleNext);
            if (Edge(ref _left, -value, StickPress, StickRelease))
                _model.Handle(VatsCommand.CyclePrevious);
        }
    }

    private static bool Edge(ref bool held, double value, double press, double release)
    {
        if (!held && value >= press)
        {
            held = true;
            return true;
        }
        if (held && value < release)
            held = false;
        return false;
    }

    private void ArmIfReleased()
    {
        if (!_model.IsArmed && !Input.IsPhysicalKeyPressed(_openingKey) && !Input.IsJoyButtonPressed(0, _openingPad))
            _model.Arm();
    }

    private void RemoveFromStack()
    {
        var host = GetParent() as MenuHost;
        if (host is not null && host.Stack.Contains(this))
            host.Stack.Remove(this);
    }

    private void Sync()
    {
        if (!IsInstanceValid(this))
            return;
        if (_art is { } art)
        {
            _canvas.StageToView = art.StageToView;
            var bindings = VatsArt.Build(_model, _words, UsingController);
            var signature = bindings.Signature();
            if (signature != _artSignature)
            {
                _artSignature = signature;
                art.Apply(bindings);
            }
            _canvas.LayoutArt();
            return;
        }
        _canvas.QueueRedraw();
    }
}
