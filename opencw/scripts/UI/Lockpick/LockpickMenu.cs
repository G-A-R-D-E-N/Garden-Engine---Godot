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

    private readonly LockpickMenuModel _model;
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
        MouseMode = Input.MouseModeEnum.Captured;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;
    }

    public event Action<LockpickOutcome, int>? Finished;

    public override string Id => "lockpick_menu";

    public override bool IsModal => true;

    public override bool CloseOnBack => false;

    public LockpickMenuModel Model => _model;

    public bool ArtActive => _art is not null && _scene is not null;

    public bool DiagramShown => false;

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
            {
                FailArt(null, null);
                return;
            }
            scene = LockpickScene3D.TryCreate();
            if (scene is null)
            {
                FailArt(null, art);
                return;
            }
            AddChild(scene);
            scene.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            MoveChild(scene, art.GetIndex());
            _scene = scene;
            _art = art;
            _words = SwfMovieSource.Translations();
            scene.Open(_model.View);
            OnAudioCue(LockpickEnterCue);
            Sync();
        }
        catch (Exception e)
        {
            GD.PushWarning($"Lockpick art unavailable: {e.Message}");
            FailArt(scene, art);
        }
    }

    private void FailArt(LockpickScene3D? scene, SwfStageView? art)
    {
        _scene = null;
        _art = null;
        _artSignature = string.Empty;
        MouseMode = Input.MouseModeEnum.Visible;
        scene?.QueueFree();
        art?.QueueFree();
        SwfMovieSource.ReportArtFailure(this, LockpickArt.Movie);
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

    private OpenCommonwealth.Services.Ui.Hud.HudState? _hiddenHud;
    private int _hudHideToken;

    public override void OnOpened()
    {
        _hiddenHud = GameUI.Current?.Hud.State;
        _hudHideToken = _hiddenHud?.PushHidden() ?? 0;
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
        _hiddenHud?.PopHidden(_hudHideToken);
        _hiddenHud = null;
        _hudHideToken = 0;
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
                else if (motion.Axis is JoyAxis.RightX or JoyAxis.RightY)
                    _model.SetTurnStick(motion.Axis == JoyAxis.RightX ? LockpickTurnKey.PadStickX : LockpickTurnKey.PadStickY, motion.AxisValue);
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
        if (code is Key.Escape or Key.Tab)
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
        if (_art is { } art)
            SyncArt(art);
    }
}
