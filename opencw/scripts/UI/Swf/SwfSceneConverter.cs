using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

using RadiclePin = OpenCommonwealth.Services.Papyrus.RadiclePin;
using ArtCache = System.Collections.Generic.Dictionary<(ushort CharacterId, ushort Ratio, bool Unpadded, int ScaleKey), (Godot.Texture2D? Tex, Godot.Vector2 Offset, Godot.Vector2 UnpaddedSize, float Pad)>;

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
    public const string ArtSizeMeta = "swf_art_size";
    public const string ArtPadMeta = "swf_art_pad";
    public const string ShadowMeta = "swf_shadow";
    public const float DefaultMargin = 2f;
    private static readonly HashSet<string> DropShadowHolders = new(StringComparer.Ordinal)
    {
        "FilterHolder_mc",
        "FadeHolder_mc",
        "LeftMeters_mc",
        "RightMeters_mc",
        "BottomCenterGroup_mc",
        "CenterGroup_mc",
        "TopCenterGroup_mc",
        "TopRightGroup_mc",
        "HUDNotificationsGroup_mc",
        "FloatingQuestMarkerBase",
    };
    private sealed record Pass(SwfStage Stage, Node2D Owner, ArtCache Textures, Dictionary<string, (SwfEffects Effects, Transform2D World)> Contexts);

    private static Shader? _filterTintShader;
    private const float StretchedShapeScaleThreshold = 4f;
    internal const float Oversample = 2f;
    private static readonly SwfFilter FilterHolderDropShadow = new(SwfFilter.DropShadow, false, false, 1, 0xD8000000u, 2, 2, Math.PI / 4.0, 2.0, 1.0);

    // Constraint: the converted scene embeds game art; it is only written to the user's own cache folder, never to the repo.
    public static PackedScene? Convert(SwfStage stage, IEnumerable<SwfTemplate>? templates, out bool complete)
    {
        complete = true;
        var root = new Node2D { Name = "Stage" };
        try
        {
            root.SetMeta(StageMeta, new Vector2((float)stage.Width, (float)stage.Height));
            root.SetMeta(RateMeta, stage.FrameRate);
            AttachFrameLabelsMeta(root, stage.FrameLabelsFor(0));
            var textures = new ArtCache();
            var contextByPath = new Dictionary<string, (SwfEffects Effects, Transform2D World)>(StringComparer.Ordinal);
            var pass = new Pass(stage, root, textures, contextByPath);
            Build(pass, stage.Root, root, SwfEffects.None, Transform2D.Identity);
            bool stageHasShadowHolders = HasShadowHolder(stage.Root);
            foreach (var template in templates ?? Array.Empty<SwfTemplate>())
            {
                if (stage.ReadTemplate(template) is { } tree)
                {
                    var inherited = template.Path is { Length: > 0 } p && contextByPath.TryGetValue(p, out var ctx)
                        ? ctx
                        : (Effects: stageHasShadowHolders ? SwfEffects.None with { Filters = new[] { FilterHolderDropShadow } } : SwfEffects.None, World: Transform2D.Identity);
                    BuildNode(pass, tree, root, inherited.Effects, inherited.World);
                }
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
        SwfConversionCache.Path(entry, SwfConversionCache.ConverterVersion, RadiclePin.Commit, stamp + SwfMovieSource.LooseKey(entry, SwfFontCatalog.FontMovie), TemplateKey(templates));

    private static string TemplateKey(IEnumerable<SwfTemplate>? templates)
    {
        var list = templates?.ToList();
        if (list is null || list.Count == 0)
            return "";
        var text = string.Join("|", list.Select(t => $"{t.Name}:{t.Symbol}:{t.Path}:{t.Frame}:{t.CharacterId}:{string.Join(",", t.Omit ?? [])}" + (t.WithText ? ":text" : "") + (t.Frames is { } open ? ":frames=" + string.Join(",", open) : "")));
        return "-" + System.Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..10];
    }

    private static readonly Dictionary<string, PackedScene> IncompleteScenes = new();

    public static PackedScene? LoadOrConvert(string entry, string stamp, Func<SwfStage?> open, IEnumerable<SwfTemplate>? templates = null)
    {
        var list = (templates ?? SwfMovieSource.Templates(entry)).ToList();
        var path = CachePath(entry, stamp, list);
        if (ResourceLoader.Exists(path) && ResourceLoader.Load<PackedScene>(path) is { } cached)
            return cached;
        if (IncompleteScenes.TryGetValue(path, out var kept))
            return kept;
        using var stage = open();
        if (stage is null || Convert(stage, list, out var complete) is not { } scene)
            return null;
        var failure = SwfIntegrity.Failure(entry, SwfFontCatalog.FontsError);
        if (!complete || stage.Warnings.Count > 0 || failure is not null)
        {
            GD.PushWarning((failure ?? "SWF templates missing or read incomplete") + ", scene not cached: " + path);
            IncompleteScenes[path] = scene;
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

    private static void Build(Pass pass, SwfNode parent, Node2D host, SwfEffects above, Transform2D world)
    {
        var clipped = new HashSet<SwfNode>();
        foreach (var n in parent.Children)
        {
            if (clipped.Contains(n))
                continue;
            if (n.IsMask)
            {
                var masked = SwfNode.MaskedBy(n, parent.Children);
                if (AddMask(pass, n, host, out var content))
                {
                    foreach (var m in masked)
                    {
                        clipped.Add(m);
                        if (!m.IsMask)
                            BuildNode(pass, m, content!, above, world);
                    }
                }
                continue;
            }
            BuildNode(pass, n, host, above, world);
        }
    }

    private static void BuildNode(Pass pass, SwfNode n, Node2D host, SwfEffects above, Transform2D parentWorld)
    {
        var t = ToTransform(n.Local);
        var node = new Node2D { Name = n.Name.Length > 0 ? n.Name : "i" + n.Depth, Transform = t, Visible = n.Visible };
        node.SetMeta(PathMeta, n.Path);
        node.SetMeta(VisibleMeta, n.Visible);
        node.SetMeta(TransformMeta, t);
        if (n.IsSprite && n.CharacterId != 0)
            AttachFrameLabelsMeta(node, pass.Stage.FrameLabelsFor(n.CharacterId));
        host.AddChild(node);
        node.Owner = pass.Owner;
        var ownEffects = DropShadowHolders.Contains(n.Name) && n.Effects.Filters.Count == 0
            ? n.Effects with { Filters = new[] { FilterHolderDropShadow } }
            : n.Effects;
        var effects = ownEffects.Inherit(above);
        // Lift the filter-introducing subtree (and filtered template roots) to ZIndex 2 so ZIndex -1 filter copies
        // sit at Z=1: behind all art/text inside the subtree (Z=2) while staying in front of unfiltered Z=0 backgrounds.
        bool isTemplateRoot = n.Path.StartsWith(SwfStage.TemplatePrefix, StringComparison.Ordinal)
            && n.Path.IndexOf('/', SwfStage.TemplatePrefix.Length) < 0;
        if ((above.Filters.Count == 0 && ownEffects.Filters.Count > 0) || (isTemplateRoot && effects.Filters.Count > 0))
            node.ZIndex = 2;
        var nodeWorld = parentWorld * t;
        if (n.Path.Length > 0 && !n.Path.StartsWith(SwfStage.TemplatePrefix, StringComparison.Ordinal))
            pass.Contexts[n.Path] = (effects, nodeWorld);
        if (n.IsSprite && ShadowVector(effects) is { } shadowVec)
            node.SetMeta(ShadowMeta, shadowVec);
        if (n.Text is not null)
            AddText(n, node, pass.Owner, effects);
        else if (!n.IsSprite)
            AddShape(pass, n, node, effects, nodeWorld);
        Build(pass, n, node, n.IsSprite ? effects : above, nodeWorld);
    }

    private static void AttachFrameLabelsMeta(Node2D node, IReadOnlyDictionary<string, int>? labels)
    {
        if (labels is null || labels.Count == 0)
            return;
        var map = new Godot.Collections.Dictionary();
        foreach (var (name, frame) in labels)
            map[name] = frame;
        node.SetMeta(SwfStageGfxDriver.FrameLabelsMeta, map);
    }

    private static Vector3? ShadowVector(SwfEffects effects)
    {
        if (effects.Filters.FirstOrDefault(f => f.IsDropShadow && !f.Inner && !f.Knockout) is not { Strength: > 0 } shadow)
            return null;
        var alpha = Math.Min(1f, ((shadow.Color >> 24) & 0xFF) / 255f * (float)shadow.Strength);
        return new Vector3((float)(Math.Cos(shadow.Angle) * shadow.Distance), (float)(Math.Sin(shadow.Angle) * shadow.Distance), alpha);
    }

    // Constraint: Godot clips children to the clipping node's own draw, so the mask art is the Sprite2D itself (drawn as mask only) and the masked siblings sit under a child that undoes its transform.
    private static bool AddMask(Pass pass, SwfNode mask, Node2D host, out Node2D? content)
    {
        content = null;
        if (mask.IsSprite || mask.Text is not null)
            return false;
        var art = ArtOf(pass.Stage, mask.CharacterId, mask.Ratio, false, pass.Textures);
        var scale = 1f / Oversample;
        var world = ToTransform(mask.Local) * new Transform2D(new Vector2(scale, 0), new Vector2(0, scale), art.Offset);
        if (art.Tex is null || Math.Abs(world.Determinant()) < 1e-9f)
            return false;
        var clip = new Sprite2D { Name = "Mask" + mask.Depth, Texture = art.Tex, Centered = false, Transform = world, ClipChildren = CanvasItem.ClipChildrenMode.Only };
        host.AddChild(clip);
        clip.Owner = pass.Owner;
        content = new Node2D { Name = "Masked", Transform = world.AffineInverse() };
        clip.AddChild(content);
        content.Owner = pass.Owner;
        return true;
    }

    private static void AddShape(Pass pass, SwfNode n, Node2D node, SwfEffects effects, Transform2D world)
    {
        var (art, pos, spriteScale, isSharp) = ResolveShapeArt(pass.Stage, n, pass.Textures, world);
        if (art.Tex is null)
            return;
        var sprite = new Sprite2D { Name = "Art", Texture = art.Tex, Centered = false, Position = pos, Scale = spriteScale, TextureFilter = isSharp ? CanvasItem.TextureFilterEnum.Nearest : CanvasItem.TextureFilterEnum.LinearWithMipmapsAnisotropic };
        if (art.Pad > 0f && art.UnpaddedSize.X > 0f && art.UnpaddedSize.Y > 0f)
        {
            sprite.SetMeta(ArtSizeMeta, art.UnpaddedSize);
            sprite.SetMeta(ArtPadMeta, art.Pad);
        }
        bool isDarkTint = effects.HasTint && (effects.Tint.R + effects.Tint.G + effects.Tint.B) <= 0.05f;
        if (!isDarkTint)
            foreach (var filter in effects.Filters)
                if (!filter.Inner && !filter.Knockout && (filter.IsDropShadow || filter.IsGlow))
                    AddFilterCopy(sprite, filter, node, pass.Owner, effects, world);
        node.AddChild(sprite);
        sprite.Owner = pass.Owner;
        ApplyEffects(sprite, effects);
    }

    private static ((Texture2D? Tex, Vector2 Offset, Vector2 UnpaddedSize, float Pad) Art, Vector2 Pos, Vector2 Scale, bool IsSharp) ResolveShapeArt(SwfStage stage, SwfNode n, ArtCache textures, Transform2D world)
    {
        string? svg = stage.ShapeSvg(n.CharacterId, n.Ratio);
        float sx = MathF.Max(0.001f, (float)world.X.Length());
        float sy = MathF.Max(0.001f, (float)world.Y.Length());
        bool isRotated = MathF.Abs((float)world.X.Y) > 1e-3f || MathF.Abs((float)world.Y.X) > 1e-3f;
        bool isSharp = !isRotated && (MathF.Max(sx, sy) >= StretchedShapeScaleThreshold || IsStraightLineSvg(svg));
        var rescaledSvg = "";
        var rescaled = false;
        if (!isRotated && svg is not null)
            rescaledSvg = Radicle.Interop.SwfFile.RescaleStrokedSvg(svg, sx, sy, out rescaled);
        var art = rescaled
            ? ArtOfRescaled(n.CharacterId, n.Ratio, isSharp, sx, sy, rescaledSvg, textures)
            : ArtOf(stage, n.CharacterId, n.Ratio, isSharp, textures);
        var pos = rescaled ? new Vector2(art.Offset.X / sx, art.Offset.Y / sy) : art.Offset;
        var scale = rescaled ? new Vector2(1f / (Oversample * sx), 1f / (Oversample * sy)) : new Vector2(1f / Oversample, 1f / Oversample);
        return (art, pos, scale, isSharp);
    }

    private static bool IsStraightLineSvg(string? svg)
    {
        if (svg is null)
            return false;
        int dStart = svg.IndexOf(" d=\"", StringComparison.Ordinal);
        if (dStart < 0)
            return false;
        while (dStart >= 0)
        {
            int content = dStart + 4;
            int dEnd = svg.IndexOf('"', content);
            if (dEnd < 0)
                return false;
            var span = svg.AsSpan(content, dEnd - content);
            if (span.IndexOfAny("QqCcAa") >= 0)
                return false;
            dStart = svg.IndexOf(" d=\"", dEnd + 1, StringComparison.Ordinal);
        }
        return true;
    }

    private static (Texture2D? Tex, Vector2 Offset, Vector2 UnpaddedSize, float Pad) ArtOf(SwfStage stage, ushort characterId, ushort? ratio, bool unpadded, ArtCache textures)
    {
        var key = (characterId, ratio ?? (ushort)0, unpadded, 0);
        if (!textures.TryGetValue(key, out var t))
        {
            t = RasterizePadded(stage.ShapeSvg(characterId, ratio), unpadded ? 0f : DefaultMargin);
            textures[key] = t;
        }
        return t;
    }

    private static (Texture2D? Tex, Vector2 Offset, Vector2 UnpaddedSize, float Pad) ArtOfRescaled(ushort characterId, ushort? ratio, bool unpadded, float sx, float sy, string svg, ArtCache textures)
    {
        var scaleKey = HashCode.Combine((int)MathF.Round(sx * 1000f), (int)MathF.Round(sy * 1000f));
        if (scaleKey == 0)
            scaleKey = 1;
        var key = (characterId, ratio ?? (ushort)0, unpadded, scaleKey);
        if (!textures.TryGetValue(key, out var t))
        {
            t = RasterizePadded(svg, unpadded ? 0f : DefaultMargin);
            textures[key] = t;
        }
        return t;
    }

    // Constraint: a tinted, offset copy stands in for drop shadow and glow; blur is not reproduced.
    private static void AddFilterCopy(Sprite2D art, SwfFilter filter, Node2D node, Node2D owner, SwfEffects effects, Transform2D world)
    {
        var argb = filter.Color;
        var tintAlpha = effects.HasTint ? effects.Tint.A : 1f;
        if (tintAlpha <= 0.001f)
            return;
        var alpha = Math.Min(1f, ((argb >> 24) & 0xFF) / 255f * (float)filter.Strength) * tintAlpha;
        var localOffset = filter.IsDropShadow
            ? InverseLinear(world, new Vector2((float)(Math.Cos(filter.Angle) * filter.Distance), (float)(Math.Sin(filter.Angle) * filter.Distance)))
            : Vector2.Zero;
        var copy = new Sprite2D
        {
            Name = filter.IsGlow ? "Glow" : "Shadow",
            Texture = art.Texture,
            Centered = false,
            Scale = art.Scale,
            Position = art.Position + localOffset,
            ZIndex = -1,
            TextureFilter = art.TextureFilter,
        };
        var tint = new Color(((argb >> 16) & 0xFF) / 255f, ((argb >> 8) & 0xFF) / 255f, (argb & 0xFF) / 255f, alpha);
        if ((argb & 0xFFFFFF) == 0)
            copy.SelfModulate = tint;
        else
            copy.Material = FilterMaterial(tint);
        node.AddChild(copy);
        copy.Owner = owner;
    }

    private static ShaderMaterial FilterMaterial(Color tint)
    {
        _filterTintShader ??= new Shader { Code = "shader_type canvas_item;\nuniform vec4 tint;\nvoid fragment() { COLOR = vec4(tint.rgb, COLOR.a * tint.a); }" };
        var material = new ShaderMaterial { Shader = _filterTintShader };
        material.SetShaderParameter("tint", tint);
        return material;
    }

    private static Vector2 InverseLinear(Transform2D world, Vector2 stageOffset)
    {
        double a = world.X.X, b = world.X.Y, c = world.Y.X, d = world.Y.Y;
        double det = a * d - b * c;
        if (Math.Abs(det) < 1e-6)
            return stageOffset;
        return new Vector2((float)((d * stageOffset.X - c * stageOffset.Y) / det), (float)((-b * stageOffset.X + a * stageOffset.Y) / det));
    }

    private static bool HasShadowHolder(SwfNode node)
    {
        if (DropShadowHolders.Contains(node.Name))
            return true;
        foreach (var child in node.Children)
            if (HasShadowHolder(child))
                return true;
        return false;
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

    internal static (Texture2D? Tex, Vector2 Offset) Rasterize(string? svg)
    {
        var r = RasterizePadded(svg);
        return (r.Tex, r.Offset);
    }

    internal static (Texture2D? Tex, Vector2 Offset, Vector2 UnpaddedSize, float Pad) RasterizePadded(string? svg, float margin = DefaultMargin)
    {
        if (svg is null)
            return (null, default, default, 0f);
        var padded = Radicle.Interop.SwfFile.PadSvg(svg, margin);
        var image = new Image();
        if (image.LoadSvgFromString(padded.Svg, Oversample) != Error.Ok || image.IsEmpty())
            return (null, default, default, 0f);
        image.FixAlphaEdges();
        if (margin > 0f)
            image.GenerateMipmaps();
        return (
            ImageTexture.CreateFromImage(image),
            new Vector2(padded.OriginX, padded.OriginY),
            new Vector2(padded.OriginalWidth, padded.OriginalHeight),
            padded.Pad);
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
        if (effects.Filters.FirstOrDefault(f => f.IsDropShadow && !f.Inner) is { Strength: > 0 } shadow)
        {
            label.AddThemeColorOverride("font_shadow_color", new Color(((shadow.Color >> 16) & 0xFF) / 255f, ((shadow.Color >> 8) & 0xFF) / 255f, (shadow.Color & 0xFF) / 255f, Math.Min(1f, ((shadow.Color >> 24) & 0xFF) / 255f * (float)shadow.Strength)));
            label.AddThemeConstantOverride("shadow_offset_x", (int)Math.Round(Math.Cos(shadow.Angle) * shadow.Distance, MidpointRounding.AwayFromZero));
            label.AddThemeConstantOverride("shadow_offset_y", (int)Math.Round(Math.Sin(shadow.Angle) * shadow.Distance, MidpointRounding.AwayFromZero));
            label.AddThemeConstantOverride("shadow_outline_size", 1);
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

    internal static void ApplyMsdf(FontFile font)
    {
        font.MultichannelSignedDistanceField = true;
        font.MsdfSize = 48;
        font.MsdfPixelRange = 8;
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
            ApplyMsdf(file);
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
            using var file = Radicle.Interop.SwfFile.FromBytes(bytes);
            return file.Layout().Fonts.Any(f => f.Codes is { Count: > 0 }) ? "ok" : throw new System.IO.InvalidDataException("no glyph fonts");
        }
    }

    private sealed class FontSourceDecoder : ISwfDecoder<ISwfFontSource>
    {
        public ISwfFontSource Decode(byte[] bytes) => ReflectedFontSource.For(Radicle.Interop.SwfFile.FromBytes(bytes));
    }
}
}

namespace OpenCommonwealth.UI.Swf
{
using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;


public static class SwfGlyphs
{
    public const double ButtonSize = 20;

    private static readonly Dictionary<(string, char), (SwfGlyphArt Art, Texture2D Tex, Vector2 Offset)?> Cache = new();

    private static readonly string[] FontClasses = ["$Controller_Buttons", "$Controller_Buttons_inverted"];

    private static bool _warmed;

    public static (SwfGlyphArt Art, Texture2D Tex, Vector2 Offset)? Get(string fontClass, char code)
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
                using var file = Radicle.Interop.SwfFile.FromBytes(bytes);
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
