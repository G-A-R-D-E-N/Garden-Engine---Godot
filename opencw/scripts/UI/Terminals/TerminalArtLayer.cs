using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.UI.Swf;
using System;

namespace OpenCommonwealth.UI.Terminals;

public sealed class TerminalArtLayer
{
    private const string CrtShaderCode = """
        shader_type canvas_item;
        render_mode blend_mix;
        uniform vec3 phosphor_color : source_color = vec3(0.18, 1.0, 0.32);
        uniform float scanline_count = 360.0;
        uniform float scanline_strength = 0.10;
        uniform float vignette_strength = 0.24;
        uniform float vignette_radius = 0.72;
        uniform float phosphor_glow = 0.04;
        uniform float max_opacity = 0.65;
        void fragment() {
            float period = max(2.0, round(1.0 / (SCREEN_PIXEL_SIZE.y * scanline_count)));
            float wave = 0.5 + 0.5 * sin(FRAGCOORD.y / period * 6.2831853);
            float scan = scanline_strength * wave;
            vec2 centered = UV * 2.0 - 1.0;
            float dist = length(centered);
            float vig = smoothstep(vignette_radius, 1.42, dist) * vignette_strength;
            float glow = (1.0 - smoothstep(0.0, 1.15, dist)) * phosphor_glow;
            float dark_alpha = clamp(scan + vig, 0.0, max_opacity);
            vec3 col = phosphor_color * glow;
            float alpha = clamp(dark_alpha + glow, 0.0, max_opacity);
            COLOR = vec4(alpha > 0.0001 ? col / alpha : vec3(0.0), alpha);
        }
        """;

    private static Shader? _crtShader;
    private readonly TerminalFlowModel _flow;
    private readonly SwfStageView _stage;
    private readonly ColorRect _backdrop;
    private readonly ColorRect _crtOverlay;
    private readonly SwfStageView? _buttons;
    private readonly TerminalMetrics _metrics;
    private readonly SwfTranslations _words;
    private readonly HackingFrame? _hacking;
    private SwfListWindow? _window;
    private string _signature = string.Empty;
    private string _buttonsSignature = string.Empty;
    private string _nodeId = string.Empty;
    private bool _blink = true;

    private TerminalArtLayer(TerminalFlowModel flow, SwfStageView stage, ColorRect backdrop, ColorRect crtOverlay, SwfStageView? buttons, TerminalMetrics metrics, SwfTranslations words, HackingFrame? hacking)
    {
        _flow = flow;
        _stage = stage;
        _backdrop = backdrop;
        _crtOverlay = crtOverlay;
        _buttons = buttons;
        _metrics = metrics;
        _words = words;
        _hacking = hacking;
        stage.Visible = false;
        backdrop.Visible = false;
        crtOverlay.Visible = false;
        if (buttons is not null)
            buttons.Visible = false;
    }

    public bool Shown { get; private set; }

    public bool DrawsBar => _buttons is not null && SwfHintBars.ArtDrawsBar(Shown, _buttons.HasNode(TerminalArt.HintBar));

