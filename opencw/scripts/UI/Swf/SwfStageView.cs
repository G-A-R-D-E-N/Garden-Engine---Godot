using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public partial class SwfStageView : Control
{
    private readonly Dictionary<string, Node2D> _nodes = new();
    private readonly Dictionary<string, Label> _labels = new();
    private readonly HashSet<string> _wrapped = new();
    private readonly Dictionary<string, (Vector2 Position, Vector2 Size)> _labelBoxes = new();
    private readonly Dictionary<string, Node2D> _templates = new();
    private readonly List<Node> _listLabels = new();
    private readonly List<Node> _clones = new();
    private readonly HashSet<string> _missingSets = new();
    private readonly List<Node> _hintNodes = new();
    private readonly List<Node> _bracketNodes = new();
    private readonly Dictionary<string, Rect2> _hintRects = new();
    private Node2D? _canvas;
    private Vector2 _size = new(1280f, 720f);
    private double _rate = 30;
    private bool _cornerFit;
    private bool _tinted;
    private static Font? _boldFont;
    private static Font? _regularFont;

    private const string BoldFontPath = "res://assets/UI/Fonts/RobotoCondensed-Bold.ttf";
    private const string RegularFontPath = "res://assets/UI/Fonts/RobotoCondensed-Regular.ttf";
    private const float WrapLines = 4f;
    private const float ListTop = 34f;
    private const float ListRow = 26f;
    private const float ListWidth = 300f;
    private const double HintRowHeight = 26;

    public bool CornerFit
    {
        get => _cornerFit;
        set
        {
            _cornerFit = value;
            Fit();
        }
    }

    public void SetTint(HudColor tint)
    {
        _tinted = true;
        Modulate = new Color((float)tint.R, (float)tint.G, (float)tint.B);
    }

    public bool Has(string path) => _nodes.ContainsKey(path);

    public SwfTextField? Field(string path)
    {
        if (!_nodes.TryGetValue(path, out var node) || !_labels.TryGetValue(path, out var label))
            return null;
        var origin = node.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D().Origin;
        var ink = label.GetThemeColor("font_color");
        var rgb = ((uint)Math.Round(ink.R * 255f) << 16) | ((uint)Math.Round(ink.G * 255f) << 8) | (uint)Math.Round(ink.B * 255f);
        var box = _labelBoxes[path];
        return new SwfTextField(origin.X + box.Position.X, origin.Y + box.Position.Y, box.Size.X, box.Size.Y, label.GetThemeFontSize("font_size"), rgb,
            label.HasMeta(SwfSceneConverter.FontClassMeta) ? label.GetMeta(SwfSceneConverter.FontClassMeta).AsString() : "");
    }

    public double FrameRate => _rate;

    public bool Mount(string path, Node2D content)
    {
        if (!_nodes.TryGetValue(path, out var host))
            return false;
        host.AddChild(content);
        return true;
    }

    public ISwfMetrics Metrics => new StageMetrics(this);

    private sealed class StageMetrics(SwfStageView view) : ISwfMetrics
    {
        public bool Origin(string path, out double x, out double y)
        {
            x = y = 0;
            if (!view._nodes.TryGetValue(path, out var node))
                return false;
            var origin = node.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D().Origin;
            x = origin.X;
            y = origin.Y;
            return true;
        }

        public bool TextSpan(string path, string text, out double left, out double right)
        {
            left = right = 0;
            if (!Origin(path, out var x, out _) || !view._labels.TryGetValue(path, out var label) || !view._labelBoxes.TryGetValue(path, out var box))
                return false;
            var width = label.GetThemeFont("font").GetStringSize(text, HorizontalAlignment.Left, -1, label.GetThemeFontSize("font_size")).X;
            var shift = label.HorizontalAlignment switch { HorizontalAlignment.Right => box.Size.X - width, HorizontalAlignment.Center => (box.Size.X - width) / 2f, _ => 0f };
            left = x + box.Position.X + shift;
            right = left + width;
            return true;
        }
    }

    public bool NodeSize(string path, out double width, out double height)
    {
        width = height = 0;
        if (_labelBoxes.TryGetValue(path, out var box))
        {
            width = box.Size.X;
            height = box.Size.Y;
            return true;
        }
        if (!_nodes.TryGetValue(path, out var node))
            return false;
        Rect2? span = null;
        Extent(node, Transform2D.Identity, ref span);
        if (span is not { } rect)
            return false;
        var basis = node.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D();
        width = rect.Size.X * basis.X.Length();
        height = rect.Size.Y * basis.Y.Length();
        return true;
    }

    private static void Extent(Node2D node, Transform2D toNode, ref Rect2? span)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is not Node2D d)
                continue;
            var t = toNode * d.Transform;
            if (d is Sprite2D art && art.Name == "Art" && art.Texture is { } texture)
            {
                var rect = t * new Rect2(Vector2.Zero, texture.GetSize());
                span = span is { } known ? known.Merge(rect) : rect;
            }
            Extent(d, t, ref span);
        }
    }

    public Rect2 TextRect(string path)
    {
        if (_canvas is null || !_labels.TryGetValue(path, out var label))
            return default;
        return _canvas.Transform * new Rect2(_canvas.ToLocal(label.GlobalPosition), label.Size);
    }

    public Transform2D StageToView => _canvas?.Transform ?? Transform2D.Identity;

    public bool TryNodeToView(string path, out Transform2D transform)
    {
        if (_canvas is null || !_nodes.TryGetValue(path, out var node))
        {
            transform = StageToView;
            return false;
        }
        var toStage = Transform2D.Identity;
        for (Node? c = node; c is Node2D d && c != _canvas; c = c.GetParent())
            toStage = d.Transform * toStage;
        transform = _canvas.Transform * toStage;
        return true;
    }

    public Rect2 ListRect(string anchor, int rows)
    {
        if (_canvas is null || !_nodes.TryGetValue(anchor, out var a))
            return default;
        return _canvas.Transform * new Rect2(_canvas.ToLocal(a.GlobalPosition) + new Vector2(0, ListTop), new Vector2(ListWidth, rows * ListRow));
    }

    // Constraint: the game's exported font wins when Radicle has it; the bundled Roboto Condensed stands in otherwise (CodeNotes:Garden Engine/history/docs/code-notes/ui-vanilla.md).
    public static Font? FontFor(string fontClass, bool? bold = null)
    {
        var heavy = bold ?? fontClass.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        if (SwfFontCatalog.Exported(fontClass, heavy) is { } exported)
            return exported;
        if (heavy)
            return _boldFont ??= ResourceLoader.Exists(BoldFontPath) ? ResourceLoader.Load<Font>(BoldFontPath) : null;
        return _regularFont ??= ResourceLoader.Exists(RegularFontPath) ? ResourceLoader.Load<Font>(RegularFontPath) : null;
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += Fit;
    }

    public void Load(PackedScene scene)
    {
        _canvas = scene.Instantiate<Node2D>();
        if (_canvas.HasMeta(SwfSceneConverter.StageMeta))
            _size = _canvas.GetMeta(SwfSceneConverter.StageMeta).AsVector2();
        if (_canvas.HasMeta(SwfSceneConverter.RateMeta) && _canvas.GetMeta(SwfSceneConverter.RateMeta).AsDouble() is > 0 and var rate)
            _rate = rate;
        AddChild(_canvas);
        Index(_canvas);
        Fit();
    }

    public bool HasTemplate(string name) => _templates.ContainsKey(name);

    public bool HasTemplateNode(string template, string path) => _templates.TryGetValue(template, out var root) && root.GetNodeOrNull<Node2D>(path) is not null;

    public bool HasNode(string path) => _nodes.ContainsKey(path);

    private void Index(Node parent)
    {
        foreach (var c in parent.GetChildren())
        {
            if (c is Node2D n && n.HasMeta(SwfSceneConverter.PathMeta))
            {
                var path = n.GetMeta(SwfSceneConverter.PathMeta).AsString();
                if (path.StartsWith(SwfStage.TemplatePrefix, StringComparison.Ordinal))
                {
                    if (path.IndexOf('/', SwfStage.TemplatePrefix.Length) < 0)
                        _templates[path[SwfStage.TemplatePrefix.Length..]] = n;
                    continue;
                }
                _nodes[path] = n;
                if (n.GetNodeOrNull<Label>("Text") is { } label)
                {
                    _labels[path] = label;
                    _labelBoxes[path] = (label.Position, label.HasMeta(SwfSceneConverter.WrapBoxMeta) ? label.GetMeta(SwfSceneConverter.WrapBoxMeta).AsVector2() : label.Size);
                    if (StyleLabel(label))
                        _wrapped.Add(path);
                }
            }
            Index(c);
        }
    }

    public void Apply(SwfBindings b)
    {
        var hollow = b.HollowWithTemplate(_templates.ContainsKey);
        foreach (var (path, node) in _nodes)
        {
            node.Visible = (node.GetMeta(SwfSceneConverter.VisibleMeta).AsBool() || b.Show.Contains(path)) && !b.Hide.Contains(path) && !(hollow.Contains(ParentOf(path)) && !b.HintBars.Any(bar => bar.Path == path));
            var t = node.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D();
            if (b.FillX.TryGetValue(path, out var f))
                t.X *= (float)Math.Clamp(f, 0, 1);
            if (b.FillRight.TryGetValue(path, out var right))
            {
                var fraction = (float)Math.Clamp(right.Fraction, 0, 1);
                t.Origin += t.X.Normalized() * (float)right.Width * (1f - fraction);
                t.X *= fraction;
            }
            if (b.ScaleY.TryGetValue(path, out var stretch))
                t.Y *= (float)stretch;
            node.Transform = t;
            node.Modulate = new Color(1f, 1f, 1f, b.Alpha.TryGetValue(path, out var alpha) ? (float)Math.Clamp(alpha, 0, 1) : 1f);
        }
        foreach (var (path, place) in b.Place.OrderByDescending(p => p.Key.Count(c => c == '/')))
            if (_nodes.TryGetValue(path, out var placed) && placed.GetParent() is Node2D parent)
                placed.Transform = Placed(parent, placed.Transform, place);
        foreach (var (path, text) in b.Text)
            if (_labels.TryGetValue(path, out var label))
                SetText(path, label, text);
        ApplySprites(b);
        foreach (var bar in b.HintBars)
            if (hollow.Contains(ParentOf(bar.Path)) && _nodes.TryGetValue(bar.Path, out var host) && host.GetParent() is { } above)
                above.MoveChild(host, -1);
        ApplyHints(b);
        foreach (var header in b.Headers)
            PlaceHeaderArrow(header);
        ApplyBrackets(b);
        foreach (var n in _listLabels)
            n.QueueFree();
        _listLabels.Clear();
        foreach (var (anchor, rows) in b.Lists)
            if (_nodes.TryGetValue(anchor, out var a) && ShownInCanvas(a))
                DrawList(a, rows);
    }

    private static string ParentOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash > 0 ? path[..slash] : "";
    }

    private Transform2D Placed(Node2D parent, Transform2D local, SwfPlace place)
    {
        var parentStage = _canvas!.GlobalTransform.AffineInverse() * parent.GlobalTransform;
        var move = new Transform2D(new Vector2((float)place.Scale, 0), new Vector2(0, (float)place.Scale), new Vector2((float)place.Tx, (float)place.Ty));
        return parentStage.AffineInverse() * move * parentStage * local;
    }

    // Constraint: fed text may be wider than the SWF field, so the box grows from its aligned edge instead of clipping.
    private void SetText(string path, Label label, string text)
    {
        label.Text = text;
        label.ClipText = false;
        if (label.SelfModulate.A <= 0f)
            label.SelfModulate = Colors.White;
        if (label.HasMeta(SwfSceneConverter.WrapBoxMeta))
        {
            label.Size = label.GetMeta(SwfSceneConverter.WrapBoxMeta).AsVector2();
            return;
        }
        if (_wrapped.Contains(path) || !_labelBoxes.TryGetValue(path, out var box))
            return;
        var width = label.GetThemeFont("font").GetStringSize(text, HorizontalAlignment.Left, -1, label.GetThemeFontSize("font_size")).X + 2f;
        var extra = Math.Max(0f, width - box.Size.X);
        var shift = label.HorizontalAlignment switch { HorizontalAlignment.Right => extra, HorizontalAlignment.Center => extra / 2f, _ => 0f };
        label.Size = new Vector2(box.Size.X + extra, box.Size.Y);
        label.Position = new Vector2(box.Position.X - shift, box.Position.Y);
    }

    private void ApplySprites(SwfBindings b)
    {
        foreach (var old in _clones)
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _clones.Clear();
        foreach (var sprite in b.Sprites)
        {
            if (!_nodes.TryGetValue(sprite.Parent, out var parent) || !ShownInCanvas(parent))
                continue;
            Node2D clone;
            if (sprite.Template.Length == 0)
                clone = new Node2D();
            else if (_templates.TryGetValue(sprite.Template, out var template) && template.Duplicate() is Node2D copy)
                clone = copy;
            else
                continue;
            clone.Visible = true;
            clone.Position = new Vector2((float)sprite.X, (float)sprite.Y);
            clone.Scale = new Vector2((float)sprite.Scale, (float)sprite.Scale);
            clone.Rotation = (float)sprite.Rotation;
            clone.Modulate = new Color(1f, 1f, 1f, (float)Math.Clamp(sprite.Alpha, 0, 1));
            if (sprite.Label is { } text)
                clone.AddChild(SpriteLabel(text));
            if (sprite.Bar is { } bar)
                AddBar(clone, bar);
            BindTemplateNodes(clone, b);
            if (sprite.Overrides is { } sets)
                ApplyCloneSets(clone, sprite.Template, sets);
            parent.AddChild(clone);
            _clones.Add(clone);
        }
    }

    private static bool StyleLabel(Label label)
    {
        if (label.HasMeta(SwfSceneConverter.WrapBoxMeta))
            label.Size = label.GetMeta(SwfSceneConverter.WrapBoxMeta).AsVector2();
        var wrapped = label.Size.Y >= WrapLines * label.GetThemeFontSize("font_size");
        if (wrapped)
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (FontFor(label.HasMeta(SwfSceneConverter.FontClassMeta) ? label.GetMeta(SwfSceneConverter.FontClassMeta).AsString() : "") is { } font)
            label.AddThemeFontOverride("font", font);
        return wrapped;
    }

    private static void BindTemplateNodes(Node parent, SwfBindings b)
    {
        foreach (var child in parent.GetChildren())
        {
            if (child is Node2D node && node.HasMeta(SwfSceneConverter.PathMeta))
            {
                var path = node.GetMeta(SwfSceneConverter.PathMeta).AsString();
                if (node.GetNodeOrNull<Label>("Text") is { } label)
                    StyleLabel(label);
                if (b.Hide.Contains(path))
                    node.Visible = false;
                if (b.FillX.TryGetValue(path, out var fill))
                {
                    var t = node.Transform;
                    t.X *= (float)Math.Clamp(fill, 0, 1);
                    node.Transform = t;
                }
            }
            BindTemplateNodes(child, b);
        }
    }

    private void ApplyCloneSets(Node2D clone, string template, IReadOnlyDictionary<string, SwfCloneSet> sets)
    {
        foreach (var (path, set) in sets)
        {
            var node = clone.GetNodeOrNull<Node2D>(path);
            if (node is null)
            {
                if (_missingSets.Add(template + "/" + path))
                    GD.PushWarning($"SWF template {template} has no {path} to bind");
                continue;
            }
            if (set.Width is not null || set.Height is not null || set.X != 0)
            {
                var t = node.Transform;
                var span = Extent(node, Transform2D.Identity) ?? default;
                if (set.Width is { } width)
                    t.X = Fit(t.X, span.Position.X, span.Size.X, width, "/Width");
                if (set.Height is { } height)
                    t.Y = Fit(t.Y, span.Position.Y, span.Size.Y, height, "/Height");
                t.Origin += new Vector2((float)set.X, 0f);
                node.Transform = t;

                Vector2 Fit(Vector2 axis, double offset, double size, double target, string tag)
                {
                    if (SwfCloneFit.Axis(offset, size, axis.Length(), target) is not { } fit)
                    {
                        if (_missingSets.Add(template + "/" + path + tag))
                            GD.PushWarning($"SWF template {template} has no measurable art under {path}");
                        return axis;
                    }
                    t.Origin += axis.Normalized() * (float)fit.Shift;
                    return axis.Normalized() * (float)fit.Scale;
                }
            }
            if (set.Alpha is { } alpha)
                node.Modulate = new Color(1f, 1f, 1f, (float)Math.Clamp(alpha, 0, 1));
            if (set.Frame is { } frame)
                ShowFrame(node, template, path, frame);
            if (set.Text is not null || set.Rgb is not null || set.Wrap)
            {
                if (node.GetNodeOrNull<Label>("Text") is { } label)
                    BindCloneLabel(node, label, set);
                else if (_missingSets.Add(template + "/" + path + "/Text"))
                    GD.PushWarning($"SWF template {template} has no text label under {path} to bind");
            }
        }
    }

    private void ShowFrame(Node2D node, string template, string path, int frame)
    {
        var shown = false;
        foreach (var child in node.GetChildren())
        {
            if (child is not Node2D group || !group.Name.ToString().StartsWith(SwfStage.FramePrefix, StringComparison.Ordinal))
                continue;
            group.Visible = group.Name.ToString() == SwfStage.FramePrefix + frame;
            shown |= group.Visible;
        }
        if (!shown && _missingSets.Add(template + "/" + path + "/Frame" + frame))
            GD.PushWarning($"SWF template {template} has no frame {frame} under {path} to show");
    }

    private void BindCloneLabel(Node2D node, Label label, SwfCloneSet set)
    {
        if (set.Rgb is { } rgb)
            label.AddThemeColorOverride("font_color", new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f));
        if (set.Wrap)
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (set.Text is not { } text)
            return;
        SetText(node.GetMeta(SwfSceneConverter.PathMeta).AsString(), label, text);
    }

    private static int Shrunk(Font? font, string text, int size, double width)
    {
        while (font is not null && size > 6 && font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X > width)
            size--;
        return size;
    }

    public IReadOnlyDictionary<string, Rect2> HintRects => _hintRects;

    private void ApplyHints(SwfBindings b)
    {
        foreach (var old in _hintNodes)
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _hintNodes.Clear();
        _hintRects.Clear();
        foreach (var hint in b.Hints)
            PlaceHint(hint);
        foreach (var bar in b.HintBars)
            PlaceBar(bar);
    }

    private void PlaceBar(SwfHintBar bar)
    {
        if (!_nodes.TryGetValue(bar.Path, out var host))
            return;
        var font = FontFor("", false);
        var keyFont = FontFor("", true);
        var px = SwfTextScale.Px(SwfHintBars.FontSize);
        var strip = new Node2D { Name = "HintEntries" };
        host.AddChild(strip);
        _hintNodes.Add(strip);
        double x = 0;
        foreach (var hint in bar.Hints)
        {
            var entry = new Node2D { Name = "Hint", Position = new Vector2((float)x, 0f), Modulate = new Color(1f, 1f, 1f, hint.Enabled ? 1f : (float)SwfHintBars.DisabledAlpha) };
            strip.AddChild(entry);
            var iconWidth = AddHintIcon(entry, hint.Glyph, hint.Key, 0, keyFont, px, 1f);
            var textWidth = TextWidth(font, hint.Text, px);
            entry.AddChild(SpriteLabel(new SwfSpriteText(hint.Text, iconWidth + 2, 0, textWidth, HintRowHeight, SwfHintBars.FontSize, false, 0xFFFFFF, SwfAlign.Left)));
            var secondWidth = hint.Glyph2 != SwfHintBars.NoGlyph || hint.Key2.Length > 0
                ? AddHintIcon(entry, hint.Glyph2, hint.Key2, iconWidth + textWidth, keyFont, px, hint.Enabled2 ? 1f : (float)SwfHintBars.DisabledAlpha)
                : 0;
            x += iconWidth + textWidth + secondWidth + SwfHintBars.Gap;
        }
        var width = Math.Max(0, x - SwfHintBars.Gap);
        strip.Position = new Vector2((float)(-width / 2), 0f);
        PlaceBracket(bar.Path + "/" + SwfHintBars.LeftBracket, -width / 2, true);
        PlaceBracket(bar.Path + "/" + SwfHintBars.RightBracket, width / 2, false);
    }

    private double AddHintIcon(Node2D entry, char glyphCode, string key, double offset, Font? keyFont, int px, float alpha)
    {
        var glyph = glyphCode == SwfHintBars.NoGlyph ? null : SwfGlyphs.Get("$Controller_Buttons_inverted", glyphCode);
        double width = glyph is { } g ? g.Art.Advance + 4 : TextWidth(keyFont, key, px);
        var icon = new Node2D { Name = "Icon", Position = new Vector2((float)offset, 0f), Modulate = new Color(1f, 1f, 1f, alpha) };
        entry.AddChild(icon);
        if (glyph is { } shown)
            icon.AddChild(new Sprite2D { Name = "Glyph", Texture = shown.Tex, Centered = false, Scale = new Vector2(1f / SwfSceneConverter.Oversample, 1f / SwfSceneConverter.Oversample), Position = new Vector2(2f, 2f + (float)shown.Art.Ascent) + shown.Origin });
        else
            icon.AddChild(SpriteLabel(new SwfSpriteText(key, 2, 0, width, HintRowHeight, SwfHintBars.FontSize, true, 0xFFFFFF, SwfAlign.Left)));
        return width;
    }

    private void PlaceBracket(string path, double edge, bool rightEdge)
    {
        if (!_nodes.TryGetValue(path, out var node) || Extent(node, node.Transform) is not { } rect)
            return;
        var shift = (float)(edge - (rightEdge ? rect.End.X : rect.Position.X));
        node.Position += new Vector2(shift, 0f);
    }

    private static Rect2? Extent(Node2D node, Transform2D world)
    {
        Rect2? bounds = node is Sprite2D { Texture: { } texture } ? world * new Rect2(Vector2.Zero, texture.GetSize()) : null;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D inner && Extent(inner, world * inner.Transform) is { } part)
                bounds = bounds is { } sofar ? sofar.Merge(part) : part;
        }
        return bounds;
    }

    private static double TextWidth(Font? font, string text, int px) =>
        (font?.GetStringSize(text, HorizontalAlignment.Left, -1, px).X ?? text.Length * px * 0.5) + 4;

    // Constraint: layout follows BSButtonHint.redrawUIComponent; the icon field and text field are autosized, so each is its content width plus the 2 px gutters.
    private void PlaceHint(SwfHint hint)
    {
        var textPath = hint.Path + "/textField_tf";
        var iconPath = hint.Path + "/IconHolderInstance";
        if (!_nodes.TryGetValue(hint.Path, out var button) || !_nodes.TryGetValue(textPath, out var textNode) || !_labels.TryGetValue(textPath, out var label)
            || !_nodes.TryGetValue(iconPath, out var holder) || !_nodes.TryGetValue(iconPath + "/IconAnimInstance", out var anim))
            return;
        var font = label.GetThemeFont("font");
        var fontSize = label.GetThemeFontSize("font_size");
        var glyph = SwfGlyphs.Get(hint.Focused ? "$Controller_Buttons" : "$Controller_Buttons_inverted", hint.Glyph);
        var fallback = glyph is null ? SwfSceneConverter.MakeLabel(hint.Fallback, 16, Colors.White) : null;
        var iconWidth = (glyph is { } g ? g.Art.Advance : font.GetStringSize(hint.Fallback, HorizontalAlignment.Left, -1, 16).X) + 4;
        var textWidth = font.GetStringSize(hint.Text, HorizontalAlignment.Left, -1, fontSize).X + 4;
        var iconX = hint.RightJustified ? -iconWidth : 0;
        var textX = hint.RightJustified ? iconX - textWidth : iconWidth;
        holder.Position = new Vector2((float)iconX, holder.Position.Y);
        label.Size = new Vector2((float)textWidth, label.Size.Y);
        label.Position = new Vector2((float)(textX - textNode.Position.X + 2), label.Position.Y);
        label.HorizontalAlignment = HorizontalAlignment.Left;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.SelfModulate = Colors.White;
        if (glyph is { } shown)
        {
            var sprite = new Sprite2D { Name = "Glyph", Texture = shown.Tex, Centered = false, Scale = new Vector2(1f / SwfSceneConverter.Oversample, 1f / SwfSceneConverter.Oversample), Position = new Vector2(2f, 2f + (float)shown.Art.Ascent) + shown.Origin };
            anim.AddChild(sprite);
            _hintNodes.Add(sprite);
        }
        else if (fallback is not null)
        {
            fallback.Position = new Vector2(2f, 2f);
            anim.AddChild(fallback);
            _hintNodes.Add(fallback);
        }
        var top = textNode.Position.Y + label.Position.Y;
        var box = new Rect2((float)Math.Min(iconX, textX), top, (float)(iconWidth + textWidth), label.Size.Y);
        var stage = _canvas!.GlobalTransform.AffineInverse() * button.GlobalTransform;
        _hintRects[hint.Path] = _canvas.Transform * stage * box;
    }

    private static void AddBar(Node2D clone, SwfSpriteBar bar)
    {
        var size = new Vector2((float)bar.Width, (float)bar.Height);
        var rgb = new Color(((bar.Rgb >> 16) & 0xFF) / 255f, ((bar.Rgb >> 8) & 0xFF) / 255f, (bar.Rgb & 0xFF) / 255f);
        if (bar.Track > 0)
            clone.AddChild(new ColorRect { Color = new Color(rgb, (float)bar.Track), Position = new Vector2((float)bar.X, (float)bar.Y), Size = size, MouseFilter = Control.MouseFilterEnum.Ignore });
        clone.AddChild(new ColorRect { Color = rgb, Position = new Vector2((float)bar.X, (float)bar.Y), Size = new Vector2(size.X * (float)Math.Clamp(bar.Fraction, 0, 1), size.Y), MouseFilter = Control.MouseFilterEnum.Ignore });
    }

    private static Label SpriteLabel(SwfSpriteText text)
    {
        var font = FontFor(text.FontClass, text.Bold);
        var size = Shrunk(text.Shrink ? font : null, text.Text, SwfTextScale.Px(text.FontSize), text.Width);
        var label = SwfSceneConverter.MakeLabel(text.Text, size, new Color(((text.Rgb >> 16) & 0xFF) / 255f, ((text.Rgb >> 8) & 0xFF) / 255f, (text.Rgb & 0xFF) / 255f));
        if (text.Wrap)
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.Position = new Vector2((float)text.X, (float)text.Y);
        label.Size = new Vector2((float)text.Width, (float)text.Height);
        label.HorizontalAlignment = (HorizontalAlignment)(int)text.Align;
        if (font is not null)
            label.AddThemeFontOverride("font", font);
        return label;
    }

    private void ApplyBrackets(SwfBindings b)
    {
        foreach (var old in _bracketNodes)
        {
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _bracketNodes.Clear();
        foreach (var bracket in b.Brackets)
        {
            if (!_nodes.TryGetValue(bracket.Parent, out var parent) || !ShownInCanvas(parent)
                || !_nodes.TryGetValue(bracket.Header, out var header) || !_nodes.TryGetValue(bracket.Header + SwfBindings.HeaderRightArrow, out var arrow))
                continue;
            foreach (var points in SwfBracketLines.Polylines(bracket, header.Position.X, arrow.Position.X))
            {
                var line = new Line2D { Width = (float)SwfBracketLines.LineWidth, DefaultColor = Colors.White, Points = points.Select(p => new Vector2((float)p.X, (float)p.Y)).ToArray() };
                parent.AddChild(line);
                _bracketNodes.Add(line);
            }
        }
    }

    public static int TextLines(string text, double width, int fontSize, bool bold)
    {
        var font = FontFor("", bold);
        if (font is null || text.Length == 0)
            return 1;
        var paragraph = new TextParagraph { Width = (float)width, BreakFlags = TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive };
        paragraph.AddString(text, font, SwfTextScale.Px(fontSize));
        return Math.Max(1, paragraph.GetLineCount());
    }

    public static (int Lines, double FirstWidth, double Height) TextExtent(string text, double width, int fontSize, bool bold)
    {
        var font = FontFor("", bold);
        if (font is null || text.Length == 0)
            return (1, 0, SwfTextScale.Px(fontSize));
        var paragraph = new TextParagraph { Width = (float)width, BreakFlags = TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive };
        paragraph.AddString(text, font, SwfTextScale.Px(fontSize));
        return (Math.Max(1, paragraph.GetLineCount()), paragraph.GetLineSize(0).X, paragraph.GetSize().Y);
    }

    private void PlaceHeaderArrow(string header)
    {
        if (!_labels.TryGetValue(header + SwfBindings.HeaderText, out var label)
            || !_nodes.TryGetValue(header + SwfBindings.HeaderText, out var textNode)
            || !_nodes.TryGetValue(header + SwfBindings.HeaderRightArrow, out var arrow)
            || label.Text.Length == 0)
            return;
        var width = label.GetThemeFont("font").GetStringSize(label.Text, HorizontalAlignment.Left, -1, label.GetThemeFontSize("font_size")).X;
        var x = SwfBindings.HeaderArrowX(textNode.Position.X + label.Position.X, width, label.Size.X);
        arrow.Position = new Vector2((float)x, arrow.Position.Y);
    }

    private bool ShownInCanvas(Node2D n)
    {
        for (Node? c = n; c is Node2D d && c != _canvas; c = c.GetParent())
            if (!d.Visible)
                return false;
        return true;
    }

    private void DrawList(Node2D anchor, IReadOnlyList<SwfListRow> rows)
    {
        var origin = _canvas!.ToLocal(anchor.GlobalPosition) + new Vector2(0, ListTop);
        var ink = _tinted ? Colors.White : new Color(0.6f, 1f, 0.7f);
        for (var i = 0; i < rows.Count; i++)
        {
            var at = origin + new Vector2(0, i * ListRow);
            if (rows[i].Selected)
            {
                var bar = new ColorRect { Color = new Color(ink.R, ink.G, ink.B, 0.9f), Position = at, Size = new Vector2(ListWidth, ListRow), MouseFilter = Control.MouseFilterEnum.Ignore };
                _canvas.AddChild(bar);
                _listLabels.Add(bar);
            }
            var label = SwfSceneConverter.MakeLabel(rows[i].Text, 20, rows[i].Selected ? new Color(0.05f, 0.12f, 0.07f) : ink);
            if (FontFor("") is { } font)
                label.AddThemeFontOverride("font", font);
            label.Position = at;
            label.Size = new Vector2(ListWidth, ListRow);
            _canvas.AddChild(label);
            _listLabels.Add(label);
        }
    }

    private void Fit()
    {
        if (_canvas is null)
            return;
        var s = Math.Min(Size.X / _size.X, Size.Y / _size.Y);
        _canvas.Scale = new Vector2(s, s);
        _canvas.Position = _cornerFit ? Vector2.Zero : (Size - _size * s) / 2f;
    }
}

