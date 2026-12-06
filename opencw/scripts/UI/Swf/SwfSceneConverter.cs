using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;

using ArtCache = System.Collections.Generic.Dictionary<(ushort Id, ushort Ratio), (Godot.Texture2D? Tex, Godot.Vector2 Origin)>;

namespace OpenCommonwealth.UI.Swf
{

public static class SwfSceneConverter
{
    public const string PathMeta = "swf_path";
    public const string VisibleMeta = "swf_visible";
    public const string TransformMeta = "swf_xform";
    public const string StageMeta = "swf_stage";
    public const string RateMeta = "swf_rate";
    public const string FontClassMeta = "swf_fontclass";
    internal const float Oversample = 2f;
    private static readonly Regex ViewBox = new(@"viewBox\s*=\s*""\s*(-?[\d.eE+-]+)[ ,]+(-?[\d.eE+-]+)", RegexOptions.Compiled);

    // Constraint: the converted scene embeds game art; it is only written to the user's own cache folder, never to the repo.
    public static PackedScene? Convert(SwfStage stage, IEnumerable<SwfTemplate>? templates, out bool complete)
    {
        complete = true;
        var root = new Node2D { Name = "Stage" };
        try
        {
            root.SetMeta(StageMeta, new Vector2((float)stage.Width, (float)stage.Height));
            root.SetMeta(RateMeta, stage.FrameRate);
            var textures = new ArtCache();
            Build(stage, stage.Root, root, root, textures, SwfEffects.None);
            foreach (var template in templates ?? Array.Empty<SwfTemplate>())
            {
                if (stage.ReadTemplate(template) is { } tree)
                    BuildNode(stage, tree, root, root, textures, SwfEffects.None);
                else
                    complete = false;
            }
            if (stage.MorphExportFailed)
                complete = false;
            if (!textures.Values.Any(t => t.Tex is not null))
                return null;
            var packed = new PackedScene();
            return packed.Pack(root) == Error.Ok ? packed : null;
        }
        finally
        {
            root.Free();
        }
    }

    public const string WrapBoxMeta = "swf_wrap_box";

    // Constraint: bump SwfConversionCache.ConverterVersion whenever the converter output changes; the stamp ties the cache to the source archive and loose mods.
    public static string CachePath(string entry, string stamp, IEnumerable<SwfTemplate>? templates = null) =>
        SwfConversionCache.Path(entry, SwfConversionCache.ConverterVersion, OpenCommonwealth.Services.Papyrus.RadiclePin.Commit, stamp + SwfMovieSource.LooseKey(entry, SwfFontCatalog.FontMovie), TemplateKey(templates));

    private static string TemplateKey(IEnumerable<SwfTemplate>? templates)
    {
        var list = templates?.ToList();
        if (list is null || list.Count == 0)
            return "";
        var text = string.Join("|", list.Select(t => $"{t.Name}:{t.Symbol}:{t.Path}:{t.Frame}:{t.CharacterId}:{string.Join(",", t.Omit ?? [])}" + (t.WithText ? ":text" : "") + (t.Frames is { } open ? ":frames=" + string.Join(",", open) : "")));
        return "-" + System.Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..10];
    }

    private static readonly Dictionary<string, PackedScene> Incomplete = new();

    public static PackedScene? LoadOrConvert(string entry, string stamp, Func<SwfStage?> open, IEnumerable<SwfTemplate>? templates = null)
    {
        var list = (templates ?? SwfMovieSource.Templates(entry)).ToList();
        var path = CachePath(entry, stamp, list);
        if (ResourceLoader.Exists(path) && ResourceLoader.Load<PackedScene>(path) is { } cached)
            return cached;
        if (Incomplete.TryGetValue(path, out var kept))
            return kept;
        using var stage = open();
        if (stage is null || Convert(stage, list, out var complete) is not { } scene)
            return null;
        var failure = SwfIntegrity.Failure(entry, SwfFontCatalog.FontsError);
        if (!complete || stage.Warnings.Count > 0 || failure is not null)
        {
            GD.PushWarning((failure ?? "SWF templates missing or read incomplete") + ", scene not cached: " + path);
            Incomplete[path] = scene;
            return scene;
        }
        if (!SwfCacheWrite.Try(() =>
            {
                DirAccess.MakeDirRecursiveAbsolute("user://swf-cache");
                return ResourceSaver.Save(scene, path, ResourceSaver.SaverFlags.Compress) == Error.Ok;
            }, e => GD.PushWarning("SWF cache write threw " + e.GetType().Name + ": " + e.Message)))
            GD.PushWarning("SWF cache save failed: " + path);
        return scene;
    }

