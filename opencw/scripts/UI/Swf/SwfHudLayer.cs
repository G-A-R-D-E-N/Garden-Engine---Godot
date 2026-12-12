using System;
using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.UI.Swf;

public partial class SwfHudLayer : Control
{
    private readonly HudState _state;
    private readonly CompassModel _compass = new();
    private readonly SwfStageView _view;
    private string _signature = "";
    private int _tintVersion = -1;

    public SwfGfxBridge? GfxBridge => _view.GfxBridge;

    private SwfHudLayer(HudState state, SwfStageView view)
    {
        _state = state;
        _view = view;
    }

    public static SwfHudLayer? Create(HudState state)
    {
        SwfHudLayer? layer = null;
        try
        {
            var scene = SwfSceneConverter.LoadOrConvert(HudArt.Movie, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(HudArt.Movie));
            if (scene is null)
                return null;
            var view = new SwfStageView { Name = "HUDMenu", CornerFit = true };
            layer = new SwfHudLayer(state, view) { Name = "SwfHud" };
            layer.AddChild(view);
            view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            view.LoadScene(scene);
            view.EnsureBridge();
            SwfGfxLive.Register("HUDMenu", HudArt.Movie, view.GfxBridge!);
            state.Settings.BaselineTint = HudPrefs.LoadLayered();
            return layer;
        }
        catch (Exception e)
        {
            GD.PushWarning($"HUD art could not be drawn: {e.Message}");
            layer?.Free();
            return null;
        }
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ProcessMode = ProcessModeEnum.Always;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (_tintVersion != _state.Settings.Version)
        {
            _tintVersion = _state.Settings.Version;
            _view.SetTint(_state.Settings.Tint);
        }
        Refresh();
    }

    private void Refresh()
    {
        if (Size.X <= 0 || Size.Y <= 0)
            return;
        var bindings = HudArt.Build(_state, Size.X, Size.Y, _compass);
        _view.GfxBridge?.ToBindings(bindings);
        var signature = bindings.Signature() + "|" + Size.X + "x" + Size.Y;
        if (signature == _signature)
            return;
        _signature = signature;
        _view.Apply(bindings);
    }
}
