using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using static OpenCommonwealth.Launcher.GraphCanvasPaint;

namespace OpenCommonwealth.Launcher;

internal sealed class GraphCanvas : Control
{
    internal sealed record PlacedNode(GraphNode Node, Rect Rect, string Group, string Language, int InDegree, int OutDegree);
    internal sealed record Group(string Name, Rect Rect, int Count, int EdgeCount);
    internal sealed record CanvasEdge(string Source, string Target, string Kind);

    readonly List<PlacedNode> _nodes = new();
    readonly List<Group> _groups = new();
    readonly List<CanvasEdge> _edges = new();
    readonly Dictionary<string, PlacedNode> _byId = new();
    readonly Dictionary<string, Group> _groupByName = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<PlacedNode>> _nodesByGroup = new(StringComparer.Ordinal);
    readonly Dictionary<(string, string), int> _groupEdgeWeights = new();
    readonly Dictionary<(string Text, int SizeBucket, bool Bold, int ColorKey), FormattedText> _textCache = new();

    readonly HashSet<string> _hiddenEdgeKinds = new(StringComparer.Ordinal);
    readonly HashSet<string> _hiddenLanguages = new(StringComparer.Ordinal);
    bool _connectedOnly;
    int _isolationHops; // 0 = all, 1 = 1-hop, 2 = 2-hop
    bool _showMinimap = true;

    int _maxNodeDegree = 1;
    int _maxGroupCount = 1;

    GraphSnapshot? _graph;
    bool _symbolsMode;
    Point _offset;
    Point _previous;
    Point _pressed;
    double _scale = 1;
    double _worldWidth = 1, _worldHeight = 1;
    bool _fit = true, _dragging, _draggingMinimap, _moved;
    string? _selected;
    string? _hoveredNode;
    string? _hoveredGroup;
    Point _pointerPos;
    bool _pointerInside;

    HashSet<string> _visibleNodes = new();
    HashSet<string> _neighborhood = new();
    HashSet<string>? _overlayNodes;
    HashSet<(string, string)>? _overlayEdges;
    IBrush? _overlayBrush;
    Pen? _overlayPen;

    public event Action<GraphNode>? NodeSelected;
    public event Action? ViewChanged;

    public int DisplayedNodes => _visibleNodes.Count;
    public int DisplayedConnections { get; private set; }
    internal string? SelectedId => _selected;
    internal double ZoomLevel => _scale;
    internal Point PanOffset => _offset;
    internal IReadOnlyList<Group> Groups => _groups;
    internal IReadOnlyList<PlacedNode> PlacedNodes => _nodes;
    internal bool ShowMinimap { get => _showMinimap; set { _showMinimap = value; InvalidateVisual(); } }
    internal int IsolationHops => _isolationHops;

    public GraphCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    public void Clear()
    {
        _graph = null;
        _selected = null;
        _hoveredNode = null;
        _hoveredGroup = null;
        _nodes.Clear();
        _groups.Clear();
        _edges.Clear();
        _byId.Clear();
        _groupByName.Clear();
        _nodesByGroup.Clear();
        _groupEdgeWeights.Clear();
        _textCache.Clear();
        _visibleNodes.Clear();
        _neighborhood.Clear();
        _overlayNodes = null;
        _overlayEdges = null;
        _overlayBrush = null;
        _overlayPen = null;
        DisplayedConnections = 0;
        InvalidateVisual();
    }

