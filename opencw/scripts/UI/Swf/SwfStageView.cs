using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public partial class SwfStageView : Control
{
    private readonly record struct IndexedNode(string Path, string ParentPath, Node2D Node, bool BaseVisible, Transform2D BaseTransform);

    private readonly Dictionary<string, Node2D> _nodes = new();
    private readonly List<IndexedNode> _indexedNodes = new();
    private readonly Dictionary<string, Label> _labels = new();
    private readonly HashSet<string> _wrapped = new();
    private readonly Dictionary<string, (Vector2 Position, Vector2 Size)> _labelBoxes = new();
    private readonly Dictionary<string, Node2D> _templates = new();
    private readonly List<Node> _listLabels = new();
    private readonly HashSet<string> _hintBarPaths = new();
    private readonly List<(string Path, SwfPlace Place, int Depth)> _placeOrder = new();
    private readonly List<Node> _bracketNodes = new();
    private readonly List<string> _fullWidthPaths = new();
    private readonly SwfStageHints _hints;
    private readonly SwfStageGfxDriver _gfx;
    private readonly SwfStageSpritePool _spritePool;
    private SwfBindings? _lastBindings;
    private ulong _lastHintsHash;
    private ulong _lastBracketsHash;
    private ulong _lastListsHash;
    private Transform2D _lastOverlayTransform;
    private bool _hasHints;
    private bool _hasBrackets;
    private bool _hasLists;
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

    public SwfStageView()
    {
        _gfx = new SwfStageGfxDriver(this);
        _spritePool = new SwfStageSpritePool(this);
        _hints = new SwfStageHints(this);
    }

    internal Node2D? Canvas => _canvas;

    internal Dictionary<string, Node2D> StageNodes => _nodes;

    internal Dictionary<string, Label> StageLabels => _labels;

    internal Dictionary<string, Node2D> StageTemplates => _templates;

    public SwfGfxBridge? GfxBridge => _gfx.Bridge;

    public IReadOnlyDictionary<string, (int Frame, bool Playing)> ClipFrames => _gfx.ClipFrames;

    public int FrameLabelCount => _gfx.FrameLabelCount;

    public void RegisterFrameLabel(string path, string label, int frame) => _gfx.RegisterFrameLabel(path, label, frame);

    public int TotalFrames(string path) => _gfx.TotalFrames(path);

    public bool TryGetFrame(string path, out int frame, out bool playing) => _gfx.TryGetFrame(path, out frame, out playing);

    public void EnsureBridge() => _gfx.EnsureBridge();

    public bool CornerFit
    {
        get => _cornerFit;
        set
        {
            _cornerFit = value;
            Fit();
        }
    }

    private readonly HashSet<string> _untintedPaths = new(StringComparer.Ordinal);

    public void SetTint(HudColor tint)
    {
        _tinted = true;
        Modulate = new Color((float)tint.R, (float)tint.G, (float)tint.B);
        ApplyUntintedOverrides();
    }

    internal void ExcludeFromTint(string path)
    {
        _untintedPaths.Add(path);
        ApplyUntintedOverrides();
    }

    internal void StretchFullWidth(string path)
    {
        if (!_fullWidthPaths.Contains(path))
            _fullWidthPaths.Add(path);
        ApplyFullWidth();
    }

    internal void ApplySubtreeMaterial(string pathPrefix, string segmentName, Material material)
    {
        foreach (var (path, node) in _nodes)
            if (path.StartsWith(pathPrefix, StringComparison.Ordinal) && path.Contains(segmentName, StringComparison.Ordinal))
                ApplyMaterialRecursive(node, material);
    }

    private static void ApplyMaterialRecursive(Node node, Material material)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Sprite2D sprite && sprite.Name == "Art")
                sprite.Material = material;
            else if (child is Sprite2D copy && (copy.Name == "Shadow" || copy.Name == "Glow"))
                copy.Visible = false;
            else
                ApplyMaterialRecursive(child, material);
        }
    }

    private Color InverseTint(float alpha)
    {
        var floor = (float)HudColor.Min;
        return new(1f / MathF.Max(floor, Modulate.R), 1f / MathF.Max(floor, Modulate.G), 1f / MathF.Max(floor, Modulate.B), alpha);
    }

    private void ApplyUntintedOverrides()
    {
        if (!_tinted || _untintedPaths.Count == 0)
            return;
        var inv = InverseTint(1f);
        foreach (var path in _untintedPaths)
            if (_nodes.TryGetValue(path, out var node))
                node.Modulate = inv;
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

    public double SceneFrameRate => _rate;

    public bool Mount(string path, Node2D content)
    {
        if (!_nodes.TryGetValue(path, out var host))
            return false;
        host.AddChild(content);
        return true;
    }

    public ISwfMetrics Metrics => new StageMetrics(this);

    private sealed class StageMetrics : ISwfMetrics
    {
        private readonly SwfStageView _view;

        public StageMetrics(SwfStageView view)
        {
            _view = view;
        }

        public bool Origin(string path, out double x, out double y)
        {
            x = y = 0;
            if (!_view._nodes.TryGetValue(path, out var node))
                return false;
            var origin = node.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D().Origin;
            x = origin.X;
            y = origin.Y;
            return true;
        }

        public bool TextSpan(string path, string text, out double left, out double right)
        {
            left = right = 0;
            if (!Origin(path, out var x, out _) || !_view._labels.TryGetValue(path, out var label) || !_view._labelBoxes.TryGetValue(path, out var box))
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
                var rect = t * ArtLocalRect(art, texture);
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

    public static Font? FontFor(string fontClass, bool? bold = null)
    {
        var heavy = bold ?? fontClass.Contains("Bold", StringComparison.OrdinalIgnoreCase);
        if (SwfFontCatalog.Exported(fontClass, heavy) is { } exported)
            return exported;
        if (heavy)
            return _boldFont ??= LoadFallbackFont(BoldFontPath);
        return _regularFont ??= LoadFallbackFont(RegularFontPath);
    }

    private static Font? LoadFallbackFont(string path)
    {
        if (!ResourceLoader.Exists(path))
            return null;
        var loaded = ResourceLoader.Load<Font>(path);
        if (loaded is FontFile fontFile && fontFile.Duplicate() is FontFile copy)
        {
            SwfFontCatalog.ApplyMsdf(copy);
            return copy;
        }
        return loaded;
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += Fit;
        EnsureBridge();
    }

    public override void _Process(double delta) => _gfx.Process(Engine.TimeScale > 0 ? delta / Engine.TimeScale : delta, _lastBindings is not null);

    public void LoadScene(PackedScene scene)
    {
        _canvas = scene.Instantiate<Node2D>();
        if (_canvas.HasMeta(SwfSceneConverter.StageMeta))
            _size = _canvas.GetMeta(SwfSceneConverter.StageMeta).AsVector2();
        if (_canvas.HasMeta(SwfSceneConverter.RateMeta) && _canvas.GetMeta(SwfSceneConverter.RateMeta).AsDouble() is > 0 and var rate)
            _rate = rate;
        AddChild(_canvas);
        _indexedNodes.Clear();
        _spritePool.Clear();
        _hasHints = false;
        _hasBrackets = false;
        _hasLists = false;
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
                var baseVis = n.GetMeta(SwfSceneConverter.VisibleMeta).AsBool();
                var baseTx = n.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D();
                _indexedNodes.Add(new IndexedNode(path, ParentOf(path), n, baseVis, baseTx));
                if (n.GetNodeOrNull<Label>("Text") is { } label)
                {
                    _labels[path] = label;
                    _labelBoxes[path] = (label.Position, label.HasMeta(SwfSceneConverter.WrapBoxMeta) ? label.GetMeta(SwfSceneConverter.WrapBoxMeta).AsVector2() : label.Size);
                    if (StyleLabel(label))
                        _wrapped.Add(path);
                    if (path.EndsWith("/RolloverName_tf", StringComparison.Ordinal))
                        label.VerticalAlignment = VerticalAlignment.Bottom;
                }
            }
            Index(c);
        }
    }

    public void Apply(SwfBindings b)
    {
        EnsureBridge();
        _gfx.Bridge!.ToBindings(b);
        ApplyPrepared(b);
    }

    internal void ApplyPrepared(SwfBindings b)
    {
        _lastBindings = b;
        foreach (var (framePath, directive) in b.Frames)
            _gfx.SetFrame(framePath, directive.Frame, directive.Playing);
        var hollow = b.Hollow.Count > 0 ? b.HollowWithTemplate(_templates.ContainsKey) : null;
        ApplyNodeTransforms(b, hollow);
        ApplyFullWidth();
        ApplyTextAndPlacement(b);
        _spritePool.Apply(b);
        ApplyOverlaysAndLists(b, hollow);
    }

    private void ApplyNodeTransforms(SwfBindings b, IReadOnlySet<string>? hollow)
    {
        _hintBarPaths.Clear();
        for (int i = 0; i < b.HintBars.Count; i++)
            _hintBarPaths.Add(b.HintBars[i].Path);
        for (int i = 0; i < _indexedNodes.Count; i++)
        {
            var entry = _indexedNodes[i];
            var path = entry.Path;
            var node = entry.Node;
            bool hiddenByHollow = hollow is not null && hollow.Contains(entry.ParentPath) && !_hintBarPaths.Contains(path);
            node.Visible = (entry.BaseVisible || b.Show.Contains(path)) && !b.Hide.Contains(path) && !hiddenByHollow;
            var t = entry.BaseTransform;
            if (b.FillX.TryGetValue(path, out var f))
            {
                var fraction = (float)Math.Clamp(f, 0, 1);
                if (fraction <= 0f)
                    node.Visible = false;
                else
                    t.X *= fraction;
            }
            if (b.FillRight.TryGetValue(path, out var right))
            {
                var fraction = (float)Math.Clamp(right.Fraction, 0, 1);
                if (fraction <= 0f)
                    node.Visible = false;
                else
                {
                    t.Origin += t.X.Normalized() * (float)right.Width * (1f - fraction);
                    t.X *= fraction;
                }
            }
            if (b.ScaleY.TryGetValue(path, out var stretch))
                t.Y *= (float)stretch;
            node.Transform = t;
            var a = b.Alpha.TryGetValue(path, out var alpha) ? (float)Math.Clamp(alpha, 0, 1) : 1f;
            node.Modulate = _tinted && _untintedPaths.Contains(path)
                ? InverseTint(a)
                : new Color(1f, 1f, 1f, a);
        }
    }

    private void ApplyTextAndPlacement(SwfBindings b)
    {
        if (b.Place.Count == 1)
        {
            foreach (var (path, place) in b.Place)
                if (_nodes.TryGetValue(path, out var placed) && placed.GetParent() is Node2D parent)
                    placed.Transform = Placed(parent, placed.Transform, place);
        }
        else if (b.Place.Count > 1)
        {
            _placeOrder.Clear();
            foreach (var (path, place) in b.Place)
                _placeOrder.Add((path, place, SlashDepth(path)));
            _placeOrder.Sort(static (a, c) => c.Depth.CompareTo(a.Depth));
            for (int i = 0; i < _placeOrder.Count; i++)
                if (_nodes.TryGetValue(_placeOrder[i].Path, out var placed) && placed.GetParent() is Node2D parent)
                    placed.Transform = Placed(parent, placed.Transform, _placeOrder[i].Place);
        }
        foreach (var (path, text) in b.Text)
            if (_labels.TryGetValue(path, out var label))
                SetText(path, label, text);
        foreach (var (path, rgb) in b.SpeechTint)
            if (_labels.TryGetValue(path, out var tinted))
                tinted.AddThemeColorOverride("font_color", new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f));
        foreach (var (path, pitch) in b.LinePitch)
            if (_labels.TryGetValue(path, out var label))
                SetLinePitch(label, pitch);
    }

    private static int SlashDepth(string path)
    {
        int count = 0;
        for (int i = 0; i < path.Length; i++)
            if (path[i] == '/')
                count++;
        return count;
    }


    private void ApplyOverlaysAndLists(SwfBindings b, IReadOnlySet<string>? hollow)
    {
        RaiseHollowHintBars(b, hollow);
        var stageTx = _canvas?.Transform ?? Transform2D.Identity;
        bool txChanged = stageTx != _lastOverlayTransform;
        _lastOverlayTransform = stageTx;

        ulong hintsHash = b.HintsFingerprint();
        if (!_hasHints || txChanged || hintsHash != _lastHintsHash)
        {
            _hasHints = true;
            _lastHintsHash = hintsHash;
            _hints.Apply(b);
        }
        else
            _hints.Refresh(b);
        foreach (var header in b.Headers)
            PlaceHeaderArrow(header);
        ulong bracketsHash = b.BracketsFingerprint();
        if (!_hasBrackets || txChanged || bracketsHash != _lastBracketsHash || b.Headers.Count > 0)
        {
            _hasBrackets = true;
            _lastBracketsHash = bracketsHash;
            ApplyBrackets(b);
        }
        ApplyListOverlays(b, txChanged);
    }

    private void RaiseHollowHintBars(SwfBindings b, IReadOnlySet<string>? hollow)
    {
        if (hollow is null) return;
        for (int i = 0; i < b.HintBars.Count; i++)
            if (hollow.Contains(ParentOf(b.HintBars[i].Path)) && _nodes.TryGetValue(b.HintBars[i].Path, out var host) && host.GetParent() is { } above)
                above.MoveChild(host, -1);
    }

    private void ApplyListOverlays(SwfBindings b, bool txChanged)
    {
        ulong listsHash = b.ListsFingerprint();
        if (_hasLists && !txChanged && listsHash == _lastListsHash) return;
        _hasLists = true;
        _lastListsHash = listsHash;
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

    internal static void SetLinePitch(Label label, double pitch) =>
        label.AddThemeConstantOverride("line_spacing", (int)Math.Round(pitch - label.GetThemeFont("font").GetHeight(label.GetThemeFontSize("font_size"))));

    private Transform2D Placed(Node2D parent, Transform2D local, SwfPlace place)
    {
        var parentStage = _canvas!.GlobalTransform.AffineInverse() * parent.GlobalTransform;
        var move = new Transform2D(new Vector2((float)place.Scale, 0), new Vector2(0, (float)place.Scale), new Vector2((float)place.Tx, (float)place.Ty));
        return parentStage.AffineInverse() * move * parentStage * local;
    }

    internal void SetText(string path, Label label, string text)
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

    internal static bool StyleLabel(Label label)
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

    internal static void BindTemplateNodes(Node parent, SwfBindings b)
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

    public IReadOnlyDictionary<string, Rect2> HintRects => _hints.Rects;

    public int BarHintAt(string bar, Vector2 point) => _hints.BarHintAt(bar, point);

    private static Rect2 ArtLocalRect(Sprite2D art, Texture2D texture) =>
        art.HasMeta(SwfSceneConverter.ArtSizeMeta) && art.HasMeta(SwfSceneConverter.ArtPadMeta)
            ? new Rect2(
                Vector2.One * ((float)art.GetMeta(SwfSceneConverter.ArtPadMeta).AsDouble() * SwfSceneConverter.Oversample),
                art.GetMeta(SwfSceneConverter.ArtSizeMeta).AsVector2() * SwfSceneConverter.Oversample)
            : new Rect2(Vector2.Zero, texture.GetSize());

    internal static Rect2? Extent(Node2D node, Transform2D world)
    {
        Rect2? bounds = node is Sprite2D { Texture: { } texture } sprite && sprite.Name != "Shadow" && sprite.Name != "Glow"
            ? world * ArtLocalRect(sprite, texture)
            : null;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D inner && Extent(inner, world * inner.Transform) is { } part)
                bounds = bounds is { } sofar ? sofar.Merge(part) : part;
        }
        return bounds;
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

    internal bool ShownInCanvas(Node2D n)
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
        ApplyFullWidth();
    }

    private void ApplyFullWidth()
    {
        if (_canvas is null || _fullWidthPaths.Count == 0 || _size.X <= 0f || _size.Y <= 0f)
            return;
        var s = Math.Min(Size.X / _size.X, Size.Y / _size.Y);
        if (s <= 0f)
            return;
        var stageW = Size.X / s;
        var ratio = Math.Max(1f, stageW / _size.X);
        var padX = (stageW - _size.X) * 0.5f;
        foreach (var path in _fullWidthPaths)
        {
            if (!_nodes.TryGetValue(path, out var node) || !node.HasMeta(SwfSceneConverter.TransformMeta))
                continue;
            var baseT = node.GetMeta(SwfSceneConverter.TransformMeta).AsTransform2D();
            node.Transform = new Transform2D(baseT.X * ratio, baseT.Y, new Vector2(baseT.Origin.X - padX, baseT.Origin.Y));
        }
    }
}
