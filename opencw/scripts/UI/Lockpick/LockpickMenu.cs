using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Lockpick;

public partial class LockpickMenu : MenuView
{
    private const string LockpickEnterCue = "enter";
    private static readonly Color Ink = new(0.55f, 1f, 0.7f, 1f);
    private static readonly Color Dim = new(0.7f, 0.8f, 0.72f, 1f);

    private readonly LockpickMenuModel _model;
    private readonly Label _title;
    private readonly Label _pins;
    private readonly Label _instruction;
    private readonly LockpickDiagram _diagram;
    private readonly VBoxContainer _column;
    private SwfStageView? _art;
    private LockpickScene3D? _scene;
    private SwfTranslations _words = SwfTranslations.Empty;
    private string _artSignature = string.Empty;
    private bool _closing;
    private AudioStreamPlayer? _tension;

    public LockpickMenu(LockpickMenuModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;

        var shade = new ColorRect { Name = "Shade", Color = new Color(0f, 0f, 0f, 0.7f), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var column = _column = new VBoxContainer { Name = "Column", MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center };
        AddChild(column);
        column.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 24);
        _title = MakeLabel("Title", 28, Ink);
        _pins = MakeLabel("Pins", 20, Ink);
        _diagram = new LockpickDiagram { Name = "Diagram", Model = model, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        _instruction = MakeLabel("Instruction", 16, Dim);
        column.AddChild(_title);
        column.AddChild(_pins);
        column.AddChild(_diagram);
        column.AddChild(_instruction);
    }

    public event Action<LockpickOutcome, int>? Finished;

    public override string Id => "lockpick_menu";

    public override bool IsModal => true;

    public override bool CloseOnBack => false;

    public override Input.MouseModeEnum MouseMode => Input.MouseModeEnum.Captured;

    public LockpickMenuModel Model => _model;

    public bool ArtActive => _art is not null && _scene is not null;

    public bool DiagramShown => _diagram.IsVisibleInTree();

    public override bool HandleAction(MenuInputAction action) => true;

    public override void _Ready() => TryAddArt();

    public override IReadOnlyList<MenuHint> Hints => LockpickArt.Hints(_model.CanExit, _words);

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_art is not null, _art?.HasNode(LockpickArt.HintBar) ?? false);

    public override void SyncArtHints()
    {
        if (_art is not null)
            Sync();
    }

    private void TryAddArt()
    {
        LockpickScene3D? scene = null;
        SwfStageView? art = null;
        try
        {
            art = SwfArtLayer.TryCreate(this, LockpickArt.Movie, "LockpickingMenuArt", true, LockpickArt.Required);
            if (art is null)
                return;
            scene = LockpickScene3D.TryCreate();
            if (scene is null)
            {
                art.QueueFree();
                return;
            }
            AddChild(scene);
            scene.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            MoveChild(scene, art.GetIndex());
            _scene = scene;
            _art = art;
            _words = SwfMovieSource.Translations();
            _column.Visible = false;
            scene.Open(_model.View);
            OnAudioCue(LockpickEnterCue);
            Sync();
        }
        catch (Exception e)
        {
            GD.PushWarning($"Lockpick art unavailable, using the drawn menu: {e.Message}");
            DropArt(scene, art);
        }
    }

    private void DropArt(LockpickScene3D? scene, SwfStageView? art)
    {
        _scene = null;
        _art = null;
        _artSignature = string.Empty;
        _column.Visible = true;
        scene?.QueueFree();
        art?.QueueFree();
    }

    private void SyncArt(SwfStageView art)
    {
        var bindings = LockpickArt.Build(_model, _words);
        var signature = bindings.Signature();
        if (signature == _artSignature)
            return;
        _artSignature = signature;
        art.Apply(bindings);
    }

    private void OnPinBroken(int left) => _scene?.BreakPin();

    public override void OnOpened()
    {
        _model.PinBroken -= OnPinBroken;
        _model.PinBroken += OnPinBroken;
        _model.Changed -= Sync;
        _model.Changed += Sync;
        _model.Closed -= OnModelClosed;
        _model.Closed += OnModelClosed;
        _model.AudioCue -= OnAudioCue;
        _model.AudioCue += OnAudioCue;
        Sync();
    }