    public void SetFilters(IEnumerable<string> hiddenEdgeKinds, IEnumerable<string> hiddenLanguages, bool connectedOnly)
    {
        _hiddenEdgeKinds.Clear();
        foreach (var k in hiddenEdgeKinds) _hiddenEdgeKinds.Add(k);
        _hiddenLanguages.Clear();
        foreach (var l in hiddenLanguages) _hiddenLanguages.Add(l);
        _connectedOnly = connectedOnly;
        RecomputeVisibility();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void SetIsolation(int hops)
    {
        _isolationHops = Math.Clamp(hops, 0, 2);
        RecomputeVisibility();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void SetOverlay(HashSet<string>? overlayNodes, HashSet<(string, string)>? overlayEdges, string? hexColor)
    {
        _overlayNodes = overlayNodes;
        _overlayEdges = overlayEdges;
        if (hexColor is not null)
        {
            _overlayBrush = new SolidColorBrush(Color.Parse(hexColor));
            _overlayPen = new Pen(_overlayBrush, 2.0);
        }
        else
        {
            _overlayBrush = null;
            _overlayPen = null;
        }
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        _selected = null;
        if (_isolationHops > 0) _isolationHops = 0;
        RecomputeVisibility();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void ShowGraph(GraphSnapshot graph, bool symbols)
    {
        Clear();
        _graph = graph;
        _symbolsMode = symbols;

        var source = graph.Nodes
            .Where(n => n.Kind == (symbols ? "method" : "file"))
            .OrderBy(n => n.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Line)
            .ToArray();

        var inDeg = new Dictionary<string, int>(StringComparer.Ordinal);
        var outDeg = new Dictionary<string, int>(StringComparer.Ordinal);
        var sourceSet = source.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var edge in graph.Edges)
        {
            if (edge.Kind == "contains") continue;
            if (!sourceSet.Contains(edge.Source) || !sourceSet.Contains(edge.Target)) continue;
            outDeg[edge.Source] = outDeg.GetValueOrDefault(edge.Source) + 1;
            inDeg[edge.Target] = inDeg.GetValueOrDefault(edge.Target) + 1;
            _edges.Add(new CanvasEdge(edge.Source, edge.Target, edge.Kind));
        }

        var grouped = source
            .GroupBy(n => GroupName(n.Path))
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        const double cardW = 216;
        const double cardH = 68;
        const double cardGapX = 20;
        const double cardGapY = 14;
        const double padX = 24;
        const double headerH = 56;
        const double padBottom = 24;
        const double groupGap = 64;

        var groupBoxes = new List<(string Name, GraphNode[] Items, int Cols, int Rows, double Width, double Height, int EdgeCount)>();
        foreach (var g in grouped)
        {
            var items = g.ToArray();
            int cols = items.Length <= 2 ? items.Length : Math.Clamp((int)Math.Ceiling(Math.Sqrt(items.Length * 0.38)), 2, 24);
            int rows = (int)Math.Ceiling(items.Length / (double)cols);
            double w = Math.Max(268, padX * 2 + cols * cardW + Math.Max(0, cols - 1) * cardGapX);
            double h = Math.Max(148, headerH + rows * cardH + Math.Max(0, rows - 1) * cardGapY + padBottom);
            int eCount = items.Sum(i => inDeg.GetValueOrDefault(i.Id) + outDeg.GetValueOrDefault(i.Id));
            groupBoxes.Add((g.Key, items, cols, rows, w, h, eCount));
        }
        _maxGroupCount = Math.Max(1, groupBoxes.Count > 0 ? groupBoxes.Max(b => b.Items.Length) : 1);
        _maxNodeDegree = Math.Max(1, source.Length > 0 ? source.Max(n => inDeg.GetValueOrDefault(n.Id) + outDeg.GetValueOrDefault(n.Id)) : 1);

        double totalArea = groupBoxes.Sum(b => (b.Width + groupGap) * (b.Height + groupGap));
        double targetRowWidth = Math.Max(1600, Math.Sqrt(totalArea * 1.5));

        double curX = 0, curY = 0, rowHeight = 0;
        double maxW = 1, maxH = 1;

        foreach (var box in groupBoxes)
        {
            if (curX > 0 && curX + box.Width > targetRowWidth)
            {
                curX = 0;
                curY += rowHeight + groupGap;
                rowHeight = 0;
            }

            var gRect = new Rect(curX, curY, box.Width, box.Height);
            var groupObj = new Group(box.Name, gRect, box.Items.Length, box.EdgeCount);
            _groups.Add(groupObj);
            _groupByName[box.Name] = groupObj;
            var groupNodeList = new List<PlacedNode>(box.Items.Length);
            _nodesByGroup[box.Name] = groupNodeList;

            for (int i = 0; i < box.Items.Length; i++)
            {
                int col = i % box.Cols;
                int row = i / box.Cols;
                double nx = curX + padX + col * (cardW + cardGapX);
                double ny = curY + headerH + row * (cardH + cardGapY);
                var node = box.Items[i];
                var placed = new PlacedNode(
                    node,
                    new Rect(nx, ny, cardW, cardH),
                    box.Name,
                    DetectLanguage(node.Path),
                    inDeg.GetValueOrDefault(node.Id),
                    outDeg.GetValueOrDefault(node.Id));
                _nodes.Add(placed);
                groupNodeList.Add(placed);
                _byId[node.Id] = placed;
            }

            rowHeight = Math.Max(rowHeight, box.Height);
            curX += box.Width + groupGap;
            maxW = Math.Max(maxW, gRect.Right);
            maxH = Math.Max(maxH, gRect.Bottom);
        }

        foreach (var edge in _edges)
        {
            if (!_byId.TryGetValue(edge.Source, out var from) || !_byId.TryGetValue(edge.Target, out var to)) continue;
            if (from.Group == to.Group) continue;
            var key = (from.Group, to.Group);
            _groupEdgeWeights[key] = _groupEdgeWeights.GetValueOrDefault(key) + 1;
        }

        _worldWidth = Math.Max(1, maxW);
        _worldHeight = Math.Max(1, maxH);
        _fit = true;
        RecomputeVisibility();
        InvalidateVisual();
    }

    internal static string DetectLanguage(string path)
    {
        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return "C#";
        if (path.EndsWith(".gd", StringComparison.OrdinalIgnoreCase)) return "GDScript";
        if (path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase)) return "Godot";
        return "Other";
    }

    static string GroupName(string path)
    {
        var parts = path.Split('/');
        return parts.Length > 2 && parts[0].Equals("opencw", StringComparison.OrdinalIgnoreCase)
            ? parts[0] + "/" + parts[1]
            : parts.Length > 1 ? parts[0] : "Root files";
    }

    void RecomputeVisibility()
    {
        _visibleNodes.Clear();
        _neighborhood.Clear();
        DisplayedConnections = 0;

        if (_graph is null) return;

        var langAllowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in _nodes)
        {
            if (!_hiddenLanguages.Contains(n.Language))
                langAllowed.Add(n.Node.Id);
        }

        var activeEdges = new List<CanvasEdge>();
        var connectedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in _edges)
        {
            if (_hiddenEdgeKinds.Contains(e.Kind)) continue;
            if (!langAllowed.Contains(e.Source) || !langAllowed.Contains(e.Target)) continue;
            activeEdges.Add(e);
            connectedIds.Add(e.Source);
            connectedIds.Add(e.Target);
        }