    public static TerminalArtLayer? TryCreate(Control host, TerminalFlowModel flow)
    {
        var font = SwfStageView.FontFor(TerminalArt.FontClass, false);
        if (font is null)
            return null;
        var px = SwfTextScale.Px(TerminalArt.FontSize);
        var metrics = new FontMetrics(font, px);
        var stage = SwfArtLayer.TryCreate(host, TerminalArt.Movie, "TerminalArt", true, TerminalArt.Required);
        if (stage is null)
            return null;
        var backdrop = new ColorRect
        {
            Name = "TerminalCrtBackdrop",
            Color = new Color(0.01f, 0.03f, 0.015f, 0.96f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false,
        };
        host.AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        host.MoveChild(backdrop, stage.GetIndex());
        var crtOverlay = CreateCrtOverlay(host);
        var buttons = SwfArtLayer.TryCreate(host, TerminalArt.ButtonsMovie, "TerminalButtonsArt", true, TerminalArt.ButtonsRequired);
        var (columns, pageLines) = TerminalArt.Fit(metrics);
        flow.Relayout(columns, pageLines);
        var hacking = HackingArt.IsMonospace(metrics) && HackingArt.Required.All(stage.HasNode) ? HackingArt.Read(new StageGeometry(stage)) : null;
        if (hacking is not null)
            flow.Hack?.Adopt(HackingArt.Options(flow.Hack.Options, metrics));
        return new TerminalArtLayer(flow, stage, backdrop, crtOverlay, buttons, metrics, SwfMovieSource.Translations(), hacking);
    }

    private static ColorRect CreateCrtOverlay(Control host)
    {
        var config = TerminalArt.CrtOverlay.Clamped();
        var tint = HudPrefs.LoadLayered();
        var material = new ShaderMaterial
        {
            Shader = _crtShader ??= new Shader { Code = CrtShaderCode },
        };
        material.SetShaderParameter("phosphor_color", new Vector3((float)tint.R, (float)tint.G, (float)tint.B));
        material.SetShaderParameter("scanline_count", (float)config.ScanlineCount);
        material.SetShaderParameter("scanline_strength", (float)config.ScanlineStrength);
        material.SetShaderParameter("vignette_strength", (float)config.VignetteStrength);
        material.SetShaderParameter("vignette_radius", (float)config.VignetteRadius);
        material.SetShaderParameter("phosphor_glow", (float)config.PhosphorGlow);
        material.SetShaderParameter("max_opacity", (float)config.MaxOpacity);
        var overlay = new ColorRect
        {
            Name = TerminalArt.CrtOverlayNodeName,
            Color = Colors.White,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = material,
            Visible = false,
        };
        host.AddChild(overlay);
        overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return overlay;
    }

    private static double[] LineWidths(string text, Font font, int px)
    {
        var paragraph = new TextParagraph
        {
            Width = (float)(TerminalArt.DisplayWidth - 2 * TerminalArt.TextGutter),
            BreakFlags = TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive,
        };
        paragraph.AddString(text, font, px);
        var widths = new double[Math.Max(1, paragraph.GetLineCount())];
        for (var i = 0; i < widths.Length; i++)
            widths[i] = paragraph.GetLineWidth(i);
        return widths;
    }

    public bool Sync(bool controller)
    {
        Shown = _flow.Phase switch
        {
            TerminalFlowPhase.Login => true,
            TerminalFlowPhase.Menu => _flow.Menu is not null,
            TerminalFlowPhase.Hacking => _hacking is not null && _flow.Hack is not null,
            _ => false,
        };
        _stage.Visible = Shown;
        _backdrop.Visible = Shown;
        _crtOverlay.Visible = Shown;
        if (_buttons is not null)
            _buttons.Visible = Shown;
        if (!Shown)
            return false;
        var bindings = _flow.Phase switch
        {
            TerminalFlowPhase.Login => TerminalArt.BuildLogin(_flow.LoginText, _blink),
            TerminalFlowPhase.Hacking => HackingArt.Build(_flow.Hack!, _metrics, _hacking!, _words, _blink),
            _ => BuildMenu(),
        };
        var signature = bindings.Signature();
        if (signature != _signature)
        {
            _signature = signature;
            _stage.Apply(bindings);
        }
        if (_buttons is not null)
        {
            var bar = TerminalArt.BuildButtons(_flow.Hints, _words, controller);
            var barSignature = bar.Signature();
            if (barSignature != _buttonsSignature)
            {
                _buttonsSignature = barSignature;
                _buttons.Apply(bar);
            }
        }
        return true;
    }

    public int ButtonHintAt(Vector2 position) =>
        _buttons is not null ? _buttons.BarHintAt(TerminalArt.HintBar, position - _buttons.Position) : -1;

    private SwfBindings BuildMenu()
    {
        var menu = _flow.Menu!;
        var prior = menu.NodeId == _nodeId && _window is not null ? _window.First : menu.ScrollTop;
        _nodeId = menu.NodeId;
        var layout = TerminalArt.Layout(menu, _metrics, prior);
        _window = layout.Window;
        return TerminalArt.Build(menu, _metrics, _blink, layout);
    }

    public void Tick(bool controller)
    {
        var on = TerminalArt.BlinkOn(Time.GetTicksMsec() / 1000.0);
        if (!Shown || on == _blink)
            return;
        _blink = on;
        Sync(controller);
    }

    public int RowAt(Vector2 point)
    {
        if (!Shown || _window is null || !_stage.TryNodeToView(TerminalArt.List, out var toView))
            return -1;
        var local = toView.AffineInverse() * point;
        if (local.X < 0 || local.X > TerminalArt.BarX + TerminalArt.BarSpan || local.Y < 0)
            return -1;
        var row = (int)Math.Floor(local.Y / TerminalArt.EntryPitch);
        return row < _window.Rows.Count ? _window.First + row : -1;
    }

    public int CellAt(Vector2 point)
    {
        if (!Shown || _flow.Hack is not { } hack || !_stage.TryNodeToView(TerminalArt.DisplayField, out var toView))
            return -1;
        var local = toView.AffineInverse() * point;
        return HackingArt.CellAt(hack.Geometry, local.X, local.Y, _metrics);
    }

    private sealed class StageGeometry(SwfStageView stage) : HackingStage
    {
        public override bool Origin(string path, out double x, out double y) => stage.Metrics.Origin(path, out x, out y);

        public override bool HackingStageSize(string path, out double width, out double height) => stage.NodeSize(path, out width, out height);
    }

    private sealed class FontMetrics(Font font, int px) : TerminalMetrics
    {
        public override double LineHeight => font.GetHeight(px) + TerminalArt.LineLeading;

        public override double TerminalTextWidth(string text) => font.GetStringSize(text, HorizontalAlignment.Left, -1, px).X;

        public override IReadOnlyList<double> LineWidths(string text) => TerminalArtLayer.LineWidths(text, font, px);
    }
}