    private static void Build(SwfStage stage, SwfNode parent, Node2D host, Node2D owner, ArtCache textures, SwfEffects above)
    {
        var clipped = new HashSet<SwfNode>();
        foreach (var n in parent.Children)
        {
            if (clipped.Contains(n))
                continue;
            if (n.IsMask)
            {
                var masked = SwfNode.MaskedBy(n, parent.Children);
                if (AddMask(stage, n, host, owner, textures, out var content))
                {
                    foreach (var m in masked)
                    {
                        clipped.Add(m);
                        if (!m.IsMask)
                            BuildNode(stage, m, content!, owner, textures, above);
                    }
                }
                continue;
            }
            BuildNode(stage, n, host, owner, textures, above);
        }
    }

    private static void BuildNode(SwfStage stage, SwfNode n, Node2D host, Node2D owner, ArtCache textures, SwfEffects above)
    {
        var t = ToTransform(n.Local);
        var node = new Node2D { Name = n.Name.Length > 0 ? n.Name : "i" + n.Depth, Transform = t, Visible = n.Visible };
        node.SetMeta(PathMeta, n.Path);
        node.SetMeta(VisibleMeta, n.Visible);
        node.SetMeta(TransformMeta, t);
        host.AddChild(node);
        node.Owner = owner;
        var effects = n.Effects.Inherit(above);
        if (n.Text is not null)
            AddText(n, node, owner, effects);
        else if (!n.IsSprite)
            AddShape(stage, n, node, owner, textures, effects);
        Build(stage, n, node, owner, textures, n.IsSprite ? effects : above);
    }

    // Constraint: Godot clips children to the clipping node's own draw, so the mask art is the Sprite2D itself (drawn as mask only) and the masked siblings sit under a child that undoes its transform.
    private static bool AddMask(SwfStage stage, SwfNode mask, Node2D host, Node2D owner, ArtCache textures, out Node2D? content)
    {
        content = null;
        if (mask.IsSprite || mask.Text is not null)
            return false;
        var art = ArtOf(stage, mask.CharacterId, mask.Ratio, textures);
        var scale = 1f / Oversample;
        var world = ToTransform(mask.Local) * new Transform2D(new Vector2(scale, 0), new Vector2(0, scale), art.Origin);
        if (art.Tex is null || Math.Abs(world.Determinant()) < 1e-9f)
            return false;
        var clip = new Sprite2D { Name = "Mask" + mask.Depth, Texture = art.Tex, Centered = false, Transform = world, ClipChildren = CanvasItem.ClipChildrenMode.Only };
        host.AddChild(clip);
        clip.Owner = owner;
        content = new Node2D { Name = "Masked", Transform = world.AffineInverse() };
        clip.AddChild(content);
        content.Owner = owner;
        return true;
    }

    private static void AddShape(SwfStage stage, SwfNode n, Node2D node, Node2D owner, ArtCache textures, SwfEffects effects)
    {
        var t = ArtOf(stage, n.CharacterId, n.Ratio, textures);
        if (t.Tex is null)
            return;
        var sprite = new Sprite2D { Name = "Art", Texture = t.Tex, Centered = false, Position = t.Origin, Scale = new Vector2(1f / Oversample, 1f / Oversample) };
        foreach (var filter in effects.Filters)
            if (!filter.Inner && !filter.Knockout && (filter.Id == SwfFilter.DropShadow || filter.Id == SwfFilter.Glow))
                AddFilterCopy(sprite, filter, node, owner, effects);
        node.AddChild(sprite);
        sprite.Owner = owner;
        ApplyEffects(sprite, effects);
    }

    private static (Texture2D? Tex, Vector2 Origin) ArtOf(SwfStage stage, ushort characterId, ushort? ratio, ArtCache textures)
    {
        var key = (characterId, ratio ?? (ushort)0);
        if (!textures.TryGetValue(key, out var t))
        {
            t = Rasterize(stage.ShapeSvg(characterId, ratio));
            textures[key] = t;
        }
        return t;
    }

    // Constraint: a tinted, offset copy stands in for drop shadow and glow; blur is not reproduced.
    private static void AddFilterCopy(Sprite2D art, SwfFilter filter, Node2D node, Node2D owner, SwfEffects effects)
    {
        var argb = filter.Color;
        var alpha = Math.Min(1f, ((argb >> 24) & 0xFF) / 255f * (float)filter.Strength) * effects.Tint.A;
        var copy = new Sprite2D
        {
            Name = filter.Id == SwfFilter.Glow ? "Glow" : "Shadow",
            Texture = art.Texture,
            Centered = false,
            Scale = art.Scale,
            Position = art.Position + (filter.Id == SwfFilter.DropShadow
                ? new Vector2((float)(Math.Cos(filter.Angle) * filter.Distance), (float)(Math.Sin(filter.Angle) * filter.Distance))
                : Vector2.Zero),
            Material = FilterMaterial(new Color(((argb >> 16) & 0xFF) / 255f, ((argb >> 8) & 0xFF) / 255f, (argb & 0xFF) / 255f, alpha)),
        };
        node.AddChild(copy);
        copy.Owner = owner;
    }

