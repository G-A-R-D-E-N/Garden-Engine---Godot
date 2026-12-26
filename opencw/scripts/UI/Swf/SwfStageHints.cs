using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Swf;

internal sealed class SwfStageHints
{
    private const double HintRowHeight = 26;
    private const uint HintWhiteRgb = (255u << 16) | (255u << 8) | 255u;

    private readonly List<Node> _hintNodes = new();
    private readonly Dictionary<string, Rect2> _hintRects = new();
    private readonly Dictionary<string, Color> _speechTintRestores = new(StringComparer.Ordinal);
    private readonly List<string> _speechTintStale = new();
    private readonly List<(string Bar, int Index, Node2D Entry, double Width)> _barHints = new();
    private readonly SwfStageView _view;

    public SwfStageHints(SwfStageView view) => _view = view;

    public IReadOnlyDictionary<string, Rect2> Rects => _hintRects;

    public void ApplySpeechTint(Dictionary<string, Label> labels, Dictionary<string, uint> speechTint, Color hudTint)
    {
        if (_speechTintRestores.Count > 0)
        {
            _speechTintStale.Clear();
            foreach (var path in _speechTintRestores.Keys)
                if (!speechTint.ContainsKey(path))
                    _speechTintStale.Add(path);
            for (int i = 0; i < _speechTintStale.Count; i++)
            {
                var path = _speechTintStale[i];
                if (labels.TryGetValue(path, out var label) && GodotObject.IsInstanceValid(label))
                    label.AddThemeColorOverride("font_color", _speechTintRestores[path]);
                _speechTintRestores.Remove(path);
            }
        }
        foreach (var (path, rgb) in speechTint)
        {
            if (!labels.TryGetValue(path, out var label) || !GodotObject.IsInstanceValid(label))
                continue;
            if (!_speechTintRestores.ContainsKey(path))
                _speechTintRestores[path] = label.GetThemeColor("font_color");
            var (r, g, b) = DialogueArt.CompensateSpeechRgb(rgb, hudTint.R, hudTint.G, hudTint.B);
            label.AddThemeColorOverride("font_color", new Color((float)r, (float)g, (float)b));
        }
    }

    public int BarHintAt(string bar, Vector2 point)
    {
        if (_view.Canvas is not { } canvas)
            return -1;
        foreach (var (path, index, entry, width) in _barHints)
        {
            var toView = canvas.Transform * canvas.GlobalTransform.AffineInverse() * entry.GlobalTransform;
            if (path == bar && (toView * new Rect2(0f, 0f, (float)width, (float)HintRowHeight)).HasPoint(point))
                return index;
        }
        return -1;
    }

    public void Apply(SwfBindings b)
    {
        foreach (var old in _hintNodes)
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _hintNodes.Clear();
        _hintRects.Clear();
        _barHints.Clear();
        foreach (var hint in b.Hints)
            PlaceHint(hint, true);
        foreach (var bar in b.HintBars)
            PlaceBar(bar);
    }

    public void Refresh(SwfBindings b)
    {
        _hintRects.Clear();
        foreach (var hint in b.Hints)
            PlaceHint(hint, false);
        foreach (var bar in b.HintBars)
            RefreshBarBrackets(bar);
    }

    private void RefreshBarBrackets(SwfHintBar bar)
    {
        if (!_view.StageNodes.TryGetValue(bar.Path, out var host) || host.GetNodeOrNull<Node2D>("HintEntries") is not { } strip)
            return;
        var half = -strip.Position.X;
        PlaceBracket(bar.Path + "/" + SwfHintBars.LeftBracket, -half - 6, true);
        PlaceBracket(bar.Path + "/" + SwfHintBars.RightBracket, half + 6, false);
    }