    public override void OnClosed()
    {
        _model.Abort();
        _model.PinBroken -= OnPinBroken;
        _model.Changed -= Sync;
        _model.Closed -= OnModelClosed;
        _model.AudioCue -= OnAudioCue;
        StopTension();
        base.OnClosed();
    }

    private void OnAudioCue(string cue)
    {
        if (cue == InteractionSoundMap.TensionStop)
        {
            StopTension();
            return;
        }
        if (InteractionSoundMap.LockpickEditorId(cue) is not { } editorId)
            return;
        if (cue != InteractionSoundMap.TensionStart)
        {
            MenuSounds.PlayEditorId(this, editorId);
            return;
        }
        StopTension();
        _tension = MenuSounds.PlayEditorId(this, editorId, true);
    }

    private void StopTension()
    {
        if (_tension is { } player && IsInstanceValid(player))
        {
            player.Stop();
            player.QueueFree();
        }
        _tension = null;
    }

    public override void _Process(double delta)
    {
        if (_model.Phase == LockpickMenuPhase.Closed)
            return;
        _model.Tick(delta);
        if (_scene?.Advance(delta, _model.View) == true)
            OnAudioCue(LockpickEnterCue);
    }

    public override void _Input(InputEvent input)
    {
        if (_model.Phase == LockpickMenuPhase.Closed || !IsVisibleInTree() || (GetParent() as MenuHost)?.TopView != this)
            return;
        switch (input)
        {
            case InputEventKey key:
                _model.NoteDevice(false);
                if (!key.Echo)
                    HandleKey(key);
                break;
            case InputEventJoypadButton pad:
                _model.NoteDevice(true);
                HandlePad(pad);
                break;
            case InputEventJoypadMotion motion:
                if (motion.Axis == JoyAxis.LeftX)
                    _model.SetStick(motion.AxisValue);
                break;
            case InputEventMouseMotion motion:
                _model.NoteDevice(false);
                _model.MovePickMouse(motion.Relative.X);
                break;
            case InputEventMouseButton:
                break;
            default:
                return;
        }
        GetViewport().SetInputAsHandled();
    }

    private void HandleKey(InputEventKey key)
    {
        Key code = key.Keycode == Key.None ? key.PhysicalKeycode : key.Keycode;
        if (code == Key.Escape)
        {
            if (key.Pressed)
                _model.PressCancel(LockpickCancelKey.Escape);
            else
                _model.ReleaseCancel(LockpickCancelKey.Escape);
            return;
        }
        LockpickTurnKey? turn = code switch
        {
            Key.W => LockpickTurnKey.W,
            Key.A => LockpickTurnKey.A,
            Key.S => LockpickTurnKey.S,
            Key.D => LockpickTurnKey.D,
            _ => null,
        };
        if (turn is { } found)
            _model.SetTurn(found, key.Pressed);
    }

    private void HandlePad(InputEventJoypadButton pad)
    {
        if (pad.ButtonIndex == JoyButton.A)
            _model.SetTurn(LockpickTurnKey.PadA, pad.Pressed);
        else if (pad.ButtonIndex == JoyButton.B)
        {
            if (pad.Pressed)
                _model.PressCancel(LockpickCancelKey.PadB);
            else
                _model.ReleaseCancel(LockpickCancelKey.PadB);
        }
    }

    private void OnModelClosed(LockpickOutcome outcome, int broken)
    {
        if (_closing)
            return;
        _closing = true;
        var host = GetParent() as MenuHost;
        if (host is not null && host.Stack.Contains(this))
            host.Stack.Remove(this);
        Finished?.Invoke(outcome, broken);
    }

    private void Sync()
    {
        if (!IsInstanceValid(this))
            return;
        _title.Text = _model.Title;
        _pins.Text = _model.PinsText;
        _instruction.Text = string.IsNullOrEmpty(_model.Message) ? _model.Instruction : _model.Message;
        if (_art is { } art)
        {
            SyncArt(art);
            return;
        }
        _diagram.QueueRedraw();
    }

    private static Label MakeLabel(string name, int size, Color color)
    {
        var label = new Label
        {
            Name = name,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }
}