public static class SwfArtLayer
{
    private static readonly HashSet<string> Failed = new();

    public static SwfStageView? TryCreate(Control host, string movie, string name, bool tinted = true, params string[] required) =>
        TryCreate(host, movie, name, null, tinted, required);

    public static SwfStageView? TryCreate(Control host, string movie, string name, IEnumerable<SwfTemplate>? templates, bool tinted, params string[] required)
    {
        if (Failed.Contains(movie))
            return null;
        SwfStageView? view = null;
        try
        {
            var scene = SwfSceneConverter.LoadOrConvert(movie, SwfMovieSource.Stamp(), () => SwfMovieSource.Open(movie), templates);
            if (scene is null)
                return null;
            view = new SwfStageView { Name = name };
            host.AddChild(view);
            view.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            view.Load(scene);
            if (required.FirstOrDefault(path => !view.Has(path)) is { } missing)
            {
                GD.PushWarning($"{name} art lacks {missing}, using the drawn presentation");
                Fail(movie);
                view.QueueFree();
                return null;
            }
            if (tinted)
                view.SetTint(HudPrefs.Load());
            return view;
        }
        catch (Exception e)
        {
            GD.PushWarning($"{name} art unavailable, using the drawn presentation: {e.Message}");
            Fail(movie);
            view?.QueueFree();
            return null;
        }
    }

