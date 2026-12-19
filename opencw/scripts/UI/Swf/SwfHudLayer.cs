using System;
using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.UI.Swf;

public partial class SwfHudLayer : Control
{
    private readonly HudState _state;
    private readonly CompassModel _compass = new();
    private readonly SwfBindings _bindings = new();
    private readonly SwfStageView _view;
    private ulong _fingerprint;
    private Vector2 _lastSize;
    private bool _hasApplied;
    private static Shader? _compassFadeShader;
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
            view.ApplySubtreeMaterial("BottomCenterGroup_mc/CompassWidget_mc", "CompassBGHolder_mc", CompassFadeMaterial());
            view.ExcludeFromTint(SubtitleArt.Clip + "/SubtitleText_tf");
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
        var bindings = HudArt.BuildInto(_bindings, _state, Size.X, Size.Y, _compass);
        _view.GfxBridge?.ToBindings(bindings);
        var fingerprint = bindings.ContentFingerprint();
        if (_hasApplied && fingerprint == _fingerprint && Size == _lastSize)
            return;
        _hasApplied = true;
        _fingerprint = fingerprint;
        _lastSize = Size;
        _view.ApplyPrepared(bindings);
    }

    private static ShaderMaterial CompassFadeMaterial()
    {
        _compassFadeShader ??= new Shader { Code = "shader_type canvas_item;\nvoid fragment() { float fade = clamp(COLOR.a * 2.0, 0.0, 1.0); float g = smoothstep(0.22, 0.92, UV.y); COLOR = vec4(0.0, 0.0, 0.0, g * g * 0.45 * fade); }" };
        return new ShaderMaterial { Shader = _compassFadeShader };
    }
}
