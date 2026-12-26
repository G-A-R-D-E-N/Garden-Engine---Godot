using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

internal sealed class SwfStageGfxDriver
{
    public const string FrameLabelsMeta = "swf_frame_labels";
    public const string FrameLabelMeta = "swf_frame_label";

    private readonly SwfStageView _view;
    private readonly Dictionary<string, (int Frame, bool Playing)> _frames = new();
    private readonly Dictionary<string, double> _accumulators = new();
    private readonly List<string> _frameKeysScratch = new();
    private readonly Dictionary<(string, string), int> _frameLabels = new(new FrameLabelKeyComparer());
    private readonly Dictionary<string, EngineValue> _customValues = new();
    private readonly Dictionary<(string Path, string Method), SwfExternalCallback> _methodHandlers = new(new FrameLabelKeyComparer());
    private struct DisplayOverride
    {
        public float? X;
        public float? Y;
        public float? ScaleX;
        public float? ScaleY;
        public float? Rotation;

        public readonly Transform2D Apply(Transform2D t)
        {
            if (ScaleX.HasValue || ScaleY.HasValue || Rotation.HasValue)
            {
                var rot = Rotation ?? (float)t.Rotation;
                var scale = t.Scale;
                if (ScaleX is { } sx) scale.X = sx;
                if (ScaleY is { } sy) scale.Y = sy;
                var skew = (float)t.Skew;
                var xAxis = new Vector2(Mathf.Cos(rot), Mathf.Sin(rot)) * scale.X;
                var yAxis = new Vector2(-Mathf.Sin(rot + skew), Mathf.Cos(rot + skew)) * scale.Y;
                t = new Transform2D(xAxis, yAxis, t.Origin);
            }
            if (X is { } x || Y is { } y)
                t.Origin = new Vector2(X ?? t.Origin.X, Y ?? t.Origin.Y);
            return t;
        }
    }

    private readonly Dictionary<string, string> _htmlText = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DisplayOverride> _displayOverrides = new(StringComparer.Ordinal);

