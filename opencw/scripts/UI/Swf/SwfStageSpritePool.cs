using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Ui.Swf;

namespace OpenCommonwealth.UI.Swf;

internal sealed class SwfStageSpritePool
{
    private readonly record struct PoolKey(string Parent, string Template, bool HasLabel);

    private readonly record struct BoundChild(Node2D Node, string Path, Transform2D BaseTransform, bool BaseVisible);

    private sealed class PooledSlot
    {
        public required Node2D Node { get; init; }
        public Label? DynamicLabel { get; set; }
        public SwfSpriteText? LastLabel { get; set; }
        public Vector3? LastShadow { get; set; }
        public List<BoundChild>? BoundChildren { get; init; }
    }

    private readonly SwfStageView _view;
    private readonly Dictionary<PoolKey, List<PooledSlot>> _pools = new();
    private readonly Dictionary<PoolKey, int> _used = new();
    private readonly List<Node> _complexClones = new();
    private readonly List<SwfSprite> _lastComplex = new();
    private readonly List<SwfSprite> _nextComplex = new();
    private readonly HashSet<string> _missingSets = new();
    private ulong _lastComplexBindHash;

    public SwfStageSpritePool(SwfStageView view)
    {
        _view = view;
    }

    public void Clear()
    {
        foreach (var (_, list) in _pools)
            FreeNodes(list);
        _pools.Clear();
        _used.Clear();
        FreeComplex();
        _lastComplex.Clear();
        _nextComplex.Clear();
        _lastComplexBindHash = 0;
    }

    public void Apply(SwfBindings b)
    {
        ResetUsage();
        _nextComplex.Clear();
        for (int i = 0; i < b.Sprites.Count; i++)
        {
            var sprite = b.Sprites[i];
            if (!_view.StageNodes.TryGetValue(sprite.Parent, out var parent) || !_view.ShownInCanvas(parent))
                continue;
            if (sprite.Bar is not null || sprite.Overrides is not null)
            {
                _nextComplex.Add(sprite);
                continue;
            }
            ApplySimpleSprite(sprite, parent, b);
        }
        HideUnusedSlots();
        ApplyComplexSprites(b);
    }

    private void ResetUsage()
    {
        foreach (var key in _pools.Keys)
            _used[key] = 0;
    }

    private void ApplySimpleSprite(SwfSprite sprite, Node2D parent, SwfBindings b)
    {
        var key = new PoolKey(sprite.Parent, sprite.Template, sprite.Label is not null);
        if (!_pools.TryGetValue(key, out var list))
        {
            list = new List<PooledSlot>();
            _pools[key] = list;
        }
        int index = _used.TryGetValue(key, out var used) ? used : 0;
        PooledSlot? slot = index < list.Count ? list[index] : CreateSlot(key, parent, list);
        if (slot is null)
            return;
        _used[key] = index + 1;
        UpdateSlotTransform(slot.Node, sprite);
        if (sprite.Label is { } text)
            UpdateSlotLabel(slot, parent, text);
        if (slot.BoundChildren is { Count: > 0 } children)
            ApplyBoundChildren(children, b);
    }

    private PooledSlot? CreateSlot(PoolKey key, Node2D parent, List<PooledSlot> list)
    {
        Node2D clone;
        if (key.Template.Length == 0)
            clone = new Node2D();
        else if (_view.StageTemplates.TryGetValue(key.Template, out var template) && template.Duplicate() is Node2D copy)
            clone = copy;
        else
            return null;
        List<BoundChild>? bound = null;
        if (key.Template.Length > 0)
        {
            bound = new List<BoundChild>();
            CollectTemplateChildren(clone, bound);
        }
        parent.AddChild(clone);
        var slot = new PooledSlot { Node = clone, BoundChildren = bound };
        list.Add(slot);
        return slot;
    }

    private static void UpdateSlotTransform(Node2D node, SwfSprite sprite)
    {
        node.Visible = true;
        node.Position = new Vector2((float)sprite.X, (float)sprite.Y);
        node.Scale = new Vector2((float)sprite.Scale, (float)sprite.Scale);
        node.Rotation = (float)sprite.Rotation;
        node.Modulate = new Color(1f, 1f, 1f, (float)Math.Clamp(sprite.Alpha, 0, 1));
    }

    private static void UpdateSlotLabel(PooledSlot slot, Node2D parent, SwfSpriteText text)
    {
        Vector3? shadow = parent.HasMeta(SwfSceneConverter.ShadowMeta) ? parent.GetMeta(SwfSceneConverter.ShadowMeta).AsVector3() : null;
        if (slot.DynamicLabel is null)
        {
            slot.DynamicLabel = SpriteLabel(text, shadow);
            slot.Node.AddChild(slot.DynamicLabel);
            slot.LastLabel = text;
            slot.LastShadow = shadow;
            return;
        }
        if (text.Equals(slot.LastLabel) && shadow == slot.LastShadow)
            return;
        UpdateSpriteLabel(slot.DynamicLabel, text, shadow);
        slot.LastLabel = text;
        slot.LastShadow = shadow;
    }