    private static ShaderMaterial FilterMaterial(Color tint)
    {
        var shader = new Shader { Code = "shader_type canvas_item;\nuniform vec4 tint;\nvoid fragment() { COLOR = vec4(tint.rgb, COLOR.a * tint.a); }" };
        var material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("tint", tint);
        return material;
    }

    private static void ApplyEffects(CanvasItem item, SwfEffects fx)
    {
        if (fx.HasTint)
        {
            var (r, g, b, a) = fx.Tint;
            item.SelfModulate = new Color(r, g, b, a);
        }
        if (fx.HasOffset)
        {
            var (r, g, b, _) = fx.Offset;
            var mode = fx.Blend switch { SwfBlend.Add => "blend_add", SwfBlend.Sub => "blend_sub", SwfBlend.Mul => "blend_mul", _ => "blend_mix" };
            var shader = new Shader { Code = "shader_type canvas_item;\nrender_mode " + mode + ";\nuniform vec3 add;\nvoid fragment() { COLOR.rgb = clamp(COLOR.rgb + add, 0.0, 1.0); }" };
            var material = new ShaderMaterial { Shader = shader };
            material.SetShaderParameter("add", new Vector3(r, g, b));
            item.Material = material;
        }
        else if (fx.Blend != SwfBlend.Mix)
        {
            var mode = fx.Blend switch { SwfBlend.Add => CanvasItemMaterial.BlendModeEnum.Add, SwfBlend.Sub => CanvasItemMaterial.BlendModeEnum.Sub, _ => CanvasItemMaterial.BlendModeEnum.Mul };
            item.Material = new CanvasItemMaterial { BlendMode = mode };
        }
    }

    internal static (Texture2D? Tex, Vector2 Origin) Rasterize(string? svg)
    {
        if (svg is null)
            return (null, default);
        var image = new Image();
        if (image.LoadSvgFromString(svg, Oversample) != Error.Ok || image.IsEmpty())
            return (null, default);
        var m = ViewBox.Match(svg);
        var origin = m.Success
            && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ox)
            && float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var oy)
            ? new Vector2(ox, oy)
            : default;
        return (ImageTexture.CreateFromImage(image), origin);
    }

    private static void AddText(SwfNode n, Node2D node, Node2D owner, SwfEffects effects)
    {
        var t = n.Text!;
        var argb = t.Color ?? 0xFFFFFFFFu;
        var color = new Color(((argb >> 16) & 0xFF) / 255f, ((argb >> 8) & 0xFF) / 255f, (argb & 0xFF) / 255f, 1f);
        var label = MakeLabel(SwfBindings.Clean(SwfStage.PlainText(t)), SwfTextScale.Px(t.FontHeight ?? 20), color);
        label.Name = "Text";
        label.SetMeta(FontClassMeta, t.FontClass ?? "");
        var (x, y, w, h) = n.Bounds ?? (0, 0, 200, 30);
        label.Position = new Vector2((float)x, (float)y);
        label.Size = new Vector2((float)w, (float)h);
        label.ClipText = true;
        if (t.Multiline && t.WordWrap)
        {
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SetMeta(WrapBoxMeta, new Vector2((float)w, (float)h));
        }
        label.HorizontalAlignment = t.Align switch { 1 => HorizontalAlignment.Right, 2 => HorizontalAlignment.Center, _ => HorizontalAlignment.Left };
        node.AddChild(label);
        label.Owner = owner;
        ApplyEffects(label, effects);
        if (effects.Filters.FirstOrDefault(f => f.Id == SwfFilter.DropShadow && !f.Inner) is { Strength: > 0 } shadow)
        {
            label.AddThemeColorOverride("font_shadow_color", new Color(((shadow.Color >> 16) & 0xFF) / 255f, ((shadow.Color >> 8) & 0xFF) / 255f, (shadow.Color & 0xFF) / 255f, Math.Min(1f, ((shadow.Color >> 24) & 0xFF) / 255f * (float)shadow.Strength)));
            label.AddThemeConstantOverride("shadow_offset_x", (int)Math.Round(Math.Cos(shadow.Angle) * shadow.Distance, MidpointRounding.AwayFromZero));
            label.AddThemeConstantOverride("shadow_offset_y", (int)Math.Round(Math.Sin(shadow.Angle) * shadow.Distance, MidpointRounding.AwayFromZero));
        }
    }

    public static Label MakeLabel(string text, int size, Color color)
    {
        var label = new Label { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, VerticalAlignment = VerticalAlignment.Top };
        label.AddThemeFontSizeOverride("font_size", Math.Max(6, size));
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static Transform2D ToTransform(SwfMatrix m) =>
        new(new Vector2((float)m.A, (float)m.B), new Vector2((float)m.C, (float)m.D), new Vector2((float)m.Tx, (float)m.Ty));
}
}

