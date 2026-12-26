namespace OpenCommonwealth.Services.Ui.Swf
{
using System.Text.RegularExpressions;
using OpenCommonwealth.Services.Ui.Records;
using SwfCharacterKind = global::Radicle.Interop.SwfCharacterKind;
using SwfEditTextFields = global::Radicle.Interop.SwfEditTextFields;
using SwfFile = global::Radicle.Interop.SwfFile;
using SwfFrameInstanceRecord = global::Radicle.Interop.SwfFrameInstanceRecord;
using SwfFrameSet = global::Radicle.Interop.SwfFrameSet;
using SwfLayoutRowRecord = global::Radicle.Interop.SwfLayoutRowRecord;
using SwfLayoutTextRecord = global::Radicle.Interop.SwfLayoutTextRecord;
using SwfRectRecord = global::Radicle.Interop.SwfRectRecord;

public readonly record struct SwfMatrix(double A, double B, double C, double D, double Tx, double Ty);

public sealed class SwfNode
{
    public SwfNode(string path, string name, int depth, ushort characterId, bool isSprite, ushort? clipDepth, SwfMatrix local, ushort? ratio = null)
    {
        Path = path;
        Name = name;
        Depth = depth;
        CharacterId = characterId;
        IsSprite = isSprite;
        ClipDepth = clipDepth;
        Local = local;
        Ratio = ratio;
    }

    public string Path { get; }
    public string Name { get; }
    public int Depth { get; }
    public ushort CharacterId { get; }
    public bool IsSprite { get; }
    public ushort? ClipDepth { get; }
    public bool IsMask => ClipDepth.HasValue;
    public SwfMatrix Local { get; }
    public ushort? Ratio { get; }
    public bool Visible { get; set; } = true;
    public (double X, double Y, double W, double H)? Bounds { get; set; }
    public SwfLayoutTextRecord? Text { get; set; }
    public SwfEffects Effects { get; set; } = SwfEffects.None;
    public List<SwfNode> Children { get; } = new();

    public static List<SwfNode> MaskedBy(SwfNode mask, IEnumerable<SwfNode> siblings) =>
        mask.ClipDepth is { } end ? siblings.Where(s => s.Depth > mask.Depth && s.Depth <= end).ToList() : new List<SwfNode>();
}

public sealed record SwfTemplate(string Name, string? Symbol, string? Path, int Frame, ushort CharacterId = 0, IReadOnlyList<string>? Omit = null, bool WithText = false, IReadOnlyList<string>? Frames = null, bool SelfFrames = false);

public sealed record SwfReadOptions(bool Settle, IReadOnlyList<string> Open, bool UnnamedText = false, int Frame = 0)
{
    public static readonly SwfReadOptions None = new(false, Array.Empty<string>());
}

public sealed class SwfStage : IDisposable
{
    public const string TemplatePrefix = "tpl/";
    public const string FramePrefix = "swf_frame_";

    private readonly SwfFile _file;
    private readonly Dictionary<(ushort Id, ushort Ratio), string?> _svg = new();
    private readonly Dictionary<string, ushort> _characters;
    private readonly IReadOnlyDictionary<ushort, IReadOnlyDictionary<string, int>> _frameLabels;
    private Dictionary<ushort, SwfEditTextFields>? _edits;
    private HashSet<ushort>? _morphs;

    private SwfStage(SwfFile file, SwfNode root, double width, double height, double frameRate, Dictionary<string, ushort> characters, IReadOnlyDictionary<ushort, IReadOnlyDictionary<string, int>> frameLabels)
    {
        _file = file;
        _characters = characters;
        _frameLabels = frameLabels;
        Root = root;
        Width = width;
        Height = height;
        FrameRate = frameRate;
    }

    public SwfNode Root { get; }
    public IReadOnlyList<string> Warnings { get; private init; } = Array.Empty<string>();
    public double Width { get; }
    public double Height { get; }
    public double FrameRate { get; }
    public IReadOnlyDictionary<ushort, IReadOnlyDictionary<string, int>> FrameLabels => _frameLabels;

    public IReadOnlyDictionary<string, int>? FrameLabelsFor(ushort spriteId) =>
        _frameLabels.TryGetValue(spriteId, out var labels) ? labels : null;

    public static IReadOnlyDictionary<ushort, IReadOnlyDictionary<string, int>> ResolveFrameLabels(
        IReadOnlyList<global::Radicle.Interop.SwfTagRecord> tags,
        IReadOnlyList<global::Radicle.Interop.SwfFrameLabelRecord> frameLabels)
    {
        var readOnly = new Dictionary<ushort, IReadOnlyDictionary<string, int>>();
        if (frameLabels.Count == 0)
            return readOnly;
        var showFrameBySprite = new Dictionary<ushort, List<int>>();
        for (var i = 0; i < tags.Count; i++)
        {
            var tag = tags[i];
            if (tag.Code != 1)
                continue;
            var id = tag.InsideSprite ? tag.SpriteId : (ushort)0;
            if (!showFrameBySprite.TryGetValue(id, out var list))
            {
                list = new List<int>();
                showFrameBySprite[id] = list;
            }
            list.Add(tag.Index);
        }
        var grouped = new Dictionary<ushort, Dictionary<string, int>>();
        for (var i = 0; i < frameLabels.Count; i++)
        {
            var fl = frameLabels[i];
            if (string.IsNullOrWhiteSpace(fl.Name))
                continue;
            var id = fl.InsideSprite ? fl.SpriteId : (ushort)0;
            var frame = 0;
            if (showFrameBySprite.TryGetValue(id, out var showFrames))
            {
                var idx = showFrames.BinarySearch(fl.TagIndex);
                frame = idx >= 0 ? idx : ~idx;
            }
            if (!grouped.TryGetValue(id, out var labels))
            {
                labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                grouped[id] = labels;
            }
            labels[fl.Name.Trim()] = frame;
        }
        foreach (var (id, labels) in grouped)
            readOnly[id] = labels;
        return readOnly;
    }

    public string? ShapeSvg(ushort characterId, ushort? ratio = null)
    {
        var key = (characterId, ratio ?? (ushort)0);
        if (_svg.TryGetValue(key, out var cached))
        {
            if (cached is null && ShouldFlagMorphFailure(IsMorph(characterId), ratio))
                MorphExportFailed = true;
            return cached;
        }
        var svg = TryShapeSvg(characterId) ?? TryMorphShapeSvg(characterId, key.Item2);
        if (svg is null && ShouldFlagMorphFailure(IsMorph(characterId), ratio))
            MorphExportFailed = true;
        _svg[key] = svg;
        return svg;
    }

    public bool MorphExportFailed { get; private set; }

    internal static bool ShouldFlagMorphFailure(bool isMorph, ushort? ratio) => ratio is not null && isMorph;

    private bool IsMorph(ushort characterId)
    {
        _morphs ??= _file.Characters().Where(c => c.Kind == SwfCharacterKind.Morph).Select(c => c.CharacterId).ToHashSet();
        return _morphs.Contains(characterId);
    }

    private string? TryShapeSvg(ushort characterId)
    {
        try { return _file.ShapeSvg(characterId); }
        catch (Exception) { return null; }
    }

    private string? TryMorphShapeSvg(ushort characterId, ushort ratio)
    {
        try { return _file.MorphShapeSvg(characterId, ratio)?.Replace("fill-rule=\"nonzero\"", "fill-rule=\"evenodd\"", StringComparison.Ordinal); }
        catch (Exception) { return null; }
    }

    public void Dispose() => _file.Dispose();

    public static SwfStage Read(byte[] bytes, SwfReadOptions? options = null)
    {
        var file = RadicleSwfGateway.OpenBytes(bytes);
        try
        {
            var layout = file.Layout();
            var rows = new Dictionary<string, SwfLayoutRowRecord>();
            if (layout.States.Count > 0)
                foreach (var r in layout.States[0].Rows)
                    rows[r.Path] = r;

            var root = new SwfNode("", "", 0, 0, true, null, new SwfMatrix(1, 0, 0, 1, 0, 0));
            var latest = new Dictionary<string, SwfNode>();
            var characters = new Dictionary<string, ushort>();
            var warnings = new List<string>();
            var instances = ReadInstances(file, options ?? SwfReadOptions.None, warnings);
            foreach (var n in instances)
            {
                characters[n.Path] = n.CharacterId;
                if (rows.TryGetValue(n.Path, out var row))
                {
                    n.Visible = row.Visible;
                    n.Text = row.Text;
                    if (row.Text is not null && row.HasRect && LocalBox(row) is { } box)
                        n.Bounds = box;
                }
                var slash = n.Path.LastIndexOf('/');
                var parent = slash > 0 && latest.TryGetValue(n.Path[..slash], out var p) ? p : root;
                parent.Children.Add(n);
                latest[n.Path] = n;
            }
            Sort(root);
            var frameLabels = ResolveFrameLabels(file.Tags, file.FrameLabels);
            var stage = new SwfStage(file, root, layout.Stage.Width, layout.Stage.Height, layout.FrameRate, characters, frameLabels) { Warnings = warnings };
            if (options?.UnnamedText == true)
                foreach (var n in instances.Where(i => i.Name.Length == 0 && !i.IsSprite))
                    if (stage.EditTexts().TryGetValue(n.CharacterId, out var edit))
                        (n.Text, n.Bounds) = (edit.Text, SwfEditTextMap.Box(edit.Bounds));
            return stage;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public SwfNode? ReadTemplate(SwfTemplate template)
    {
        try
        {
            ushort? character = template.CharacterId != 0
                ? template.CharacterId
                : template.Path is { } path
                    ? _characters.TryGetValue(path, out var found) ? found : null
                    : _file.Symbols.FirstOrDefault(s => s.Name == template.Symbol)?.TagId;
            if (character is null)
                return null;
            var edits = EditTexts();
            using var frames = _file.OpenFrames();
            for (var timeline = 0; timeline < frames.TimelineCount; timeline++)
            {
                var (id, frameCount) = frames.TimelineAt(timeline);
                if (id != character)
                    continue;
                if (template.Frame < 0 || template.Frame >= frameCount)
                    return null;
                return ReadTemplateTimeline(frames, timeline, frameCount, template, edits);
            }
            return null;
        }
        catch (Exception ex) when (RadicleSwfGateway.IsRadicleException(ex))
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    private Dictionary<ushort, SwfEditTextFields> EditTexts()
    {
        if (_edits is not null)
            return _edits;
        var edits = new Dictionary<ushort, SwfEditTextFields>();
        foreach (var character in _file.Characters())
            if (character.Kind == SwfCharacterKind.EditText)
                edits[character.CharacterId] = _file.EditTextFields(character.CharacterId);
        return _edits = edits;
    }

    private static SwfNode ReadTemplateTimeline(SwfFrameSet frames, int timeline, int frameCount, SwfTemplate template, IReadOnlyDictionary<ushort, SwfEditTextFields> edits)
    {
        var prefix = TemplatePrefix + template.Name;
        var root = new SwfNode(prefix, "tpl_" + template.Name, 0, 0, true, null, new SwfMatrix(1, 0, 0, 1, 0, 0)) { Visible = false };
        var latest = new Dictionary<string, SwfNode>();
        var instances = frames.Instances(timeline, template.Frame);
        var effectsAvailable = true;
        if (template.SelfFrames && frameCount > 1)
        {
            AddFrameGroups(frames, (timeline, frameCount), root, template.WithText ? edits : null, ref effectsAvailable, template.Omit);
            Sort(root);
            return root;
        }
        var timelines = template.Frames is null ? null : Timelines(frames);
        for (var i = 0; i < instances.Count; i++)
        {
            var ins = instances[i];
            var t = ins.Transform;
            var relative = ins.Path ?? "";
            if (template.Omit is { } omit && omit.Any(path => relative == path || relative.StartsWith(path + "/", StringComparison.Ordinal)))
                continue;
            if (template.Frames is { } open && open.Any(path => relative.StartsWith(path + "/", StringComparison.Ordinal)))
                continue;
            var node = new SwfNode(prefix + "/" + relative, ins.Name ?? "", ins.Depth, ins.CharacterId, ins.IsSprite, ins.HasClipDepth ? ins.ClipDepth : (ushort?)null,
                new SwfMatrix(t.ScaleX, t.RotateSkew0, t.RotateSkew1, t.ScaleY, t.TranslateX, t.TranslateY), ins.Ratio);
            if (ins.HasBounds)
                node.Bounds = (ins.Bounds.X, ins.Bounds.Y, ins.Bounds.Width, ins.Bounds.Height);
            if (template.WithText && !ins.IsSprite && edits.TryGetValue(ins.CharacterId, out var edit))
            {
                node.Text = edit.Text;
                node.Bounds = SwfEditTextMap.Box(edit.Bounds);
            }
            if (effectsAvailable)
                node.Effects = ReadEffects(frames, timeline, template.Frame, i, ref effectsAvailable);
            var slash = relative.LastIndexOf('/');
            var parent = slash > 0 && latest.TryGetValue(relative[..slash], out var p) ? p : root;
            parent.Children.Add(node);
            latest[relative] = node;
            if (timelines is not null && template.Frames!.Contains(relative) && timelines.TryGetValue(ins.CharacterId, out var inner))
                AddFrameGroups(frames, inner, node, template.WithText ? edits : null, ref effectsAvailable);
        }
        Sort(root);
        return root;
    }

    private static void AddFrameGroups(SwfFrameSet frames, (int Timeline, int Frames) inner, SwfNode owner, IReadOnlyDictionary<ushort, SwfEditTextFields>? edits, ref bool effectsAvailable, IReadOnlyList<string>? omit = null)
    {
        for (var frame = 0; frame < inner.Frames; frame++)
        {
            var name = FramePrefix + frame;
            var group = new SwfNode(owner.Path + "/" + name, name, frame, 0, true, null, new SwfMatrix(1, 0, 0, 1, 0, 0)) { Visible = false };
            owner.Children.Add(group);
            var latest = new Dictionary<string, SwfNode>();
            var instances = frames.Instances(inner.Timeline, frame);
            for (var i = 0; i < instances.Count; i++)
            {
                var ins = instances[i];
                var relative = ins.Path ?? "";
                if (omit is not null && omit.Any(path => relative == path || relative.StartsWith(path + "/", StringComparison.Ordinal)))
                    continue;
                var node = NodeOf(frames, inner.Timeline, frame, i, ins, group.Path + "/", ref effectsAvailable);
                if (edits is not null && !ins.IsSprite && edits.TryGetValue(ins.CharacterId, out var edit))
                {
                    node.Text = edit.Text;
                    node.Bounds = SwfEditTextMap.Box(edit.Bounds);
                }
                var slash = relative.LastIndexOf('/');
                var parent = slash > 0 && latest.TryGetValue(relative[..slash], out var p) ? p : group;
                parent.Children.Add(node);
                latest[relative] = node;
            }
        }
    }

    private static (double X, double Y, double W, double H)? LocalBox(SwfLayoutRowRecord row)
    {
        var w = row.WorldTransform;
        var det = w.ScaleX * w.ScaleY - w.RotateSkew0 * w.RotateSkew1;
        if (Math.Abs(det) < 1e-9)
            return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        var r = row.Rect;
        foreach (var (cx, cy) in new[] { (r.X, r.Y), (r.X + r.Width, r.Y), (r.X, r.Y + r.Height), (r.X + r.Width, r.Y + r.Height) })
        {
            var dx = cx - w.TranslateX;
            var dy = cy - w.TranslateY;
            var x = (w.ScaleY * dx - w.RotateSkew1 * dy) / det;
            var y = (-w.RotateSkew0 * dx + w.ScaleX * dy) / det;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
        }
        return (minX, minY, maxX - minX, maxY - minY);
    }

    private static void Sort(SwfNode n)
    {
        n.Children.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        foreach (var c in n.Children)
            Sort(c);
    }

    public static int ResolveRootFrame(int requested, int frameCount, ICollection<string>? warnings = null)
    {
        var max = Math.Max(0, frameCount - 1);
        if (requested >= 0 && requested < frameCount)
            return requested;
        var clamped = Math.Clamp(requested, 0, max);
        if (requested != 0 || frameCount > 0)
            warnings?.Add($"root frame {requested} out of range (0..{max}); using frame {clamped}");
        return clamped;
    }

    private static List<SwfNode> ReadInstances(SwfFile file, SwfReadOptions options, List<string> warnings)
    {
        var list = new List<SwfNode>();
        var effectsAvailable = true;
        using var frames = file.OpenFrames();
        var (_, frameCount) = frames.TimelineAt(0);
        var frame = ResolveRootFrame(options.Frame, frameCount, warnings);
        var instances = frames.Instances(0, frame);
        for (var i = 0; i < instances.Count; i++)
            list.Add(NodeOf(frames, 0, frame, i, instances[i], "", ref effectsAvailable));
        if (options.Settle)
            list = Settled(frames, list, ref effectsAvailable, warnings);
        foreach (var open in options.Open)
            OpenClip(frames, list, open, ref effectsAvailable, warnings);
        return list;
    }

    private static SwfNode NodeOf(SwfFrameSet frames, int timeline, int frame, int index, SwfFrameInstanceRecord ins, string prefix, ref bool effectsAvailable)
    {
        var t = ins.Transform;
        var node = new SwfNode(prefix + (ins.Path ?? ""), ins.Name ?? "", ins.Depth, ins.CharacterId, ins.IsSprite, ins.HasClipDepth ? ins.ClipDepth : (ushort?)null,
            new SwfMatrix(t.ScaleX, t.RotateSkew0, t.RotateSkew1, t.ScaleY, t.TranslateX, t.TranslateY), ins.Ratio);
        if (ins.HasBounds)
            node.Bounds = (ins.Bounds.X, ins.Bounds.Y, ins.Bounds.Width, ins.Bounds.Height);
        if (effectsAvailable)
            node.Effects = ReadEffects(frames, timeline, frame, index, ref effectsAvailable);
        return node;
    }

    private static Dictionary<ushort, (int Timeline, int Frames)> Timelines(SwfFrameSet frames)
    {
        var map = new Dictionary<ushort, (int, int)>();
        for (var i = 0; i < frames.TimelineCount; i++)
        {
            var (id, count) = frames.TimelineAt(i);
            if (id != 0)
                map[id] = (i, count);
        }
        return map;
    }

    private static List<SwfNode> Settled(SwfFrameSet frames, List<SwfNode> frame0, ref bool effectsAvailable, List<string> warnings)
    {
        var timelines = Timelines(frames);
        var result = new List<SwfNode>();
        string? skip = null;
        var settled = false;
        foreach (var n in frame0)
        {
            if (skip is not null && n.Path.StartsWith(skip, StringComparison.Ordinal))
                continue;
            result.Add(n);
            if (!n.IsSprite || n.Path.Contains('/') || n.Effects.HasColor || !timelines.TryGetValue(n.CharacterId, out var tl) || tl.Frames < 2)
                continue;
            skip = n.Path + "/";
            settled = true;
            var last = tl.Frames - 1;
            var inside = frames.Instances(tl.Timeline, last);
            for (var i = 0; i < inside.Count; i++)
                result.Add(NodeOf(frames, tl.Timeline, last, i, inside[i], skip, ref effectsAvailable));
        }
        if (!settled)
            warnings.Add("Settle found no root sprite with its own timeline; the intro state stays");
        return result;
    }

    private static void OpenClip(SwfFrameSet frames, List<SwfNode> list, string path, ref bool effectsAvailable, List<string> warnings)
    {
        var at = list.FindIndex(n => n.Path == path);
        if (at < 0 || !effectsAvailable || !Timelines(frames).TryGetValue(list[at].CharacterId, out var tl))
        {
            warnings.Add($"OpenClip {path}: clip, effects or timeline missing; the clip keeps its frame-0 alpha");
            return;
        }
        var inside = frames.Instances(tl.Timeline, 0);
        var prefix = path + "/";
        var span = new List<SwfNode>();
        for (var i = at + 1; i < list.Count && list[i].Path.StartsWith(prefix, StringComparison.Ordinal); i++)
            span.Add(list[i]);
        if (span.Count != inside.Count)
        {
            warnings.Add($"OpenClip {path}: {span.Count} read nodes against {inside.Count} timeline instances; the clip keeps its frame-0 alpha");
            return;
        }
        list[at].Effects = SwfEffects.None;
        for (var i = 0; i < span.Count; i++)
            span[i].Effects = ReadEffects(frames, tl.Timeline, 0, i, ref effectsAvailable);
    }

    private static SwfEffects ReadEffects(SwfFrameSet frames, int timeline, int frame, int index, ref bool available)
    {
        try
        {
            var fx = frames.InstanceEffects(timeline, frame, index);
            var filters = new List<SwfFilter>();
            for (var f = 0; f < fx.FilterCount; f++)
            {
                try
                {
                    var ff = frames.InstanceFilter(timeline, frame, index, f);
                    filters.Add(new SwfFilter(ff.Id, ff.Inner, ff.Knockout, ff.Passes, ff.Color, ff.BlurX, ff.BlurY, ff.Angle, ff.Distance, ff.Strength));
                }
                catch (Exception ex) when (RadicleSwfGateway.IsRadicleException(ex))
                {
                    continue;
                }
            }
            return new SwfEffects(fx.HasColorTransform, fx.ColorMultiply.ToArray(), fx.ColorAdd.ToArray(), fx.HasBlendMode ? fx.BlendMode : null, filters);
        }
        catch (Exception ex) when (RadicleSwfGateway.IsRadicleException(ex))
        {
            return SwfEffects.None;
        }
        catch (EntryPointNotFoundException)
        {
            available = false;
            return SwfEffects.None;
        }
    }

    public static string PlainText(SwfLayoutTextRecord? t)
    {
        if (t is null)
            return "";
        var s = t.Html ? Regex.Replace(t.Text, "<[^>]+>", "") : t.Text;
        return s.Replace("&apos;", "'").Replace("&quot;", "\"").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
    }
}

public static class SwfEditTextMap
{
    public const double TwipsPerPixel = 20;

    public static (double X, double Y, double W, double H) Box(SwfRectRecord rect) =>
        (rect.XMin / TwipsPerPixel, rect.YMin / TwipsPerPixel, (rect.XMax - rect.XMin) / TwipsPerPixel, (rect.YMax - rect.YMin) / TwipsPerPixel);
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
public static class SwfTextScale
{
    public const double Factor = 1.0;

    public static int Px(double fontHeight) => (int)Math.Round(fontHeight * Factor);
}
}