        if (_selected is not null && _byId.ContainsKey(_selected))
        {
            _neighborhood.Add(_selected);
            int hops = _isolationHops > 0 ? _isolationHops : 1;
            var frontier = new HashSet<string>(StringComparer.Ordinal) { _selected };
            for (int h = 0; h < hops; h++)
            {
                var next = new HashSet<string>(StringComparer.Ordinal);
                foreach (var e in activeEdges)
                {
                    if (frontier.Contains(e.Source) && _neighborhood.Add(e.Target)) next.Add(e.Target);
                    if (frontier.Contains(e.Target) && _neighborhood.Add(e.Source)) next.Add(e.Source);
                }
                frontier = next;
                if (frontier.Count == 0) break;
            }
        }

        foreach (var n in _nodes)
        {
            if (!langAllowed.Contains(n.Node.Id)) continue;
            if (_connectedOnly && !connectedIds.Contains(n.Node.Id)) continue;
            if (_isolationHops > 0 && _selected is not null && !_neighborhood.Contains(n.Node.Id)) continue;
            _visibleNodes.Add(n.Node.Id);
        }

        foreach (var e in activeEdges)
        {
            if (_visibleNodes.Contains(e.Source) && _visibleNodes.Contains(e.Target))
                DisplayedConnections++;
        }
    }

    public void Fit()
    {
        _fit = true;
        InvalidateVisual();
    }

    public void Zoom(double factor) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), factor);

    void ZoomAt(Point center, double factor)
    {
        double next = Math.Clamp(_scale * factor, 0.02, 12);
        double ratio = next / _scale;
        _offset = new Point(center.X - (center.X - _offset.X) * ratio, center.Y - (center.Y - _offset.Y) * ratio);
        _scale = next;
        InvalidateVisual();
    }

    public void FocusNode(string id)
    {
        if (!_byId.TryGetValue(id, out var node)) return;
        _selected = id;
        _scale = Math.Clamp(Math.Max(0.9, 190 / Math.Max(node.Rect.Width, 1)), 0.02, 12);
        _offset = new Point(Bounds.Width / 2 - node.Rect.Center.X * _scale, Bounds.Height / 2 - node.Rect.Center.Y * _scale);
        RecomputeVisibility();
        NodeSelected?.Invoke(node.Node);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void FocusGroup(string groupName)
    {
        var group = _groups.FirstOrDefault(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));
        if (group is not null) FocusGroup(group);
    }

    void FocusGroup(Group group)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        _scale = Math.Clamp(Math.Min((Bounds.Width - 120) / group.Rect.Width, (Bounds.Height - 140) / group.Rect.Height), 0.02, 12);
        _offset = new Point(Bounds.Width / 2 - group.Rect.Center.X * _scale, Bounds.Height / 2 - group.Rect.Center.Y * _scale);
        InvalidateVisual();
    }

    Point Screen(Point p) => new(p.X * _scale + _offset.X, p.Y * _scale + _offset.Y);
    Rect Screen(Rect r) => new(r.X * _scale + _offset.X, r.Y * _scale + _offset.Y, r.Width * _scale, r.Height * _scale);
    bool Visible(Rect r) => r.Right >= -40 && r.Bottom >= -40 && r.Left <= Bounds.Width + 40 && r.Top <= Bounds.Height + 40;

    Rect GetMinimapRect()
    {
        const double maxW = 176, maxH = 108;
        double aspect = _worldWidth / Math.Max(1, _worldHeight);
        double w = aspect >= maxW / maxH ? maxW : maxH * aspect;
        double h = aspect >= maxW / maxH ? maxW / aspect : maxH;
        w = Math.Max(92, w);
        h = Math.Max(58, h);
        return new Rect(16, Math.Max(16, Bounds.Height - h - 16), w, h);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(BackgroundBrush, new Rect(Bounds.Size));

        double step = 28 * Math.Clamp(_scale, 0.55, 1.5);
        double ox = ((_offset.X % step) + step) % step;
        double oy = ((_offset.Y % step) + step) % step;
        for (double x = ox; x < Bounds.Width; x += step)
            context.DrawLine(GridLinePen, new Point(x, 0), new Point(x, Bounds.Height));
        for (double y = oy; y < Bounds.Height; y += step)
            context.DrawLine(GridLinePen, new Point(0, y), new Point(Bounds.Width, y));

        if (_graph is null) return;

        if (_fit && Bounds.Width > 0 && Bounds.Height > 0)
        {
            double availW = Math.Max(200, Bounds.Width - 100);
            double availH = Math.Max(200, Bounds.Height - 170);
            _scale = Math.Clamp(Math.Min(availW / _worldWidth, availH / _worldHeight), 0.02, 1.4);
            _offset = new Point((Bounds.Width - _worldWidth * _scale) / 2, 64 + (availH - _worldHeight * _scale) / 2);
            _fit = false;
        }

        bool hasFocus = _selected is not null && _byId.ContainsKey(_selected);
        bool hasOverlay = _overlayNodes is not null && _overlayNodes.Count > 0;

        if (_scale < 0.24)
        {
            foreach (var (pair, weight) in _groupEdgeWeights)
            {
                if (!_groupByName.TryGetValue(pair.Item1, out var gA) || !_groupByName.TryGetValue(pair.Item2, out var gB)) continue;
                var rA = Screen(gA.Rect);
                var rB = Screen(gB.Rect);
                if (!Visible(rA) && !Visible(rB)) continue;

                bool isHov = _hoveredGroup is not null && (pair.Item1 == _hoveredGroup || pair.Item2 == _hoveredGroup);
                int tier = Math.Clamp((int)Math.Log2(weight + 1), 0, MacroLinkPens.Length - 1);
                var pen = isHov ? MacroLinkHoverPen : MacroLinkPens[tier];
                DrawPortWire(context, pen, rA, rB, isHov);
            }

            foreach (var group in _groups)
            {
                Rect rect = Screen(group.Rect);
                if (!Visible(rect) || rect.Width < 4 || rect.Height < 4) continue;
                bool isHovered = group.Name == _hoveredGroup;
                bool hasOverlayNode = hasOverlay && _nodesByGroup.TryGetValue(group.Name, out var gNodes) && gNodes.Any(n => _overlayNodes!.Contains(n.Node.Id));
                double radius = Math.Clamp(rect.Height * 0.1, 6, 10);
                var accent = hasOverlayNode && _overlayBrush is not null ? _overlayBrush : CyanBrush;
                var border = hasOverlayNode && _overlayPen is not null ? _overlayPen : isHovered ? GroupHoverBorder : NodeBorder;

                if (rect.Width > 32 && rect.Height > 22)
                    context.DrawRectangle(CardShadowBrush, null, new Rect(rect.X + 3, rect.Y + 5, rect.Width, rect.Height), radius, radius);
                context.DrawRectangle(isHovered ? GroupHoverFill : NodeFill, border, rect, radius, radius);

                if (rect.Width > 36 && rect.Height > 22)
                {
                    double headH = Math.Clamp(rect.Height * 0.34, 16, 28);
                    context.DrawRectangle(HeadCsFill, null, new Rect(rect.X + 1, rect.Y + 1, Math.Max(2, rect.Width - 2), headH), radius - 1, radius - 1);
                    context.DrawLine(DividerPen, new Point(rect.X + 1, rect.Y + headH), new Point(rect.Right - 1, rect.Y + headH));

                    double titleSize = Math.Clamp(rect.Width / 15, 9.5, 13.5);
                    double pad = 9;
                    string countBadge = group.Count.ToString(CultureInfo.InvariantCulture);
                    double badgeW = rect.Width > 110 ? Math.Max(28, countBadge.Length * 6.5 + 12) : 0;
                    int maxChars = Math.Max(3, (int)((rect.Width - pad * 2 - badgeW - 6) / (titleSize * 0.56)));
                    string label = group.Name.Length > maxChars ? group.Name[..Math.Max(2, maxChars - 1)] + "…" : group.Name;
                    DrawText(context, label, new Point(rect.X + pad, rect.Y + (headH - titleSize * 1.2) / 2), TextBrush, titleSize, FontWeight.SemiBold);

                    if (badgeW > 0)
                    {
                        var bRect = new Rect(rect.Right - badgeW - 7, rect.Y + (headH - 16) / 2, badgeW, 16);
                        context.DrawRectangle(BadgeBgBrush, null, bRect, 8, 8);
                        DrawText(context, countBadge, new Point(bRect.X + 6, bRect.Y + 2), TealBrush, 9.5, FontWeight.SemiBold);
                    }

                    if (rect.Height > headH + 22)
                    {
                        double bodyY = rect.Y + headH + 6;
                        string stats = $"{group.Count:N0} {(_symbolsMode ? "symbols" : "files")}";
                        if (rect.Width > 120 && group.EdgeCount > 0) stats += $"  ·  {group.EdgeCount:N0} links";
                        DrawText(context, stats, new Point(rect.X + pad, bodyY), MutedBrush, 10);

                        if (rect.Height > headH + 34 && rect.Width > 60)
                        {
                            double barW = rect.Width - pad * 2;
                            double barY = Math.Min(rect.Bottom - 12, bodyY + 18);
                            var track = new Rect(rect.X + pad, barY, barW, 5);
                            context.DrawRectangle(BarTrackBrush, null, track, 2.5, 2.5);
                            double pct = Math.Clamp(group.Count / (double)_maxGroupCount, 0.08, 1.0);
                            context.DrawRectangle(accent, null, new Rect(track.X, track.Y, barW * pct, 5), 2.5, 2.5);
                        }
                    }

                    if (rect.Width > 44 && rect.Height > 28)
                    {
                        double portR = 3.8;
                        double cy = rect.Y + rect.Height / 2;
                        context.DrawEllipse(PortFillBrush, PortPenCs, new Point(rect.Left, cy), portR, portR);
                        context.DrawEllipse(PortFillBrush, PortPenCs, new Point(rect.Right, cy), portR, portR);
                    }
                }
            }
        }
        else
        {
            foreach (var group in _groups)
            {
                Rect rect = Screen(group.Rect);
                if (!Visible(rect) || rect.Width < 4 || rect.Height < 4) continue;
                context.DrawRectangle(GroupFill, GroupBorder, rect, 10, 10);
                if (rect.Width > 50 && rect.Height > 28)
                {
                    double headerHeight = Math.Min(36 * Math.Clamp(_scale, 0.55, 1.05), rect.Height * 0.45);
                    context.DrawRectangle(GroupHeaderFill, null, new Rect(rect.X + 1, rect.Y + 1, rect.Width - 2, headerHeight), 9, 9);
                    context.DrawLine(DividerPen, new Point(rect.X + 1, rect.Y + headerHeight), new Point(rect.Right - 1, rect.Y + headerHeight));
                }
            }

            int drawnBg = 0;
            bool fastMode = _dragging || _edges.Count > 1500;
            var highlighted = new List<(CanvasEdge Edge, Rect A, Rect B)>();
            foreach (var edge in _edges)
            {
                if (_hiddenEdgeKinds.Contains(edge.Kind)) continue;
                if (!_visibleNodes.Contains(edge.Source) || !_visibleNodes.Contains(edge.Target)) continue;
                var from = _byId[edge.Source];
                var to = _byId[edge.Target];
                var rA = Screen(from.Rect);
                var rB = Screen(to.Rect);
                if (Math.Max(rA.Right, rB.Right) < -40 || Math.Max(rA.Bottom, rB.Bottom) < -40 || Math.Min(rA.Left, rB.Left) > Bounds.Width + 40 || Math.Min(rA.Top, rB.Top) > Bounds.Height + 40)
                    continue;

                bool isOverlayEdge = hasOverlay && _overlayEdges is not null && (_overlayEdges.Contains((edge.Source, edge.Target)) || _overlayEdges.Contains((edge.Target, edge.Source)));
                bool isSelectedEdge = isOverlayEdge || edge.Source == _selected || edge.Target == _selected || edge.Source == _hoveredNode || edge.Target == _hoveredNode;
                if (isSelectedEdge)
                {
                    highlighted.Add((edge, rA, rB));
                    continue;
                }

                if (_dragging && drawnBg > 1200) continue;
                drawnBg++;
                var pen = (hasFocus || hasOverlay) ? LinkDim : GetEdgePen(edge.Kind, false, false);
                if (fastMode) context.DrawLine(pen, rA.Center, rB.Center);
                else DrawPortWire(context, pen, rA, rB, false);
            }

            foreach (var (edge, rA, rB) in highlighted)
            {
                bool isOverlayEdge = hasOverlay && _overlayEdges is not null && (_overlayEdges.Contains((edge.Source, edge.Target)) || _overlayEdges.Contains((edge.Target, edge.Source)));
                bool isInbound = edge.Target == _selected || edge.Target == _hoveredNode;
                var pen = isOverlayEdge && _overlayPen is not null ? _overlayPen : GetEdgePen(edge.Kind, true, isInbound);
                DrawPortWire(context, pen, rA, rB, true);
            }

            foreach (var node in _nodes)
            {
                if (!_visibleNodes.Contains(node.Node.Id)) continue;
                Rect rect = Screen(node.Rect);
                if (!Visible(rect) || rect.Width < 2 || rect.Height < 2) continue;

                bool isSel = node.Node.Id == _selected;
                bool isHov = node.Node.Id == _hoveredNode;
                bool isOverlay = hasOverlay && _overlayNodes!.Contains(node.Node.Id);
                bool isNeighbor = hasFocus && _neighborhood.Contains(node.Node.Id);
                bool isDimmed = (hasFocus && !isSel && !isNeighbor && !isHov && !isOverlay) || (hasOverlay && !hasFocus && !isOverlay && !isHov);

                IBrush fill = isSel ? NodeSelectedFill : isHov ? NodeHoverFill : isDimmed ? NodeDimFill : (isNeighbor || isOverlay) ? NodeNeighborFill : NodeFill;
                Pen border = isSel ? NodeSelectedBorder : isOverlay && _overlayPen is not null ? _overlayPen : isHov ? NodeHoverBorder : isNeighbor ? NodeNeighborBorder : NodeBorder;
                double radius = Math.Clamp(rect.Height * 0.14, 3, 9);

                if (rect.Width > 36 && rect.Height > 22 && !isDimmed)
                    context.DrawRectangle(CardShadowBrush, null, new Rect(rect.X + 2, rect.Y + 4, rect.Width, rect.Height), radius, radius);
                if (isSel)
                    context.DrawRectangle(null, NodeSelectedGlow, rect, radius, radius);

                context.DrawRectangle(fill, border, rect, radius, radius);

                var langBrush = isDimmed ? TextDimBrush : LanguageBrush(node.Language);
                var headFill = isDimmed ? NodeDimFill : LanguageHeaderBrush(node.Language);

                if (rect.Width > 54 && rect.Height > 26)
                {
                    double headH = Math.Clamp(rect.Height * 0.40, 16, 26);
                    context.DrawRectangle(headFill, null, new Rect(rect.X + 1, rect.Y + 1, Math.Max(1, rect.Width - 2), headH), Math.Max(2, radius - 1), Math.Max(2, radius - 1));
                    context.DrawLine(DividerPen, new Point(rect.X + 1, rect.Y + headH), new Point(rect.Right - 1, rect.Y + headH));

                    double fontSize = Math.Clamp(headH * 0.46, 8.5, 11.8);
                    double pad = 8;
                    int deg = node.InDegree + node.OutDegree;
                    string badgeText = deg > 0 ? (deg > 99 ? "99+" : deg.ToString(CultureInfo.InvariantCulture)) : ShortLang(node.Language);
                    bool showBadge = rect.Width > 105;
                    double badgeW = showBadge ? Math.Max(24, badgeText.Length * 6.2 + 10) : 0;
                    double availableW = rect.Width - pad * 2 - (showBadge ? badgeW + 6 : 0);

                    int maxChars = Math.Max(1, (int)(availableW / (fontSize * 0.58)));
                    string name = node.Node.Name.Length > maxChars
                        ? node.Node.Name[..Math.Max(1, maxChars - 1)] + "…"
                        : node.Node.Name;

                    double textY = rect.Y + (headH - fontSize * 1.22) / 2;
                    DrawText(context, name, new Point(rect.X + pad, textY), isDimmed ? TextDimBrush : TextBrush, fontSize, FontWeight.SemiBold);

                    if (showBadge)
                    {
                        var bRect = new Rect(rect.Right - badgeW - 6, rect.Y + (headH - 15) / 2, badgeW, 15);
                        context.DrawRectangle(deg > 0 ? BadgeBgBrush : BadgeNeutralBg, null, bRect, 7.5, 7.5);
                        DrawText(context, badgeText, new Point(bRect.X + 5, bRect.Y + 1.5), isDimmed ? TextDimBrush : (deg > 0 ? TealBrush : MutedBrush), 9.0, FontWeight.SemiBold);
                    }

                    if (rect.Height > headH + 18)
                    {
                        double bodyY = rect.Y + headH + 4;
                        double subSize = Math.Clamp(rect.Height * 0.145, 8.5, 10.5);
                        string metrics = deg > 0 ? $"← {node.InDegree}   → {node.OutDegree}" : node.Language;
                        DrawText(context, metrics, new Point(rect.X + pad, bodyY), isDimmed ? TextDimBrush : MutedBrush, subSize);

                        if (rect.Height > headH + 28 && rect.Width > 72)
                        {
                            double barY = Math.Min(rect.Bottom - 9, bodyY + subSize + 5);
                            double barW = rect.Width - pad * 2;
                            var track = new Rect(rect.X + pad, barY, barW, 4.5);
                            context.DrawRectangle(BarTrackBrush, null, track, 2.2, 2.2);
                            double pct = deg > 0 ? Math.Clamp(Math.Log2(deg + 1) / Math.Log2(_maxNodeDegree + 1), 0.12, 1.0) : 0.08;
                            context.DrawRectangle(langBrush, null, new Rect(track.X, track.Y, barW * pct, 4.5), 2.2, 2.2);
                        }
                    }

                    if (rect.Width > 80 && rect.Height > 32 && !isDimmed)
                    {
                        double portR = Math.Clamp(rect.Height * 0.055, 2.6, 4.0);
                        double cy = rect.Y + rect.Height / 2;
                        var portPen = LanguagePortPen(node.Language);
                        context.DrawEllipse(PortFillBrush, portPen, new Point(rect.Left, cy), portR, portR);
                        context.DrawEllipse(PortFillBrush, portPen, new Point(rect.Right, cy), portR, portR);
                    }
                }
                else if (rect.Width > 10 && rect.Height > 6)
                {
                    context.DrawRectangle(langBrush, null, new Rect(rect.X + 1, rect.Y + 1, Math.Max(2, rect.Width - 2), Math.Min(3, rect.Height * 0.25)), 1, 1);
                }
            }

            foreach (var group in _groups)
            {
                Rect rect = Screen(group.Rect);
                if (!Visible(rect) || rect.Width <= 50 || rect.Height <= 24) continue;
                double headerHeight = Math.Min(36 * Math.Clamp(_scale, 0.55, 1.05), rect.Height * 0.45);
                double titleSize = Math.Clamp(rect.Width / 24, 10, 13.5);
                double pad = 12;
                double dotR = 4;
                double cy = rect.Y + headerHeight / 2;
                context.DrawEllipse(CyanBrush, null, new Point(rect.X + pad + dotR, cy), dotR, dotR);
                int maxChars = Math.Max(2, (int)((rect.Width - pad * 2 - 140) / (titleSize * 0.6)));
                string label = group.Name.Length > maxChars ? group.Name[..Math.Max(1, maxChars - 1)] + "…" : group.Name;
                DrawText(context, label, new Point(rect.X + pad + 14, cy - titleSize * 0.65), TextBrush, titleSize, FontWeight.SemiBold);

                if (rect.Width > 220)
                {
                    string meta = $"{group.Count:N0} {(_symbolsMode ? "symbols" : "files")} · {group.EdgeCount:N0} links";
                    DrawText(context, meta, new Point(rect.Right - Math.Min(rect.Width * 0.42, meta.Length * 6.0 + 14), cy - 5.5), MutedBrush, 10);
                }
            }
        }

        if (_showMinimap && Bounds.Width > 420 && Bounds.Height > 320 && _groups.Count > 0)
            DrawMinimap(context);

        if (_pointerInside && !_dragging && _hoveredNode is not null && _byId.TryGetValue(_hoveredNode, out var hov))
            DrawTooltip(context, hov);
        else if (_pointerInside && !_dragging && _scale < 0.24 && _hoveredGroup is not null && _groupByName.TryGetValue(_hoveredGroup, out var g))
            DrawGroupTooltip(context, g);
    }

    void DrawMinimap(DrawingContext context)
    {
        var mm = GetMinimapRect();
        context.DrawRectangle(MinimapBg, TooltipBorder, mm, 6, 6);

        double pad = 6;
        double sx = (mm.Width - pad * 2) / Math.Max(1, _worldWidth);
        double sy = (mm.Height - pad * 2) / Math.Max(1, _worldHeight);
        double s = Math.Min(sx, sy);
        double ox = mm.X + (mm.Width - _worldWidth * s) / 2;
        double oy = mm.Y + (mm.Height - _worldHeight * s) / 2;

        foreach (var g in _groups)
        {
            var r = new Rect(ox + g.Rect.X * s, oy + g.Rect.Y * s, Math.Max(2, g.Rect.Width * s), Math.Max(2, g.Rect.Height * s));
            context.DrawRectangle(GroupHeaderFill, GroupBorder, r, 1.5, 1.5);
        }

        if (_selected is not null && _byId.TryGetValue(_selected, out var sel))
        {
            var pt = new Point(ox + sel.Rect.Center.X * s, oy + sel.Rect.Center.Y * s);
            context.DrawEllipse(TealBrush, null, pt, 3, 3);
        }

        double vx = -_offset.X / _scale;
        double vy = -_offset.Y / _scale;
        double vw = Bounds.Width / _scale;
        double vh = Bounds.Height / _scale;
        var vp = new Rect(ox + vx * s, oy + vy * s, vw * s, vh * s).Intersect(mm);
        if (vp.Width > 2 && vp.Height > 2)
            context.DrawRectangle(MinimapViewportFill, MinimapViewportPen, vp, 1.5, 1.5);
    }

    void DrawTooltip(DrawingContext context, PlacedNode node)
    {
        string title = node.Node.Name;
        string sub = $"{node.Language} · {node.Node.Kind.ToUpperInvariant()} · ← {node.InDegree}  → {node.OutDegree}";
        string path = node.Node.Path;
        if (path.Length > 48) path = "…" + path[^47..];

        double w = Math.Clamp(Math.Max(title.Length * 7.8, Math.Max(sub.Length * 6.4, path.Length * 6.0)) + 24, 180, 340);
        double h = 62;
        double x = Math.Min(_pointerPos.X + 16, Bounds.Width - w - 12);
        double y = Math.Min(_pointerPos.Y + 16, Bounds.Height - h - 12);
        var box = new Rect(Math.Max(12, x), Math.Max(12, y), w, h);

        context.DrawRectangle(TooltipBg, TooltipBorder, box, 6, 6);
        DrawText(context, title, new Point(box.X + 12, box.Y + 8), TextBrush, 12, FontWeight.SemiBold);
        DrawText(context, sub, new Point(box.X + 12, box.Y + 26), TealBrush, 10.5);
        DrawText(context, path, new Point(box.X + 12, box.Y + 42), MutedBrush, 10);
    }

    void DrawGroupTooltip(DrawingContext context, Group group)
    {
        string title = group.Name;
        string sub = $"{group.Count:N0} {(_symbolsMode ? "symbols" : "files")} · {group.EdgeCount:N0} links · Click to inspect";
        double w = Math.Clamp(Math.Max(title.Length * 7.8, sub.Length * 6.2) + 24, 190, 320);
        double h = 46;
        double x = Math.Min(_pointerPos.X + 16, Bounds.Width - w - 12);
        double y = Math.Min(_pointerPos.Y + 16, Bounds.Height - h - 12);
        var box = new Rect(Math.Max(12, x), Math.Max(12, y), w, h);

        context.DrawRectangle(TooltipBg, TooltipBorder, box, 6, 6);
        DrawText(context, title, new Point(box.X + 12, box.Y + 7), TextBrush, 12, FontWeight.SemiBold);
        DrawText(context, sub, new Point(box.X + 12, box.Y + 25), TealBrush, 10.5);
    }

    void DrawText(DrawingContext context, string value, Point point, IBrush color, double size, FontWeight weight = FontWeight.Normal)
    {
        int sizeBucket = Math.Clamp((int)Math.Round(size * 2), 16, 36);
        bool bold = weight >= FontWeight.SemiBold;
        int colorKey = ReferenceEquals(color, TextBrush) ? 1 : ReferenceEquals(color, MutedBrush) ? 2 : ReferenceEquals(color, TextDimBrush) ? 3 : ReferenceEquals(color, TealBrush) ? 4 : ReferenceEquals(color, CyanBrush) ? 5 : 0;
        if (colorKey != 0)
        {
            var key = (value, sizeBucket, bold, colorKey);
            if (!_textCache.TryGetValue(key, out var cached))
            {
                if (_textCache.Count > 5000) _textCache.Clear();
                cached = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? TypefaceSemiBold : TypefaceRegular, sizeBucket / 2.0, color);
                _textCache[key] = cached;
            }
            context.DrawText(cached, point);
            return;
        }
        var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold ? TypefaceSemiBold : TypefaceRegular, size, color);
        context.DrawText(text, point);
    }

    void PanFromMinimap(Point point)
    {
        var mm = GetMinimapRect();
        double pad = 6;
        double sx = (mm.Width - pad * 2) / Math.Max(1, _worldWidth);
        double sy = (mm.Height - pad * 2) / Math.Max(1, _worldHeight);
        double s = Math.Min(sx, sy);
        double ox = mm.X + (mm.Width - _worldWidth * s) / 2;
        double oy = mm.Y + (mm.Height - _worldHeight * s) / 2;
        double wx = (point.X - ox) / s;
        double wy = (point.Y - oy) / s;
        _offset = new Point(Bounds.Width / 2 - wx * _scale, Bounds.Height / 2 - wy * _scale);
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(this);
        if (_showMinimap && Bounds.Width > 420 && Bounds.Height > 320 && _groups.Count > 0 && GetMinimapRect().Contains(pos))
        {
            _draggingMinimap = true;
            PanFromMinimap(pos);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        _previous = _pressed = pos;
        _dragging = true;
        _moved = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var current = e.GetPosition(this);
        _pointerPos = current;
        _pointerInside = true;

        if (_draggingMinimap)
        {
            PanFromMinimap(current);
            e.Handled = true;
            return;
        }

        if (_dragging)
        {
            var delta = current - _previous;
            if (Math.Abs(current.X - _pressed.X) + Math.Abs(current.Y - _pressed.Y) > 3) _moved = true;
            _offset = new Point(_offset.X + delta.X, _offset.Y + delta.Y);
            _previous = current;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        string? nextNode = null;
        string? nextGroup = null;
        var gHit = _groups.LastOrDefault(g => Screen(g.Rect).Contains(current));
        nextGroup = gHit?.Name;
        if (_scale >= 0.24 && nextGroup is not null && _nodesByGroup.TryGetValue(nextGroup, out var groupNodes))
        {
            var hit = groupNodes.LastOrDefault(n => _visibleNodes.Contains(n.Node.Id) && Screen(n.Rect).Contains(current));
            nextNode = hit?.Node.Id;
        }
        if (nextNode != _hoveredNode || nextGroup != _hoveredGroup)
        {
            _hoveredNode = nextNode;
            _hoveredGroup = nextGroup;
            Cursor = new Cursor(nextNode is not null || nextGroup is not null ? StandardCursorType.Hand : StandardCursorType.Arrow);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointerInside = false;
        if (_hoveredNode is not null || _hoveredGroup is not null)
        {
            _hoveredNode = null;
            _hoveredGroup = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingMinimap)
        {
            _draggingMinimap = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            return;
        }
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        if (!_moved)
        {
            Point point = e.GetPosition(this);
            if (_scale >= 0.24)
            {
                var node = _nodes.LastOrDefault(n => _visibleNodes.Contains(n.Node.Id) && Screen(n.Rect).Contains(point));
                if (node is not null)
                {
                    _selected = node.Node.Id;
                    RecomputeVisibility();
                    NodeSelected?.Invoke(node.Node);
                    InvalidateVisual();
                    ViewChanged?.Invoke();
                    e.Handled = true;
                    return;
                }
            }
            var group = _groups.LastOrDefault(g => Screen(g.Rect).Contains(point));
            if (group is not null) FocusGroup(group);
        }
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomAt(e.GetPosition(this), e.Delta.Y > 0 ? 1.2 : 1 / 1.2);
        e.Handled = true;
    }

    internal string ExportMermaid()
    {
        var sb = new StringBuilder();
        sb.AppendLine("flowchart LR");
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        int idx = 0;
        var visibleList = _nodes.Where(n => _visibleNodes.Contains(n.Node.Id)).Take(150).ToArray();
        foreach (var n in visibleList)
        {
            string alias = "n" + (++idx);
            idMap[n.Node.Id] = alias;
            string label = n.Node.Name.Replace("\"", "'");
            sb.AppendLine($"  {alias}[\"{label}\"]");
        }
        foreach (var e in _edges)
        {
            if (_hiddenEdgeKinds.Contains(e.Kind)) continue;
            if (!idMap.TryGetValue(e.Source, out var s) || !idMap.TryGetValue(e.Target, out var t)) continue;
            string arrow = e.Kind.Contains("possible", StringComparison.Ordinal) ? "-.->" : "-->";
            sb.AppendLine($"  {s} {arrow}|{e.Kind}| {t}");
        }
        return sb.ToString();
    }

    internal void ExportPng(string filePath)
    {
        var size = new PixelSize(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        rtb.Render(this);
        rtb.Save(filePath);
    }

    internal string ExportJson()
    {
        var visibleNodes = _nodes.Where(n => _visibleNodes.Contains(n.Node.Id)).Select(n => n.Node).ToArray();
        var visibleEdges = _edges.Where(e => !_hiddenEdgeKinds.Contains(e.Kind) && _visibleNodes.Contains(e.Source) && _visibleNodes.Contains(e.Target)).ToArray();
        return JsonSerializer.Serialize(new { nodes = visibleNodes, edges = visibleEdges }, new JsonSerializerOptions { WriteIndented = true });
    }
}