    private void PlaceBar(SwfHintBar bar)
    {
        if (!_view.StageNodes.TryGetValue(bar.Path, out var host))
            return;
        var font = SwfStageView.FontFor("", false);
        var keyFont = SwfStageView.FontFor("", true);
        var px = SwfTextScale.Px(SwfHintBars.FontSize);
        var strip = new Node2D { Name = "HintEntries" };
        host.AddChild(strip);
        _hintNodes.Add(strip);
        var shadow = ShadowOf(host);
        var style = new HintRowStyle(keyFont, px, shadow);
        double x = 0;
        var index = 0;
        foreach (var hint in bar.Hints)
        {
            var entry = new Node2D { Name = "Hint", Position = new Vector2((float)x, 0f), Modulate = new Color(1f, 1f, 1f, hint.Enabled ? 1f : (float)SwfHintBars.DisabledAlpha) };
            strip.AddChild(entry);
            var iconWidth = AddHintIcon(entry, new HintIconSpec(hint.Glyph, hint.Key, 0, 1f), style);
            var textGap = hint.Text.Length > 0 ? 6.0 : 0.0;
            var textWidth = hint.Text.Length > 0 ? TextWidth(font, hint.Text, px) : 0.0;
            if (hint.Text.Length > 0)
                entry.AddChild(SwfStageSpritePool.SpriteLabel(new SwfSpriteText(hint.Text, iconWidth + textGap, 0, textWidth, HintRowHeight, SwfHintBars.FontSize, false, HintWhiteRgb, SwfAlign.Left), shadow));
            var secondWidth = hint.Glyph2 != SwfHintBars.NoGlyph || hint.Key2.Length > 0
                ? AddHintIcon(entry, new HintIconSpec(hint.Glyph2, hint.Key2, iconWidth + textGap + textWidth, hint.Enabled2 ? 1f : (float)SwfHintBars.DisabledAlpha), style)
                : 0;
            _barHints.Add((bar.Path, index++, entry, iconWidth + textGap + textWidth + secondWidth));
            x += iconWidth + textGap + textWidth + secondWidth + SwfHintBars.Gap;
        }
        var width = Math.Max(0, x - SwfHintBars.Gap);
        strip.Position = new Vector2((float)(-width / 2), 3f);
        if (bar.Hints.Count > 0 && width > 0)
        {
            var padX = 10f;
            var glass = new ColorRect
            {
                Name = "HintBarGlass",
                Color = new Color(0f, 0f, 0f, 0.58f),
                Position = new Vector2(-padX, -2f),
                Size = new Vector2((float)width + padX * 2f, (float)HintRowHeight + 4f),
                ZIndex = -1,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            strip.AddChild(glass);
        }
        PlaceBracket(bar.Path + "/" + SwfHintBars.LeftBracket, -width / 2 - 6, true);
        PlaceBracket(bar.Path + "/" + SwfHintBars.RightBracket, width / 2 + 6, false);
    }

    private readonly record struct HintIconSpec(char GlyphCode, string Key, double Offset, float Alpha);
    private readonly record struct HintRowStyle(Font? KeyFont, int Px, Vector3? Shadow);

    private double AddHintIcon(Node2D entry, HintIconSpec spec, HintRowStyle style)
    {
        var glyph = spec.GlyphCode == SwfHintBars.NoGlyph ? null : SwfGlyphs.Get("$Controller_Buttons_inverted", spec.GlyphCode);
        const double keyPadX = 8.0;
        double textW = glyph is null ? TextWidth(style.KeyFont, spec.Key, style.Px) : 0;
        double width = glyph is { } g ? g.Art.Advance + 4 : Math.Max(24.0, textW + keyPadX * 2);
        var icon = new Node2D { Name = "Icon", Position = new Vector2((float)spec.Offset, 0f), Modulate = new Color(1f, 1f, 1f, spec.Alpha) };
        entry.AddChild(icon);
        if (glyph is { } shown)
            AddGlyphSprites(icon, shown, style.Shadow);
        else
        {
            var boxH = (float)(HintRowHeight - 4);
            var boxW = (float)width;
            var fill = new ColorRect
            {
                Name = "KeycapFill",
                Color = new Color(0f, 0f, 0f, 0.55f),
                Position = new Vector2(0f, 2f),
                Size = new Vector2(boxW, boxH),
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            icon.AddChild(fill);
            var border = new Line2D
            {
                Name = "KeycapBorder",
                Width = 1.5f,
                DefaultColor = Colors.White,
                Closed = true,
                Points = new[]
                {
                    new Vector2(0.75f, 2.75f),
                    new Vector2(boxW - 0.75f, 2.75f),
                    new Vector2(boxW - 0.75f, 2f + boxH - 0.75f),
                    new Vector2(0.75f, 2f + boxH - 0.75f),
                },
            };
            icon.AddChild(border);
            icon.AddChild(SwfStageSpritePool.SpriteLabel(new SwfSpriteText(spec.Key, 0, 0, width, HintRowHeight, SwfHintBars.FontSize - 2, true, HintWhiteRgb, SwfAlign.Center), style.Shadow));
        }
        return width;
    }

    private static void AddGlyphSprites(Node2D icon, (SwfGlyphArt Art, Texture2D Tex, Vector2 Offset) shown, Vector3? shadow)
    {
        var pos = new Vector2(2f, 2f + (float)shown.Art.Ascent) + shown.Offset;
        var scale = new Vector2(1f / SwfSceneConverter.Oversample, 1f / SwfSceneConverter.Oversample);
        if (shadow is { } sh)
            icon.AddChild(new Sprite2D { Name = "GlyphShadow", Texture = shown.Tex, Centered = false, Scale = scale, Position = pos + new Vector2((float)sh.X, (float)sh.Y), SelfModulate = new Color(0f, 0f, 0f, (float)sh.Z), TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmapsAnisotropic });
        icon.AddChild(new Sprite2D { Name = "Glyph", Texture = shown.Tex, Centered = false, Scale = scale, Position = pos, TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmapsAnisotropic });
    }

    private void PlaceBracket(string path, double edge, bool rightEdge)
    {
        if (!_view.StageNodes.TryGetValue(path, out var node) || SwfStageView.Extent(node, node.Transform) is not { } rect)
            return;
        var shift = (float)(edge - (rightEdge ? rect.End.X : rect.Position.X));
        node.Position += new Vector2(shift, 0f);
        _view.InvalidateNodeState(path);
    }

    private static double TextWidth(Font? font, string text, int px) =>
        (font?.GetStringSize(text, HorizontalAlignment.Left, -1, px).X ?? text.Length * px * 0.5) + 4;

    private void PlaceHint(SwfHint hint, bool createGlyph)
    {
        var textPath = hint.Path + "/textField_tf";
        var iconPath = hint.Path + "/IconHolderInstance";
        if (!_view.StageNodes.TryGetValue(hint.Path, out var button) || !_view.StageNodes.TryGetValue(textPath, out var textNode) || !_view.StageLabels.TryGetValue(textPath, out var label)
            || !_view.StageNodes.TryGetValue(iconPath, out var holder) || !_view.StageNodes.TryGetValue(iconPath + "/IconAnimInstance", out var anim))
            return;
        var font = label.GetThemeFont("font");
        var fontSize = label.GetThemeFontSize("font_size");
        var glyph = SwfGlyphs.Get(hint.Focused ? "$Controller_Buttons" : "$Controller_Buttons_inverted", hint.Glyph);
        var iconWidth = (glyph is { } g ? g.Art.Advance : font.GetStringSize(hint.Fallback, HorizontalAlignment.Left, -1, 16).X) + 4;
        var textWidth = font.GetStringSize(hint.Text, HorizontalAlignment.Left, -1, fontSize).X + 4;
        var iconX = hint.RightJustified ? -iconWidth : 0;
        var textX = hint.RightJustified ? iconX - textWidth : iconWidth;
        holder.Position = new Vector2((float)iconX, holder.Position.Y);
        _view.InvalidateNodeState(iconPath);
        label.Size = new Vector2((float)textWidth, label.Size.Y);
        label.Position = new Vector2((float)(textX - textNode.Position.X + 2), label.Position.Y);
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.SelfModulate = Untinted(hint.Rgb);
        if (createGlyph)
            AddHintArt(anim, glyph, hint.Fallback, ShadowOf(button));
        var top = textNode.Position.Y + label.Position.Y;
        var box = new Rect2((float)Math.Min(iconX, textX), top, (float)(iconWidth + textWidth), label.Size.Y);
        var stage = _view.Canvas!.GlobalTransform.AffineInverse() * button.GlobalTransform;
        _hintRects[hint.Path] = _view.Canvas.Transform * stage * box;
    }

    private static Vector3? ShadowOf(Node node) =>
        node.HasMeta(SwfSceneConverter.ShadowMeta) ? node.GetMeta(SwfSceneConverter.ShadowMeta).AsVector3() : null;

    private void AddHintArt(Node2D anim, (SwfGlyphArt Art, Texture2D Tex, Vector2 Offset)? glyph, string fallbackText, Vector3? shadow)
    {
        if (glyph is { } shown)
        {
            var first = anim.GetChildCount();
            AddGlyphSprites(anim, shown, shadow);
            for (var i = first; i < anim.GetChildCount(); i++)
                _hintNodes.Add(anim.GetChild(i));
            return;
        }
        var fallback = SwfSceneConverter.MakeLabel(fallbackText, 16, Colors.White);
        fallback.Position = new Vector2(2f, 2f);
        if (shadow is { } sh)
        {
            fallback.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, (float)sh.Z));
            fallback.AddThemeConstantOverride("shadow_offset_x", (int)Math.Round(sh.X, MidpointRounding.AwayFromZero));
            fallback.AddThemeConstantOverride("shadow_offset_y", (int)Math.Round(sh.Y, MidpointRounding.AwayFromZero));
            fallback.AddThemeConstantOverride("shadow_outline_size", 1);
        }
        anim.AddChild(fallback);
        _hintNodes.Add(fallback);
    }

    private Color Untinted(uint rgb) => new(Unscale(rgb >> 16, _view.Modulate.R), Unscale(rgb >> 8, _view.Modulate.G), Unscale(rgb, _view.Modulate.B));

    private static float Unscale(uint channel, float tint)
    {
        var wanted = (channel & 0xFF) / 255f;
        return tint <= 0.001f ? wanted : Math.Min(1f, wanted / tint);
    }
}