    public static void Fail(string movie) => Failed.Add(movie);
}

public static class SwfSpecialFigures
{
    public static Dictionary<string, Node2D> Mount(SwfStageView page)
    {
        var figures = new Dictionary<string, Node2D>();
        if (!page.HasNode(PipboyArt.SpecialFigureHost))
            return figures;
        foreach (var name in PipboyArt.SpecialFigures)
        {
            if (SwfConditionFigure.Load(PipboyArt.SpecialFigure(name)) is not { } scene)
                continue;
            var figure = scene.Instantiate<Node2D>();
            figure.Visible = false;
            if (page.Mount(PipboyArt.SpecialFigureHost, figure))
                figures[name] = figure;
            else
                figure.Free();
        }
        return figures;
    }
}

public static class SwfConditionFigure
{
    public static bool Mount(SwfStageView page)
    {
        if (!page.HasNode(PipboyArt.ConditionHost) || Load(PipboyArt.ConditionBody(PipboyArt.ConditionBodyFlags)) is not { } body)
            return false;
        var figure = body.Instantiate<Node2D>();
        var scale = (float)PipboyArt.ConditionScale;
        figure.Scale = new Vector2(scale, scale);
        if (figure.GetNodeOrNull<Node2D>(PipboyArt.ConditionHeadAnchor) is { } anchor && Load(PipboyArt.ConditionHead) is { } head)
            anchor.AddChild(head.Instantiate<Node2D>());
        if (page.Mount(PipboyArt.ConditionHost, figure))
            return true;
        figure.Free();
        return false;
    }

    internal static PackedScene? Load(string entry)
    {
        try
        {
            return SwfSceneConverter.LoadOrConvert(entry, SwfMovieSource.Stamp(), () => SwfMovieSource.Open(entry));
        }
        catch (System.Exception error)
        {
            GD.PushWarning($"[UI] Pip-Boy figure art unavailable: {error.Message}");
            return null;
        }
    }
}