    private sealed class FrameLabelKeyComparer : IEqualityComparer<(string, string)>
    {
        public bool Equals((string, string) x, (string, string) y) =>
            string.Equals(x.Item1, y.Item1, StringComparison.Ordinal)
            && string.Equals(x.Item2, y.Item2, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string, string) obj) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(obj.Item1), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item2));
    }

    public SwfStageGfxDriver(SwfStageView view)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
    }

    public SwfGfxBridge? Bridge { get; private set; }

    public IReadOnlyDictionary<string, (int Frame, bool Playing)> ClipFrames => _frames;

    public int FrameLabelCount => _frameLabels.Count;

    public void ClearFrameLabels() => _frameLabels.Clear();

    public void ClearDisplayOverrides() => _displayOverrides.Clear();

    public Transform2D ApplyDisplayOverride(string path, Transform2D transform) =>
        _displayOverrides.TryGetValue(path, out var ov) ? ov.Apply(transform) : transform;

    public void RegisterFrameLabel(string path, string label, int frame)
    {
        if (string.IsNullOrWhiteSpace(label) || frame < 0)
            return;
        _frameLabels[(SwfGfxBridge.NormalizePath(path), label.Trim())] = frame;
    }

    public void RegisterFrameLabelsFromMeta(string path, Node node)
    {
        if (node.HasMeta(FrameLabelsMeta))
        {
            var meta = node.GetMeta(FrameLabelsMeta);
            if (meta.VariantType == Variant.Type.Dictionary)
            {
                foreach (var (key, value) in meta.AsGodotDictionary())
                {
                    if (value.VariantType == Variant.Type.Int)
                        RegisterFrameLabel(path, key.AsString(), value.AsInt32());
                }
            }
            else if (meta.VariantType == Variant.Type.String)
            {
                var raw = meta.AsString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    foreach (var pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var eq = pair.IndexOf('=');
                        if (eq > 0 && int.TryParse(pair[(eq + 1)..], out var frame) && frame >= 0)
                            RegisterFrameLabel(path, pair[..eq], frame);
                    }
                }
            }
        }
        var childIndex = 0;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D group && group.Name.ToString().StartsWith(SwfStage.FramePrefix, StringComparison.Ordinal))
            {
                var suffix = group.Name.ToString()[SwfStage.FramePrefix.Length..];
                if (!int.TryParse(suffix, out var frame))
                    frame = childIndex;
                if (group.HasMeta(FrameLabelMeta))
                {
                    var label = group.GetMeta(FrameLabelMeta).AsString();
                    if (!string.IsNullOrWhiteSpace(label))
                        RegisterFrameLabel(path, label, frame);
                }
                childIndex++;
            }
        }
    }

    public void RegisterMethodHandler(string method, SwfExternalCallback handler) =>
        RegisterMethodHandler("", method, handler);

    public void RegisterMethodHandler(string path, string method, SwfExternalCallback handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (string.IsNullOrWhiteSpace(method))
            return;
        _methodHandlers[(SwfGfxBridge.NormalizePath(path), method.Trim())] = handler;
    }

    public int TotalFrames(string path)
    {
        if (!_view.StageNodes.TryGetValue(path, out var node))
            return 0;
        var total = CountFrameGroups(node);
        if (total > 0)
            return total;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D clone && clone.Visible && CountFrameGroups(clone) is > 0 and var nested)
                return nested;
        }
        return 0;
    }

    private static int CountFrameGroups(Node2D node)
    {
        var total = 0;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D group && group.Name.ToString().StartsWith(SwfStage.FramePrefix, StringComparison.Ordinal))
                total++;
        }
        return total;
    }

    public bool TryGetFrame(string path, out int frame, out bool playing)
    {
        if (_frames.TryGetValue(path, out var state))
        {
            frame = state.Frame;
            playing = state.Playing;
            return true;
        }
        frame = 0;
        playing = false;
        return _view.StageNodes.ContainsKey(path);
    }

    public void EnsureBridge()
    {
        if (Bridge is not null)
            return;
        Bridge = new SwfGfxBridge(new StageGfxTarget(this));
        Bridge.FrameChanged += OnFrameChanged;
    }

    public bool HasPlayingClips
    {
        get
        {
            foreach (var state in _frames.Values)
                if (state.Playing) return true;
            return false;
        }
    }

    public void SetFrame(string path, int frame, bool playing)
    {
        _frames[path] = (frame, playing);
        ShowFrameGroups(path, frame);
        _view.SetProcess(playing || HasPlayingClips);
    }

    public void Process(double delta, bool hasBindings)
    {
        if (_frames.Count == 0 || delta <= 0)
            return;
        _frameKeysScratch.Clear();
        foreach (var (path, state) in _frames)
            if (state.Playing) _frameKeysScratch.Add(path);
        if (_frameKeysScratch.Count == 0)
            return;
        var changed = false;
        for (int i = 0; i < _frameKeysScratch.Count; i++)
        {
            if (AdvanceClip(_frameKeysScratch[i], delta))
                changed = true;
        }
        if (changed && hasBindings)
            ReapplyFrames();
    }

    private void OnFrameChanged(string path)
    {
        if (!Bridge!.Frames.TryGetValue(path, out var directive))
            return;
        _frames[path] = (directive.Frame, directive.Playing);
        _accumulators[path] = 0;
        ShowFrameGroups(path, directive.Frame);
        _view.SetProcess(directive.Playing || HasPlayingClips);
    }

    private bool AdvanceClip(string path, double delta)
    {
        var state = _frames[path];
        var rate = _view.SceneFrameRate;
        if (!state.Playing || rate <= 0)
            return false;
        var total = TotalFrames(path);
        if (total <= 0)
            return false;
        var accumulated = _accumulators.GetValueOrDefault(path) + delta;
        var steps = (int)(accumulated * rate);
        if (steps <= 0)
        {
            _accumulators[path] = accumulated;
            return false;
        }
        var next = (state.Frame + steps) % total;
        var remainder = accumulated - steps / rate;
        _frames[path] = (next, true);
        ShowFrameGroups(path, next);
        Bridge?.SetFrameDirect(path, next, true);
        _accumulators[path] = remainder;
        return true;
    }

    private void ReapplyFrames()
    {
        foreach (var (path, state) in _frames)
            ShowFrameGroups(path, state.Frame);
    }

    private void ShowFrameGroups(string path, int frame)
    {
        if (!_view.StageNodes.TryGetValue(path, out var node))
            return;
        if (ApplyFrameGroups(node, frame))
            return;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D clone && clone.Visible)
                ApplyFrameGroups(clone, frame);
        }
    }

    private static bool ApplyFrameGroups(Node2D node, int frame)
    {
        var found = false;
        var target = SwfStage.FramePrefix + frame;
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D group && group.Name.ToString().StartsWith(SwfStage.FramePrefix, StringComparison.Ordinal))
            {
                group.Visible = group.Name.ToString() == target;
                found = true;
            }
        }
        return found;
    }

    private sealed class StageGfxTarget : ISwfGfxTarget
    {
        private readonly SwfStageGfxDriver _driver;

        public StageGfxTarget(SwfStageGfxDriver driver)
        {
            _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        }

        public bool HasPath(string path) => _driver._view.StageNodes.ContainsKey(path) || _driver._view.StageTemplates.Keys.Any(k => path.StartsWith("tpl/" + k, StringComparison.Ordinal));

        public bool TryGetText(string path, out string text)
        {
            text = "";
            if (!_driver._view.StageLabels.TryGetValue(path, out var label))
                return false;
            text = label.Text;
            return true;
        }

        public bool SetText(string path, string text)
        {
            _driver._htmlText.Remove(path);
            if (!_driver._view.StageLabels.TryGetValue(path, out var label))
                return false;
            _driver._view.SetText(path, label, text);
            return true;
        }

        public bool TryGetVisible(string path, out bool visible)
        {
            visible = false;
            if (!_driver._view.StageNodes.TryGetValue(path, out var node))
                return false;
            visible = node.Visible;
            return true;
        }

        public bool SetVisible(string path, bool visible)
        {
            if (!_driver._view.StageNodes.TryGetValue(path, out var node))
                return false;
            node.Visible = visible;
            _driver._view.InvalidateNodeState(path);
            return true;
        }

        public bool TryGetAlpha(string path, out double alpha)
        {
            alpha = 0;
            if (!_driver._view.StageNodes.TryGetValue(path, out var node))
                return false;
            alpha = node.Modulate.A;
            return true;
        }

        public bool SetAlpha(string path, double alpha)
        {
            if (!_driver._view.StageNodes.TryGetValue(path, out var node))
                return false;
            var color = node.Modulate;
            color.A = (float)SwfGfxBridge.ClampAlpha(alpha);
            node.Modulate = color;
            _driver._view.InvalidateNodeState(path);
            return true;
        }

        public int TotalFrames(string path) => _driver.TotalFrames(path);

        public bool TryInvokeMethod(string path, string method, IReadOnlyList<EngineValue> arguments, out EngineValue result)
        {
            result = EngineValue.None;
            var normalized = SwfGfxBridge.NormalizePath(path);
            if (_driver._methodHandlers.TryGetValue((normalized, method), out var handler)
                || _driver._methodHandlers.TryGetValue(("", method), out handler))
            {
                result = handler(arguments);
                return true;
            }
            return false;
        }

        public bool TryResolveFrameLabel(string path, string label, out int frame) =>
            _driver._frameLabels.TryGetValue((SwfGfxBridge.NormalizePath(path), label), out frame);

        public bool TryGetCustomValue(string path, out EngineValue value) => _driver._customValues.TryGetValue(path, out value);

        public bool SetCustomValue(string path, EngineValue value)
        {
            _driver._customValues[path] = value;
            return true;
        }

        public bool TryGetDisplayProperty(string path, string property, out EngineValue value)
        {
            value = EngineValue.None;
            if (property.Equals(SwfGfxBridge.HtmlTextMember, StringComparison.OrdinalIgnoreCase))
            {
                if (_driver._htmlText.TryGetValue(path, out var html))
                {
                    value = EngineValue.FromString(html);
                    return true;
                }
                return false;
            }
            if (!_driver._view.StageNodes.TryGetValue(path, out var node))
                return false;
            if (property.Equals(SwfGfxBridge.XMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(node.Position.X);
            else if (property.Equals(SwfGfxBridge.YMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(node.Position.Y);
            else if (property.Equals(SwfGfxBridge.ScaleXMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(node.Scale.X);
            else if (property.Equals(SwfGfxBridge.ScaleYMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(node.Scale.Y);
            else if (property.Equals(SwfGfxBridge.RotationMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(Mathf.RadToDeg(node.Rotation));
            else if (property.Equals(SwfGfxBridge.WidthMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(CurrentWidth(path, node));
            else if (property.Equals(SwfGfxBridge.HeightMember, StringComparison.OrdinalIgnoreCase))
                value = EngineValue.FromFloat(CurrentHeight(path, node));
            else
                return false;
            return true;
        }

        public bool SetDisplayProperty(string path, string property, EngineValue value)
        {
            if (property.Equals(SwfGfxBridge.HtmlTextMember, StringComparison.OrdinalIgnoreCase))
            {
                var html = value.Kind == EngineValueKind.String ? value.Text ?? "" : value.ToString();
                _driver._htmlText[path] = html;
                if (_driver._view.StageLabels.TryGetValue(path, out var label))
                    _driver._view.SetText(path, label, SwfGfxBridge.StripHtml(html));
                return true;
            }
            if (!_driver._view.StageNodes.TryGetValue(path, out var node))
                return false;
            var number = value.AsDouble();
            if (!double.IsFinite(number))
                return false;
            var f = (float)number;
            var ov = _driver._displayOverrides.GetValueOrDefault(path);
            if (property.Equals(SwfGfxBridge.XMember, StringComparison.OrdinalIgnoreCase))
            {
                ov.X = f;
                _driver._displayOverrides[path] = ov;
                node.Position = new Vector2(f, node.Position.Y);
            }
            else if (property.Equals(SwfGfxBridge.YMember, StringComparison.OrdinalIgnoreCase))
            {
                ov.Y = f;
                _driver._displayOverrides[path] = ov;
                node.Position = new Vector2(node.Position.X, f);
            }
            else if (property.Equals(SwfGfxBridge.ScaleXMember, StringComparison.OrdinalIgnoreCase))
            {
                ov.ScaleX = f;
                _driver._displayOverrides[path] = ov;
                node.Scale = new Vector2(f, node.Scale.Y);
            }
            else if (property.Equals(SwfGfxBridge.ScaleYMember, StringComparison.OrdinalIgnoreCase))
            {
                ov.ScaleY = f;
                _driver._displayOverrides[path] = ov;
                node.Scale = new Vector2(node.Scale.X, f);
            }
            else if (property.Equals(SwfGfxBridge.RotationMember, StringComparison.OrdinalIgnoreCase))
            {
                var rad = Mathf.DegToRad(f);
                ov.Rotation = rad;
                _driver._displayOverrides[path] = ov;
                node.Rotation = rad;
            }
            else if (property.Equals(SwfGfxBridge.WidthMember, StringComparison.OrdinalIgnoreCase))
            {
                if (!SetWidth(path, node, f))
                    return false;
            }
            else if (property.Equals(SwfGfxBridge.HeightMember, StringComparison.OrdinalIgnoreCase))
            {
                if (!SetHeight(path, node, f))
                    return false;
            }
            else
                return false;
            _driver._view.InvalidateNodeState(path);
            return true;
        }

        private double CurrentWidth(string path, Node2D node)
        {
            if (_driver._view.StageLabels.TryGetValue(path, out var label))
                return label.Size.X;
            return _driver._view.TryBaseExtentSize(path, out var w, out _) ? w * Math.Abs(node.Scale.X) : node.Scale.X;
        }

        private double CurrentHeight(string path, Node2D node)
        {
            if (_driver._view.StageLabels.TryGetValue(path, out var label))
                return label.Size.Y;
            return _driver._view.TryBaseExtentSize(path, out _, out var h) ? h * Math.Abs(node.Scale.Y) : node.Scale.Y;
        }

        private bool SetWidth(string path, Node2D node, float target)
        {
            if (_driver._view.StageLabels.TryGetValue(path, out var label))
            {
                label.Size = new Vector2(MathF.Max(0f, target), label.Size.Y);
                return true;
            }
            if (_driver._view.TryBaseExtentSize(path, out var w, out _) && w > 1e-4)
            {
                var sign = node.Scale.X < 0f ? -1f : 1f;
                var scaleX = sign * (MathF.Max(0f, target) / (float)w);
                var ov = _driver._displayOverrides.GetValueOrDefault(path);
                ov.ScaleX = scaleX;
                _driver._displayOverrides[path] = ov;
                node.Scale = new Vector2(scaleX, node.Scale.Y);
                return true;
            }
            return false;
        }

        private bool SetHeight(string path, Node2D node, float target)
        {
            if (_driver._view.StageLabels.TryGetValue(path, out var label))
            {
                label.Size = new Vector2(label.Size.X, MathF.Max(0f, target));
                return true;
            }
            if (_driver._view.TryBaseExtentSize(path, out _, out var h) && h > 1e-4)
            {
                var sign = node.Scale.Y < 0f ? -1f : 1f;
                var scaleY = sign * (MathF.Max(0f, target) / (float)h);
                var ov = _driver._displayOverrides.GetValueOrDefault(path);
                ov.ScaleY = scaleY;
                _driver._displayOverrides[path] = ov;
                node.Scale = new Vector2(node.Scale.X, scaleY);
                return true;
            }
            return false;
        }
    }
}
