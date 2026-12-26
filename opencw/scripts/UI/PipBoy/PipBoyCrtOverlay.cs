using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using System;

namespace OpenCommonwealth.UI.PipBoy;

internal static class PipBoyCrtOverlay
{
    public const string NodeName = "PipBoyCrtOverlay";

    private const string CrtShaderCode = """
shader_type canvas_item;
uniform sampler2D screen_tex : hint_screen_texture, repeat_disable, filter_linear;
uniform vec3 phosphor_tint = vec3(0.08, 1.0, 0.09);
uniform float scanline_count = 240.0;
uniform float scanline_strength = 0.14;
uniform float vignette_strength = 0.22;
uniform float phosphor_glow = 0.06;
uniform float roll_speed = 0.08;
uniform float roll_strength = 0.05;

void fragment() {
    vec4 src = texture(screen_tex, SCREEN_UV);
    float scan = 0.5 + 0.5 * sin(SCREEN_UV.y * scanline_count * 6.2831853);
    float scan_mul = 1.0 - scanline_strength * (1.0 - scan);
    float roll_pos = fract(TIME * roll_speed);
    float roll_dist = abs(SCREEN_UV.y - roll_pos);
    roll_dist = min(roll_dist, 1.0 - roll_dist);
    float roll = smoothstep(0.08, 0.0, roll_dist) * roll_strength;
    vec2 centered = SCREEN_UV * 2.0 - 1.0;
    float vig = 1.0 - dot(centered, centered) * vignette_strength;
    float luma = max(src.r, max(src.g, src.b));
    vec3 col = src.rgb * scan_mul * clamp(vig, 0.55, 1.0);
    col += phosphor_tint * (luma * phosphor_glow + roll * (0.25 + luma * 0.75));
    COLOR = vec4(col, src.a);
}
""";

    private static Shader? _shader;

    public static ColorRect Create(PipboyCrtSettings? settings = null)
    {
        var cfg = (settings ?? PipboyCrtSettings.Default).Clamped();
        var tint = PipboyPrefs.Load();
        var material = new ShaderMaterial
        {
            Shader = _shader ??= new Shader { Code = CrtShaderCode },
        };
        material.SetShaderParameter("phosphor_tint", new Vector3((float)tint.R, (float)tint.G, (float)tint.B));
        material.SetShaderParameter("scanline_count", (float)cfg.ScanlineCount);
        material.SetShaderParameter("scanline_strength", (float)cfg.ScanlineStrength);
        material.SetShaderParameter("vignette_strength", (float)cfg.VignetteStrength);
        material.SetShaderParameter("phosphor_glow", (float)cfg.PhosphorGlow);
        material.SetShaderParameter("roll_speed", (float)cfg.RollSpeed);
        material.SetShaderParameter("roll_strength", (float)cfg.RollStrength);
        var overlay = new ColorRect
        {
            Name = NodeName,
            Color = Colors.White,
            Material = material,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ZIndex = 10,
        };
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return overlay;
    }

    public static void EnsureAttached(Control host)
    {
        if (host.GetNodeOrNull<ColorRect>(NodeName) is not null)
            return;
        host.AddChild(Create());
    }
}

internal sealed partial class PipBoyRadioOscilloscope : Node2D
{
    private static readonly Color Ink = new(1f, 1f, 1f, 0.92f);
    private readonly double[] _samples = new double[PipboyRadioWave.SampleCount];
    private readonly Vector2[] _points = new Vector2[PipboyRadioWave.SampleCount];
    private bool _active;

    public PipBoyRadioOscilloscope()
    {
        Name = "RadioOscilloscope";
    }

    public void SetActive(bool active)
    {
        if (_active == active)
            return;
        _active = active;
        Visible = active;
        SetProcess(active);
        if (active)
            QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!_active)
            return;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_active)
            return;
        var phase = Time.GetTicksMsec() * 0.001;
        var amp = PipboyRadioWave.BaseAmplitude * PipboyRadioWave.AmplitudeScale(phase, true, false);
        PipboyRadioWave.Sample(phase, true, false, _samples);
        var step = (float)(PipboyRadioWave.WaveWidth / Math.Max(1, _samples.Length - 1));
        for (int i = 0; i < _samples.Length; i++)
            _points[i] = new Vector2(i * step, (float)(_samples[i] * amp));
        DrawPolyline(_points, Ink, 2.0f, true);
    }
}
