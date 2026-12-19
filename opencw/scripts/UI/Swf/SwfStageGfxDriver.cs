using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

internal sealed class SwfStageGfxDriver
{
    private readonly SwfStageView _view;
    private readonly Dictionary<string, (int Frame, bool Playing)> _frames = new();
    private readonly Dictionary<string, double> _accumulators = new();
    private readonly Dictionary<(string, string), int> _frameLabels = new();
    private readonly Dictionary<string, EngineValue> _customValues = new();

    public SwfStageGfxDriver(SwfStageView view)
    {
        _view = view ?? throw new ArgumentNullException(nameof(view));
    }

    public SwfGfxBridge? Bridge { get; private set; }

    public IReadOnlyDictionary<string, (int Frame, bool Playing)> ClipFrames => _frames;

    public int FrameLabelCount => _frameLabels.Count;

    public void RegisterFrameLabel(string path, string label, int frame) => _frameLabels[(path, label)] = frame;

    public int TotalFrames(string path)
    {
        if (!_view.StageNodes.TryGetValue(path, out var node))
            return 0;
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

    public void SetFrame(string path, int frame, bool playing)
    {
        _frames[path] = (frame, playing);
        ShowFrameGroups(path, frame);
    }

    public void Process(double delta, bool hasBindings)
    {
        if (_frames.Count == 0 || delta <= 0)
            return;
        var changed = false;
        foreach (var path in _frames.Keys.ToArray())
        {
            if (AdvanceClip(path, delta))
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
        foreach (var child in node.GetChildren())
        {
            if (child is Node2D group && group.Name.ToString().StartsWith(SwfStage.FramePrefix, StringComparison.Ordinal))
                group.Visible = group.Name.ToString() == SwfStage.FramePrefix + frame;
        }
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
            return true;
        }

        public int TotalFrames(string path) => _driver.TotalFrames(path);

        public bool TryInvokeMethod(string path, string method, IReadOnlyList<EngineValue> arguments, out EngineValue result)
        {
            result = EngineValue.None;
            return false;
        }

        public bool TryResolveFrameLabel(string path, string label, out int frame) => _driver._frameLabels.TryGetValue((path, label), out frame);

        public bool TryGetCustomValue(string path, out EngineValue value) => _driver._customValues.TryGetValue(path, out value);

        public bool SetCustomValue(string path, EngineValue value)
        {
            _driver._customValues[path] = value;
            return true;
        }
    }
}