    private static void CollectTemplateChildren(Node parent, List<BoundChild> bound)
    {
        foreach (var child in parent.GetChildren())
        {
            if (child is Node2D node && node.HasMeta(SwfSceneConverter.PathMeta))
            {
                var path = node.GetMeta(SwfSceneConverter.PathMeta).AsString();
                if (node.GetNodeOrNull<Label>("Text") is { } label)
                    SwfStageView.StyleLabel(label);
                bound.Add(new BoundChild(node, path, node.Transform, node.Visible));
            }
            CollectTemplateChildren(child, bound);
        }
    }

    private static void ApplyBoundChildren(List<BoundChild> children, SwfBindings b)
    {
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            c.Node.Visible = c.BaseVisible && !b.Hide.Contains(c.Path);
            var t = c.BaseTransform;
            if (b.FillX.TryGetValue(c.Path, out var fill))
                t.X *= (float)Math.Clamp(fill, 0, 1);
            c.Node.Transform = t;
        }
    }

    private void HideUnusedSlots()
    {
        foreach (var (key, list) in _pools)
        {
            int used = _used.TryGetValue(key, out var count) ? count : 0;
            for (int i = used; i < list.Count; i++)
                if (GodotObject.IsInstanceValid(list[i].Node))
                    list[i].Node.Visible = false;
        }
    }

    private void ApplyComplexSprites(SwfBindings b)
    {
        ulong bindHash = b.BindSetFingerprint();
        if (ComplexMatches(bindHash))
            return;
        FreeComplex();
        _lastComplex.Clear();
        _lastComplexBindHash = bindHash;
        for (int i = 0; i < _nextComplex.Count; i++)
        {
            var sprite = _nextComplex[i];
            _lastComplex.Add(sprite);
            if (!_view.StageNodes.TryGetValue(sprite.Parent, out var parent))
                continue;
            Node2D? clone = CreateComplexClone(sprite, parent, b);
            if (clone is not null)
                _complexClones.Add(clone);
        }
    }

    private bool ComplexMatches(ulong bindHash)
    {
        if (bindHash != _lastComplexBindHash || _nextComplex.Count != _lastComplex.Count)
            return false;
        for (int i = 0; i < _nextComplex.Count; i++)
            if (!_nextComplex[i].Equals(_lastComplex[i]))
                return false;
        return true;
    }

    private Node2D? CreateComplexClone(SwfSprite sprite, Node2D parent, SwfBindings b)
    {
        Node2D clone;
        if (sprite.Template.Length == 0)
            clone = new Node2D();
        else if (_view.StageTemplates.TryGetValue(sprite.Template, out var template) && template.Duplicate() is Node2D copy)
            clone = copy;
        else
            return null;
        UpdateSlotTransform(clone, sprite);
        Vector3? shadow = parent.HasMeta(SwfSceneConverter.ShadowMeta) ? parent.GetMeta(SwfSceneConverter.ShadowMeta).AsVector3() : null;
        if (sprite.Label is { } text)
            clone.AddChild(SpriteLabel(text, shadow));
        if (sprite.Bar is { } bar)
            AddBar(clone, bar, shadow);
        SwfStageView.BindTemplateNodes(clone, b);
        if (sprite.Overrides is { } sets)
            ApplyCloneSets(clone, sprite.Template, sets);
        parent.AddChild(clone);
        return clone;
    }

    internal static Label SpriteLabel(SwfSpriteText text, Vector3? shadow = null)
    {
        var label = SwfSceneConverter.MakeLabel(text.Text, SwfTextScale.Px(text.FontSize), Colors.White);
        UpdateSpriteLabel(label, text, shadow);
        return label;
    }

    internal static void UpdateSpriteLabel(Label label, SwfSpriteText text, Vector3? shadow = null)
    {
        var font = SwfStageView.FontFor(text.FontClass, text.Bold);
        var size = Shrunk(text.Shrink ? font : null, text.Text, SwfTextScale.Px(text.FontSize), text.Width);
        label.Text = text.Text;
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", new Color(((text.Rgb >> 16) & 0xFF) / 255f, ((text.Rgb >> 8) & 0xFF) / 255f, (text.Rgb & 0xFF) / 255f));
        label.AutowrapMode = text.Wrap ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        label.Position = new Vector2((float)text.X, (float)text.Y);
        label.Size = new Vector2((float)text.Width, (float)text.Height);
        label.HorizontalAlignment = (HorizontalAlignment)(int)text.Align;
        if (font is not null)
            label.AddThemeFontOverride("font", font);
        if (shadow is { } sh)
        {
            label.AddThemeColorOverride("font_shadow_color", new Color(0f, 0f, 0f, (float)sh.Z));
            label.AddThemeConstantOverride("shadow_offset_x", (int)Math.Round(sh.X, MidpointRounding.AwayFromZero));
            label.AddThemeConstantOverride("shadow_offset_y", (int)Math.Round(sh.Y, MidpointRounding.AwayFromZero));
            label.AddThemeConstantOverride("shadow_outline_size", 1);
        }
    }

    private static void AddBar(Node2D clone, SwfSpriteBar bar, Vector3? shadow = null)
    {
        var size = new Vector2((float)bar.Width, (float)bar.Height);
        var rgb = new Color(((bar.Rgb >> 16) & 0xFF) / 255f, ((bar.Rgb >> 8) & 0xFF) / 255f, (bar.Rgb & 0xFF) / 255f);
        var fillSize = new Vector2(size.X * (float)Math.Clamp(bar.Fraction, 0, 1), size.Y);
        if (shadow is { } sh && bar.Rgb != 0 && bar.Track == 0 && fillSize.X > 0f && fillSize.Y > 0f)
            clone.AddChild(new ColorRect { Color = new Color(0f, 0f, 0f, (float)sh.Z), Position = new Vector2((float)bar.X + (float)sh.X, (float)bar.Y + (float)sh.Y), Size = fillSize, ZIndex = -1, MouseFilter = Control.MouseFilterEnum.Ignore });
        if (bar.Track > 0)
            clone.AddChild(new ColorRect { Color = new Color(rgb, (float)bar.Track), Position = new Vector2((float)bar.X, (float)bar.Y), Size = size, MouseFilter = Control.MouseFilterEnum.Ignore });
        clone.AddChild(new ColorRect { Color = rgb, Position = new Vector2((float)bar.X, (float)bar.Y), Size = fillSize, MouseFilter = Control.MouseFilterEnum.Ignore });
    }

    private static int Shrunk(Font? font, string text, int size, double width)
    {
        while (font is not null && size > 6 && font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X > width)
            size--;
        return size;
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
                FitCloneNode(node, template, path, set);
            if (set.Alpha is { } alpha)
                node.Modulate = new Color(1f, 1f, 1f, (float)Math.Clamp(alpha, 0, 1));
            if (set.Frame is { } frame)
                ShowFrame(node, template, path, frame);
            if (set.Text is not null || set.Rgb is not null || set.Wrap || set.LinePitch is not null)
                BindCloneText(node, template, path, set);
        }
    }

    private void FitCloneNode(Node2D node, string template, string path, SwfCloneSet set)
    {
        var t = node.Transform;
        var span = SwfStageView.Extent(node, Transform2D.Identity) ?? default;
        if (set.Width is { } width)
            t.X = FitAxis(ref t, t.X, span.Position.X, span.Size.X, width, template + "/" + path + "/Width");
        if (set.Height is { } height)
            t.Y = FitAxis(ref t, t.Y, span.Position.Y, span.Size.Y, height, template + "/" + path + "/Height");
        t.Origin += new Vector2((float)set.X, 0f);
        node.Transform = t;
    }

    private Vector2 FitAxis(ref Transform2D t, Vector2 axis, double offset, double size, double target, string missKey)
    {
        if (SwfCloneFit.Axis(offset, size, axis.Length(), target) is not { } fit)
        {
            if (_missingSets.Add(missKey))
                GD.PushWarning($"SWF template {missKey} has no measurable art");
            return axis;
        }
        t.Origin += axis.Normalized() * (float)fit.Shift;
        return axis.Normalized() * (float)fit.Scale;
    }

    private void BindCloneText(Node2D node, string template, string path, SwfCloneSet set)
    {
        if (node.GetNodeOrNull<Label>("Text") is not { } label)
        {
            if (_missingSets.Add(template + "/" + path + "/Text"))
                GD.PushWarning($"SWF template {template} has no text label under {path} to bind");
            return;
        }
        if (set.Rgb is { } rgb)
            label.AddThemeColorOverride("font_color", new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f));
        if (set.Wrap)
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (set.LinePitch is { } pitch)
            SwfStageView.SetLinePitch(label, pitch);
        if (set.Text is { } text)
            _view.SetText(node.GetMeta(SwfSceneConverter.PathMeta).AsString(), label, text);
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

    private void FreeComplex()
    {
        for (int i = 0; i < _complexClones.Count; i++)
        {
            var old = _complexClones[i];
            if (!GodotObject.IsInstanceValid(old)) continue;
            old.GetParent()?.RemoveChild(old);
            old.QueueFree();
        }
        _complexClones.Clear();
    }

    private static void FreeNodes(List<PooledSlot> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var node = list[i].Node;
            if (!GodotObject.IsInstanceValid(node)) continue;
            node.GetParent()?.RemoveChild(node);
            node.QueueFree();
        }
        list.Clear();
    }
}