namespace OpenCommonwealth.UI.Swf
{
using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using System;
using System.Collections.Generic;
using System.Linq;


public static class SwfFontCatalog
{
    public const string FontMovie = "Interface/fonts_en.swf";

    private static readonly Dictionary<string, Font?> Cache = new();
    private static bool _fontsOk;

    private static string? CheckFonts()
    {
        try
        {
            return SwfMovieSource.Decode(FontMovie, new GlyphFontCheck()) is null ? SwfIntegrity.FontsMissing : null;
        }
        catch (Exception e)
        {
            return SwfIntegrity.DecodeFailed(e);
        }
    }

    private static ISwfFontSource? _source;
    private static bool _opened;

    public static string? FontsError
    {
        get
        {
            if (_fontsOk)
                return null;
            var error = CheckFonts();
            _fontsOk = error is null;
            return error;
        }
    }

    public static ISwfFontSource? Source
    {
        get
        {
            if (!_opened)
            {
                _opened = true;
                _source ??= Open();
            }
            return _source;
        }
        set
        {
            _opened = true;
            _source = value;
            Cache.Clear();
        }
    }

    public static Font? Exported(string fontClass, bool heavy)
    {
        var key = fontClass + "|" + heavy;
        if (Cache.TryGetValue(key, out var hit))
            return hit;
        Font? font = null;
        if (SwfFontResolver.Ttf(Source, fontClass, heavy) is { } ttf)
        {
            var file = new FontFile { Data = ttf };
            if (file.HasChar('A'))
            {
                file.Fallbacks = new Godot.Collections.Array<Font> { ThemeDB.FallbackFont };
                font = file;
            }
        }
        return Cache[key] = font;
    }
    private static ISwfFontSource? Open()
    {
        try
        {
            if (!ReflectedFontSource.BindingHasTtf)
                return null;
            return SwfMovieSource.Decode(FontMovie, new FontSourceDecoder());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class GlyphFontCheck : ISwfDecoder<string>
    {
        public string Decode(byte[] bytes)
        {
            using var file = SwfFile.FromBytes(bytes);
            return file.Layout().Fonts.Any(f => f.Codes is { Count: > 0 }) ? "ok" : throw new System.IO.InvalidDataException("no glyph fonts");
        }
    }

    private sealed class FontSourceDecoder : ISwfDecoder<ISwfFontSource>
    {
        public ISwfFontSource Decode(byte[] bytes) => ReflectedFontSource.For(SwfFile.FromBytes(bytes));
    }
}
}

namespace OpenCommonwealth.UI.Swf
{
using Godot;
using Radicle.Interop;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;


public static class SwfGlyphs
{
    public const double ButtonSize = 20;

    private static readonly Dictionary<(string, char), (SwfGlyphArt Art, Texture2D Tex, Vector2 Origin)?> Cache = new();

    private static readonly string[] FontClasses = ["$Controller_Buttons", "$Controller_Buttons_inverted"];

    private static bool _warmed;

    public static (SwfGlyphArt Art, Texture2D Tex, Vector2 Origin)? Get(string fontClass, char code)
    {
        if (!_warmed)
        {
            _warmed = true;
            Warm();
        }
        return Cache.TryGetValue((fontClass, code), out var hit) ? hit : null;
    }
    private static void Warm()
    {
        foreach (var movie in SwfFontOutlines.FontMovies)
        {
            try
            {
                if (SwfMovieSource.OpenBytes(movie) is not { } bytes)
                    continue;
                using var file = SwfFile.FromBytes(bytes);
                var fonts = ReflectedFontSource.For(file);
                foreach (var fontClass in FontClasses)
                    foreach (var code in DialogueArt.AllGlyphs.Concat(SwfHintBars.PadGlyphs))
                    {
                        if (Cache.ContainsKey((fontClass, code)) || SwfFontOutlines.Read(file, fontClass, code, ButtonSize, fonts) is not { } art)
                            continue;
                        var (tex, origin) = SwfSceneConverter.Rasterize(art.Svg);
                        if (tex is not null)
                            Cache[(fontClass, code)] = (art, tex, origin);
                    }
            }
            catch (Exception)
            {
            }
        }
    }
}
}
