namespace OpenCommonwealth.Services.Ui.Swf
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;

public readonly record struct SwfFrameDirective(int Frame, bool Playing);

public interface ISwfGfxTarget
{
    bool HasPath(string path);
    bool TryGetText(string path, out string text);
    bool SetText(string path, string text);
    bool TryGetVisible(string path, out bool visible);
    bool SetVisible(string path, bool visible);
    bool TryGetAlpha(string path, out double alpha);
    bool SetAlpha(string path, double alpha);
    int TotalFrames(string path);
    bool TryInvokeMethod(string path, string method, IReadOnlyList<EngineValue> arguments, out EngineValue result);
    bool TryResolveFrameLabel(string path, string label, out int frame) { frame = 0; return false; }
    bool TryGetCustomValue(string path, out EngineValue value) { value = EngineValue.None; return false; }
    bool SetCustomValue(string path, EngineValue value) => false;
    bool TryGetDisplayProperty(string path, string property, out EngineValue value) { value = EngineValue.None; return false; }
    bool SetDisplayProperty(string path, string property, EngineValue value) => false;
}

public delegate EngineValue SwfExternalCallback(IReadOnlyList<EngineValue> args);

public delegate void SwfFrameChangedHandler(string target);

public sealed class SwfGfxBridge
{
    public const string GotoAndStopMethod = "gotoAndStop";
    public const string GotoAndPlayMethod = "gotoAndPlay";
    public const string PlayMethod = "play";
    public const string StopMethod = "stop";
    public const string NextFrameMethod = "nextFrame";
    public const string PrevFrameMethod = "prevFrame";
    public const string VisibleMember = "visible";
    public const string AlphaMember = "alpha";
    public const string TextMember = "text";
    public const string HtmlTextMember = "htmlText";
    public const string XMember = "x";
    public const string YMember = "y";
    public const string ScaleXMember = "scaleX";
    public const string ScaleYMember = "scaleY";
    public const string RotationMember = "rotation";
    public const string WidthMember = "width";
    public const string HeightMember = "height";
    public const string CurrentFrameMember = "currentFrame";
    public const string TotalFramesMember = "totalFrames";
    public const string CodeObjPrefix = "BGSCodeObj.";
    public const string ExternalInterfaceCall = "flash.external.ExternalInterface.call";

