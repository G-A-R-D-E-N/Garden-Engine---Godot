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
    private const double RefreshInterval = 1.0 / 60.0;
    private ulong _fingerprint;
    private Vector2 _lastSize;
    private double _refreshAccum;
    private ulong _lastRefreshUsec;
    private bool _sizeDirty = true;
    private bool _hasApplied;
    private bool _lastHidden;
    private static Shader? _compassFadeShader;
    private int _tintVersion = -1;
    private HudColor? _appliedTint;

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
            view.ExcludeFromTint(HudArt.RadsBar);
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
        Refresh(Size);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized)
            _sizeDirty = true;
    }

    public override void _Process(double delta)
    {
        bool wantVisible = !_state.Hidden || SubtitleArt.Active(_state);
        if (_view.Visible != wantVisible)
            _view.Visible = wantVisible;
        if (!wantVisible)
            return;
        bool force = false;
        if (_lastHidden != _state.Hidden)
        {
            _lastHidden = _state.Hidden;
            force = true;
        }
        var wantTint = PowerArmorHudArt.ActiveTint(_state);
        if (_tintVersion != _state.Settings.Version || _appliedTint != wantTint)
        {
            _tintVersion = _state.Settings.Version;
            _appliedTint = wantTint;
            _view.SetTint(wantTint);
            force = true;
        }
        ulong nowUsec = Time.GetTicksUsec();
        if (_lastRefreshUsec != 0 && nowUsec >= _lastRefreshUsec)
            _refreshAccum += (nowUsec - _lastRefreshUsec) * 1e-6;
        _lastRefreshUsec = nowUsec;
        if (!force && _hasApplied && !_sizeDirty && _refreshAccum < RefreshInterval)
            return;
        Vector2 size = Size;
        bool sizeChanged = size != _lastSize;
        _sizeDirty = false;
        _refreshAccum = force || !_hasApplied || sizeChanged
            ? 0.0
            : Math.Min(_refreshAccum - RefreshInterval, RefreshInterval);
        Refresh(size, force);
    }

    private void Refresh(Vector2 size, bool force = false)
    {
        if (size.X <= 0 || size.Y <= 0)
            return;
        var bindings = HudArt.BuildInto(_bindings, _state, size.X, size.Y, _compass);
        _view.GfxBridge?.ToBindings(bindings);
        var fingerprint = bindings.ContentFingerprint();
        if (!force && _hasApplied && fingerprint == _fingerprint && size == _lastSize)
            return;
        _hasApplied = true;
        _fingerprint = fingerprint;
        _lastSize = size;
        _view.ApplyPrepared(bindings);
    }

    private static ShaderMaterial CompassFadeMaterial()
    {
        _compassFadeShader ??= new Shader
        {
            Code = "shader_type canvas_item;\nvoid fragment() { float tex_a = texture(TEXTURE, UV).a; float hud_a = tex_a > 0.001 ? clamp(COLOR.a / tex_a, 0.0, 1.0) : 0.0; float g = smoothstep(0.0, 0.95, UV.y); COLOR = vec4(0.0, 0.0, 0.0, g * g * 0.45 * hud_a); }",
        };
        return new ShaderMaterial { Shader = _compassFadeShader };
    }
}