    private static readonly HashSet<string> DisplayProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        XMember, YMember, ScaleXMember, ScaleYMember, RotationMember, WidthMember, HeightMember,
    };

    private readonly ISwfGfxTarget _target;
    private readonly Dictionary<string, bool> _visible = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _alpha = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EngineValue> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _htmlInvalidated = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SwfFrameDirective> _frames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SwfExternalCallback> _callbacks = new(StringComparer.OrdinalIgnoreCase);

    public SwfGfxBridge(ISwfGfxTarget target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
    }

    public event SwfFrameChangedHandler? FrameChanged;

    public ISwfGfxTarget Target => _target;
    public IReadOnlyDictionary<string, bool> VisibleOverrides => _visible;
    public IReadOnlyDictionary<string, double> AlphaOverrides => _alpha;
    public IReadOnlyDictionary<string, string> TextOverrides => _text;
    public IReadOnlyDictionary<string, EngineValue> ValueOverrides => _values;
    public IReadOnlyDictionary<string, SwfFrameDirective> Frames => _frames;

    public static string[] Segments(string? memberPath)
    {
        if (string.IsNullOrWhiteSpace(memberPath))
            return Array.Empty<string>();
        var parts = memberPath.Split(new[] { '.', '/', '\\', ':' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var segments = new List<string>(parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            if (i == 0 && IsRootSegment(parts[i]))
                continue;
            segments.Add(parts[i]);
        }
        return segments.ToArray();
    }

    public static string NormalizePath(string? memberPath) => string.Join("/", Segments(memberPath));

    public static bool IsRootSegment(string segment) =>
        segment.Equals("root", StringComparison.OrdinalIgnoreCase)
        || segment.Equals("root1", StringComparison.OrdinalIgnoreCase)
        || segment.Equals("_root", StringComparison.OrdinalIgnoreCase);

    private static string ParentOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash > 0 ? path[..slash] : "";
    }

    private static string LastOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    private bool AcceptsPath(string parent) => parent.Length == 0 || _target.HasPath(parent) || _frames.ContainsKey(parent);

    private static bool IsMember(string last, string member) => last.Equals(member, StringComparison.OrdinalIgnoreCase);

    public bool TryGet(string? memberPath, out EngineValue value)
    {
        value = EngineValue.None;
        var segments = Segments(memberPath);
        if (segments.Length == 0)
            return false;
        var path = string.Join("/", segments);
        var last = segments[^1];
        var parent = ParentOf(path);
        if (IsMember(last, TotalFramesMember))
            return TryGetTotalFrames(parent, out value);
        if (IsMember(last, CurrentFrameMember))
            return TryGetCurrentFrame(parent, out value);
        if (IsMember(last, VisibleMember))
            return TryGetVisible(parent, out value);
        if (IsMember(last, AlphaMember))
            return TryGetAlpha(parent, out value);
        if (IsMember(last, TextMember))
            return TryGetText(parent, out value);
        if (IsMember(last, HtmlTextMember))
            return TryGetHtmlText(parent, path, out value);
        if (DisplayProperties.Contains(last))
            return TryGetDisplayProperty(parent, last, path, out value);
        if (_values.TryGetValue(path, out value))
            return true;
        return _target.TryGetCustomValue(path, out value);
    }

    private bool TryGetHtmlText(string parent, string path, out EngineValue value)
    {
        if (_values.TryGetValue(path, out value))
            return true;
        if (!_htmlInvalidated.Contains(parent) && _target.TryGetDisplayProperty(parent, HtmlTextMember, out value))
            return true;
        return TryGetText(parent, out value);
    }

    private bool TryGetDisplayProperty(string parent, string property, string path, out EngineValue value)
    {
        if (_target.TryGetDisplayProperty(parent, property, out value))
            return true;
        if (_values.TryGetValue(path, out value))
            return true;
        return _target.TryGetCustomValue(path, out value);
    }

    private bool TryGetTotalFrames(string parent, out EngineValue value)
    {
        value = EngineValue.None;
        var total = _target.TotalFrames(parent);
        if (total <= 0)
            return false;
        value = EngineValue.FromInt64(total);
        return true;
    }

    private bool TryGetCurrentFrame(string parent, out EngineValue value)
    {
        value = EngineValue.None;
        if (_frames.TryGetValue(parent, out var directive))
        {
            value = EngineValue.FromInt64(directive.Frame + 1);
            return true;
        }
        if (!AcceptsPath(parent))
            return false;
        value = EngineValue.FromInt64(1);
        return true;
    }

    private bool TryGetVisible(string parent, out EngineValue value)
    {
        value = EngineValue.None;
        if (_visible.TryGetValue(parent, out var stored))
        {
            value = EngineValue.FromBool(stored);
            return true;
        }
        if (!_target.TryGetVisible(parent, out var visible))
            return false;
        value = EngineValue.FromBool(visible);
        return true;
    }

    private bool TryGetAlpha(string parent, out EngineValue value)
    {
        value = EngineValue.None;
        if (_alpha.TryGetValue(parent, out var stored))
        {
            value = EngineValue.FromFloat(stored);
            return true;
        }
        if (!_target.TryGetAlpha(parent, out var alpha))
            return false;
        value = EngineValue.FromFloat(ClampAlpha(alpha));
        return true;
    }

    private bool TryGetText(string parent, out EngineValue value)
    {
        value = EngineValue.None;
        if (_text.TryGetValue(parent, out var stored))
        {
            value = EngineValue.FromString(stored);
            return true;
        }
        if (!_target.TryGetText(parent, out var text))
            return false;
        value = EngineValue.FromString(text);
        return true;
    }

    public bool TrySet(string? memberPath, EngineValue value)
    {
        var segments = Segments(memberPath);
        if (segments.Length == 0)
            return false;
        var path = string.Join("/", segments);
        var last = segments[^1];
        var parent = ParentOf(path);
        if (IsMember(last, VisibleMember))
            return SetVisible(parent, value.AsBool());
        if (IsMember(last, AlphaMember))
            return SetAlpha(parent, ClampAlpha(value.AsDouble()));
        if (IsMember(last, TextMember))
            return SetText(parent, ToText(value));
        if (IsMember(last, HtmlTextMember))
            return SetHtmlText(parent, path, ToText(value));
        if (DisplayProperties.Contains(last))
            return SetDisplayProperty(parent, last, path, value);
        if (IsMember(last, CurrentFrameMember))
            return TryParseFrameNumber(value, out var index) && SetFrameDirect(parent, index, false);
        if (IsMember(last, TotalFramesMember))
            return false;
        if (!AcceptsPath(parent) && !_values.ContainsKey(path))
            return false;
        _values[path] = value;
        _target.SetCustomValue(path, value);
        return true;
    }

    private bool SetHtmlText(string parent, string path, string html)
    {
        var normalized = NormalizePath(parent);
        if (!AcceptsPath(normalized))
            return false;
        var raw = html ?? "";
        var plain = StripHtml(raw);
        _htmlInvalidated.Remove(normalized);
        _values[path] = EngineValue.FromString(raw);
        _text[normalized] = plain;
        _target.SetText(normalized, plain);
        _target.SetDisplayProperty(normalized, HtmlTextMember, EngineValue.FromString(raw));
        return true;
    }

    private bool SetDisplayProperty(string parent, string property, string path, EngineValue value)
    {
        var normalized = NormalizePath(parent);
        if (!AcceptsPath(normalized))
            return false;
        if (!IsDisplayNumberAcceptable(property, value))
            return false;
        _values[path] = value;
        _target.SetDisplayProperty(normalized, property, value);
        _target.SetCustomValue(path, value);
        return true;
    }

    private static bool IsDisplayNumberAcceptable(string property, EngineValue value) =>
        !DisplayProperties.Contains(property) || double.IsFinite(value.AsDouble());

    public static string StripHtml(string html)
    {
        if (string.IsNullOrEmpty(html))
            return "";
        var stripped = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", "");
        return stripped.Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
    }

    public bool SetVisible(string path, bool visible)
    {
        var normalized = NormalizePath(path);
        if (!AcceptsPath(normalized))
            return false;
        _visible[normalized] = visible;
        _target.SetVisible(normalized, visible);
        return true;
    }

    public bool SetAlpha(string path, double alpha)
    {
        var normalized = NormalizePath(path);
        if (!AcceptsPath(normalized))
            return false;
        var clamped = ClampAlpha(alpha);
        _alpha[normalized] = clamped;
        _target.SetAlpha(normalized, clamped);
        return true;
    }

    public bool SetText(string path, string text)
    {
        var normalized = NormalizePath(path);
        if (!AcceptsPath(normalized))
            return false;
        InvalidateHtmlCache(normalized);
        _text[normalized] = text ?? "";
        _target.SetText(normalized, _text[normalized]);
        return true;
    }

    private void InvalidateHtmlCache(string normalized)
    {
        _htmlInvalidated.Add(normalized);
        var htmlKey = normalized.Length == 0 ? HtmlTextMember : normalized + "/" + HtmlTextMember;
        if (_values.Remove(htmlKey))
            return;
        List<string>? extra = null;
        foreach (var key in _values.Keys)
            if (key.Equals(htmlKey, StringComparison.OrdinalIgnoreCase))
                (extra ??= new List<string>()).Add(key);
        if (extra is not null)
            foreach (var key in extra)
                _values.Remove(key);
    }

    public bool SetFrameDirect(string path, int frame, bool playing)
    {
        var normalized = NormalizePath(path);
        if (frame < 0 || !AcceptsPath(normalized))
            return false;
        _frames[normalized] = new SwfFrameDirective(frame, playing);
        FrameChanged?.Invoke(normalized);
        return true;
    }

    public bool TryInvoke(string? memberPath, IReadOnlyList<EngineValue>? arguments, out EngineValue result)
    {
        result = EngineValue.None;
        var segments = Segments(memberPath);
        if (segments.Length == 0)
            return false;
        var parent = segments.Length == 1 ? "" : string.Join("/", segments[..^1]);
        var method = segments[^1];
        var args = arguments ?? Array.Empty<EngineValue>();
        if (IsMember(method, GotoAndStopMethod))
            return Goto(parent, args, false, out result);
        if (IsMember(method, GotoAndPlayMethod))
            return Goto(parent, args, true, out result);
        if (IsMember(method, PlayMethod))
            return SetPlaying(parent, true, out result);
        if (IsMember(method, StopMethod))
            return SetPlaying(parent, false, out result);
        if (IsMember(method, NextFrameMethod))
            return StepFrame(parent, 1, out result);
        if (IsMember(method, PrevFrameMethod))
            return StepFrame(parent, -1, out result);
        return _target.TryInvokeMethod(parent, method, args, out result);
    }

    private bool Goto(string parent, IReadOnlyList<EngineValue> arguments, bool playing, out EngineValue result)
    {
        result = EngineValue.None;
        if (arguments.Count == 0 || !AcceptsPath(parent))
            return false;
        if (!TryFrameArgument(parent, arguments[0], out var frame))
            return false;
        var total = _target.TotalFrames(parent);
        if (total > 0 && frame >= total)
            return false;
        return SetFrameDirect(parent, frame, playing);
    }

    private bool TryFrameArgument(string parent, EngineValue argument, out int frame)
    {
        if (TryParseFrameNumber(argument, out frame))
            return true;
        if (argument.Kind == EngineValueKind.String && argument.Text is { } label)
            return _target.TryResolveFrameLabel(parent, label, out frame) && frame >= 0;
        frame = 0;
        return false;
    }

    private static bool TryParseFrameNumber(EngineValue argument, out int frame)
    {
        frame = 0;
        long number;
        switch (argument.Kind)
        {
            case EngineValueKind.Int:
                number = argument.Integer;
                break;
            case EngineValueKind.Float:
                if (!double.IsFinite(argument.Real))
                    return false;
                number = (long)Math.Round(argument.Real);
                break;
            case EngineValueKind.String:
                if (!long.TryParse(argument.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                    return false;
                break;
            default:
                return false;
        }
        if (number < 1 || number > int.MaxValue)
            return false;
        frame = (int)number - 1;
        return true;
    }

    private bool SetPlaying(string parent, bool playing, out EngineValue result)
    {
        result = EngineValue.None;
        var frame = _frames.TryGetValue(parent, out var directive) ? directive.Frame : 0;
        return SetFrameDirect(parent, frame, playing);
    }

    private bool StepFrame(string parent, int step, out EngineValue result)
    {
        result = EngineValue.None;
        if (!AcceptsPath(parent))
            return false;
        var current = _frames.TryGetValue(parent, out var directive) ? directive.Frame : 0;
        var playing = _frames.TryGetValue(parent, out var again) && again.Playing;
        var next = Math.Max(0, current + step);
        var total = _target.TotalFrames(parent);
        if (total > 0)
            next = Math.Min(next, total - 1);
        return SetFrameDirect(parent, next, playing);
    }

    public void RegisterExternalCallback(string name, SwfExternalCallback handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (string.IsNullOrWhiteSpace(name))
            return;
        var key = name.Trim();
        _callbacks[key] = handler;
        var stripped = StripCodeObj(key);
        if (!string.Equals(stripped, key, StringComparison.OrdinalIgnoreCase))
            _callbacks[stripped] = handler;
    }

    public bool InvokeFromSwf(string? callName, IReadOnlyList<EngineValue>? arguments, out EngineValue result)
    {
        result = EngineValue.None;
        if (string.IsNullOrWhiteSpace(callName))
            return false;
        var name = callName.Trim();
        var args = arguments ?? Array.Empty<EngineValue>();
        if (name.Equals(ExternalInterfaceCall, StringComparison.OrdinalIgnoreCase) && args.Count > 0 && args[0].Kind == EngineValueKind.String)
        {
            name = args[0].Text ?? "";
            args = args.Skip(1).ToArray();
            if (name.Length == 0)
                return false;
        }
        foreach (var candidate in new[] { name, StripCodeObj(name) })
        {
            if (!_callbacks.TryGetValue(candidate, out var handler))
                continue;
            result = handler(args);
            return true;
        }
        return TryInvoke(StripCodeObj(name), args, out result);
    }

    private static string StripCodeObj(string name) =>
        name.StartsWith(CodeObjPrefix, StringComparison.OrdinalIgnoreCase) ? name[CodeObjPrefix.Length..] : name;

    public SwfBindings ToBindings(SwfBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        foreach (var (path, visible) in _visible)
        {
            if (visible)
            {
                bindings.Show.Add(path);
                bindings.Hide.Remove(path);
            }
            else
            {
                bindings.Hide.Add(path);
                bindings.Show.Remove(path);
            }
        }
        foreach (var (path, alpha) in _alpha)
            bindings.Alpha[path] = alpha;
        foreach (var (path, text) in _text)
            bindings.Text[path] = text;
        foreach (var (path, frame) in _frames)
            bindings.Frames[path] = frame;
        return bindings;
    }

    public static double ClampAlpha(double alpha) => double.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 0;

    private static string ToText(EngineValue value) => value.Kind switch
    {
        EngineValueKind.String => value.Text ?? "",
        EngineValueKind.None => "",
        _ => value.ToString(),
    };
}
}
