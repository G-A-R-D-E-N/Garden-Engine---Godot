using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Terrain;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Water;
using OpenCommonwealth.Services.Worldspace;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace OpenCommonwealth.UI.PipBoy;

public sealed record MapTerrainRead(Image Heights, MapBounds Rect, Image Water, Vector4 WaterArea, MapGroundLayout? Ground, MapTerrainGrid Grid);

public sealed record MapTerrainTexture(ImageTexture Heights, MapBounds Rect, ImageTexture Water, Vector4 WaterArea, MapGroundTiles? Ground, MapTerrainGrid Grid,
    Task<MapFeatureShapes?>? Features = null);

public sealed record MapFeatureShapes(MapBounds Rect, Vector2[] Points, Vector2[] Kinds);

public sealed class MapGroundTiles(MapGroundLayout layout)
{
    public const int Kept = 64;

    private readonly Dictionary<MapGroundLayout.Block, ImageTexture?> _tiles = new();
    private readonly Queue<MapGroundLayout.Block> _order = new();
    private IReadOnlyList<MapGroundLayout.Block> _wanted = [];
    private bool _loading;

    public event Action? Loaded;

    public MapGroundLayout Layout => layout;

    public int Held => _tiles.Count(tile => tile.Value is not null);

    public bool Busy => _loading;

    public void Want(IReadOnlyList<MapGroundLayout.Block> wanted)
    {
        _wanted = wanted;
        Next();
    }

    public List<(MapGroundLayout.Block Block, ImageTexture Texture)> Shown()
    {
        var shown = new List<(MapGroundLayout.Block, ImageTexture)>();
        foreach (var block in _wanted)
            if (_tiles.GetValueOrDefault(block) is { } texture)
                shown.Add((block, texture));
        return shown;
    }

    private void Next()
    {
        if (_loading)
            return;
        foreach (var block in _wanted)
        {
            if (_tiles.ContainsKey(block))
                continue;
            _loading = true;
            Task.Run(() => Read(layout.File(block))).ContinueWith(read => Callable.From(() => Store(block, read)).CallDeferred());
            return;
        }
    }

    private void Store(MapGroundLayout.Block block, Task<Image?> read)
    {
        _loading = false;
        if (read.IsFaulted)
            GD.PushWarning($"[UI] world map ground {layout.File(block)} is unavailable: {read.Exception?.GetBaseException().Message}");
        _tiles[block] = read is { IsCompletedSuccessfully: true, Result: { } image } && !image.IsEmpty() ? ImageTexture.CreateFromImage(image) : null;
        _order.Enqueue(block);
        for (var left = _order.Count; _tiles.Count > Kept && left > 0; left--)
        {
            var old = _order.Dequeue();
            if (_wanted.Contains(old))
                _order.Enqueue(old);
            else
                _tiles.Remove(old);
        }
        Loaded?.Invoke();
        Next();
    }

    private static Image? Read(string file)
    {
        if (TextureService.FindDataFile(file) is not { } found)
            return null;
        var bytes = found.Read();
        if (!LodTextureDds.TryParse(bytes, out var info))
            return null;
        var mips = LodTextureDds.FullMipCount(info.Width, info.Height);
        var whole = info.Mips >= mips;
        var length = LodTextureDds.ChainBytes(info.Width, info.Height, whole ? mips : 1, info.Format);
        return Image.CreateFromData(info.Width, info.Height, whole, info.Format == LodTextureFormat.Bc1 ? Image.Format.Dxt1 : Image.Format.Dxt5,
            bytes.AsSpan(info.DataOffset, length).ToArray());
    }
}

public static class MapTerrainArt
{
    private const string Code = """
        shader_type canvas_item;
        render_mode unshaded;
        uniform sampler2D heights : filter_linear, repeat_disable;
        uniform sampler2D levels : filter_nearest, repeat_disable;
        uniform vec4 area;
        uniform vec4 cells;
        uniform float texel_units;
        varying float fade;

        void vertex() {
            fade = COLOR.a;
        }

        void fragment() {
            vec2 at = area.xy + UV * area.zw;
            vec2 px = 1.0 / vec2(textureSize(heights, 0));
            float h = texture(heights, at).r;
            float dx = texture(heights, at + vec2(px.x, 0.0)).r - texture(heights, at - vec2(px.x, 0.0)).r;
            float dy = texture(heights, at + vec2(0.0, px.y)).r - texture(heights, at - vec2(0.0, px.y)).r;
            vec3 normal = normalize(vec3(-dx, -dy, texel_units));
            float lit = dot(normal, normalize(vec3(-0.5, -0.5, 0.7)));
            vec3 ground = texture(TEXTURE, UV).rgb * 1.9 * clamp(1.0 + 0.8 * (lit - 0.7), 0.75, 1.2);
            float depth = texture(levels, cells.xy + at * cells.zw).r - h;
            float edge = max(fwidth(h), 0.5);
            vec3 sea = mix(vec3(0.12, 0.27, 0.30), vec3(0.03, 0.10, 0.16), smoothstep(0.0, 700.0, depth));
            vec3 wet = mix(ground, sea, 0.55 + 0.45 * smoothstep(0.0, 250.0, depth));
            COLOR = vec4(mix(ground, wet, smoothstep(-edge, edge, depth)), fade);
        }
        """;

    private const string SkyCode = """
        shader_type canvas_item;
        render_mode unshaded;
        varying float fade;

        void vertex() {
            fade = COLOR.a;
        }

        void fragment() {
            vec4 seen = texture(TEXTURE, UV);
            COLOR = vec4(seen.rgb, seen.a * fade);
        }
        """;

    private const string HazeCode = """
        shader_type canvas_item;
        render_mode unshaded;
        uniform float density;
        uniform vec2 centre;
        uniform vec2 span;
        uniform float zoom;

        float hash(vec2 p) {
            return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
        }

        float noise(vec2 p) {
            vec2 i = floor(p);
            vec2 f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
        }

        float cloud(vec2 p) {
            float sum = 0.0;
            float gain = 0.5;
            for (int i = 0; i < 5; i++) {
                sum += gain * noise(p);
                p = p * 2.03 + vec2(17.0, 9.0);
                gain *= 0.5;
            }
            return sum;
        }

        void fragment() {
            vec2 off = (UV - 0.5) * span;
            vec2 high = centre + off / pow(zoom, 0.55) * 0.12 + TIME * vec2(0.035, 0.012);
            vec2 low = centre * 1.7 + off / pow(zoom, 0.8) * 0.06 + TIME * vec2(-0.02, 0.03);
            float upper = smoothstep(0.38, 0.78, cloud(high));
            float lower = smoothstep(0.42, 0.8, cloud(low + 31.0));
            float near = clamp(density * 2.0 - 1.0, 0.0, 1.0);
            float veil = 0.35 * density;
            float cover = clamp(veil + 1.1 * density * lower + 0.9 * near * upper, 0.0, 0.94);
            vec3 tint = mix(vec3(0.33, 0.31, 0.17), vec3(0.50, 0.44, 0.27), lower);
            tint = mix(tint, vec3(0.62, 0.58, 0.40), near * upper * 0.7);
            COLOR = vec4(tint, cover);
        }
        """;

    private const string FeatureCode = """
        shader_type canvas_item;
        render_mode unshaded;
        uniform vec4 road;
        uniform vec4 thing;
        varying float fade;

        void vertex() {
            fade = COLOR.a;
        }

        void fragment() {
            vec4 shade = mix(road, thing, UV.x);
            COLOR = vec4(shade.rgb, shade.a * fade);
        }
        """;

    private const float Dry = -1e9f;
    private const float SkyHeight = 2000f;
    private const string SkyName = "Sky";
    private const string HazeName = "Haze";
    private const string FeaturesName = "Features";
    private static readonly Color RoadColour = new(0.62f, 0.6f, 0.52f, 0.85f);
    private static readonly Color ObjectColour = new(0.1f, 0.09f, 0.08f, 0.7f);
    private const double HazeCloudUnits = 6 * WorldMapFeed.CellSize;
    private static readonly Color Bare = new(0.2f, 0.18f, 0.15f);
    private static Shader? _shader;
    private static Shader? _hazeShader;
    private static Shader? _featureShader;
    private static ImageTexture? _bare;
    private static WorldspaceStreamer? _led;
    private static Vector3 _focus;

    public static MapTerrainRead? Read(string worldspaceKey, MapBounds bounds)
    {
        using var scope = new RecordReadScope();
        if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(worldspaceKey, out var key))
            return null;
        var info = WorldspaceService.GetWorldspaceInfo(key);
        var field = WorldspaceService.ReadLandHeights(key, info.DefaultLandHeight);
        if (field.CellCount == 0)
            return null;
        var grid = MapTerrain.Rasterise(bounds, TerrainLodConstants.SampleSpacingFo4, field.Sample);
        var image = Image.CreateFromData(grid.Width, grid.Height, false, Image.Format.Rf, MemoryMarshal.AsBytes(grid.Heights.AsSpan()).ToArray());
        image.Convert(Image.Format.Rh);
        var (west, north) = ((int)Math.Floor(grid.Rect.MinX / WorldMapFeed.CellSize), (int)Math.Floor(grid.Rect.MinY / WorldMapFeed.CellSize));
        var (wide, tall) = ((int)Math.Ceiling(grid.Rect.MaxX / WorldMapFeed.CellSize) - west, (int)Math.Ceiling(grid.Rect.MaxY / WorldMapFeed.CellSize) - north);
        var levels = new float[wide * tall];
        Array.Fill(levels, info.DefaultWaterHeight);
        var env = GameLoader.Records.Environment;
        var top = WorldspaceService.TopCellKey(env, key);
        foreach (var record in env.WorldspaceCells(key))
        {
            var cell = env.Cell(record);
            if (cell.Grid is not { } at || env.Info(record).FormKey.Equals(top))
                continue;
            var (column, row) = (at.X - west, -at.Y - 1 - north);
            if (column >= 0 && column < wide && row >= 0 && row < tall)
                levels[row * wide + column] = CellWaterFlags.HasWater(cell.Flags ?? 0) ? WaterRules.EffectiveHeight(cell.WaterHeight, info.DefaultWaterHeight) : Dry;
        }
        var water = Image.CreateFromData(wide, tall, false, Image.Format.Rf, MemoryMarshal.AsBytes(levels.AsSpan()).ToArray());
        var cells = new Vector4((float)(grid.Rect.MinX / WorldMapFeed.CellSize - west) / wide, (float)(grid.Rect.MinY / WorldMapFeed.CellSize - north) / tall,
            (float)(grid.Rect.Width / WorldMapFeed.CellSize) / wide, (float)(grid.Rect.Height / WorldMapFeed.CellSize) / tall);
        var ground = info.EditorId is { Length: > 0 } world && TextureService.FindDataFile($"lodsettings\\{world}.lod") is { } file
            && LodTextureGrid.ParseLodSettings(file.Read()) is { } lod
            ? new MapGroundLayout(world, lod.OriginCellX, lod.OriginCellY, lod.MinSide, lod.MaxSide, TerrainLodConstants.LodTextureSize)
            : null;
        return new MapTerrainRead(image, grid.Rect, water, cells, ground, grid);
    }

    public static MapTerrainTexture Texture(MapTerrainRead read, Task<MapFeatureShapes?>? features = null) =>
        new(ImageTexture.CreateFromImage(read.Heights), read.Rect, ImageTexture.CreateFromImage(read.Water), read.WaterArea,
            read.Ground is null ? null : new MapGroundTiles(read.Ground), read.Grid, features);

    private readonly record struct FeaturePart(MapFeatureKind Kind, Radicle.Interop.Bounds Box, Radicle.Interop.StaticPlacement? Placed);

    public static MapFeatureShapes? ReadFeatures(string worldspaceKey, MapBounds bounds)
    {
        var session = PlayRecordAccess.RecordSessionId;
        List<Radicle.Interop.FormKey> cells;
        using (new RecordReadScope())
        {
            if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(worldspaceKey, out var key))
                return null;
            var env = GameLoader.Records.Environment;
            var top = WorldspaceService.TopCellKey(env, key);
            cells = WorldspaceService.ExteriorGrid(env, key, top).Values.ToList();
            if (top is { } persistent)
                cells.Add(persistent);
        }
        var parts = new Dictionary<Radicle.Interop.FormKey, FeaturePart[]>();
        var roads = new List<Vector2>();
        var objects = new List<Vector2>();
        EnableLinks? enabled = null;
        foreach (var cell in cells)
        {
            using var scope = new RecordReadScope();
            if (!PlayRecordAccess.HasRecords || PlayRecordAccess.RecordSessionId != session)
                return null;
            var env = GameLoader.Records.Environment;
            enabled ??= new EnableLinks(env);
            foreach (var child in env.CellChildren(cell))
            {
                var info = env.Info(child.Record);
                if (info.Signature != "REFR" || info.Deleted)
                    continue;
                Radicle.Interop.PlacedReference placed;
                try
                {
                    placed = env.PlacedReference(child.Record);
                }
                catch (Radicle.Interop.RadicleException e) when (e.Status == Radicle.Interop.Native.Status.ParseError)
                {
                    continue;
                }
                if (placed.Base is not { } model || placed.Position is not { } at || placed.Rotation is not { } turn || placed.Primitive is not null
                    || at.X < bounds.MinX || at.X > bounds.MaxX || -at.Y < bounds.MinY || -at.Y > bounds.MaxY)
                    continue;
                if (!parts.TryGetValue(model, out var found))
                    parts[model] = found = FeatureParts(env, model);
                if (found.Length == 0 || !enabled.InitiallyEnabled(child.Record))
                    continue;
                var basis = CellTscnWriter.PlacementBasis(turn.X, turn.Y, turn.Z, placed.Scale ?? 1f);
                foreach (var part in found)
                {
                    var (own, x, y) = (basis, (double)at.X, (double)at.Y);
                    if (part.Placed is { } member)
                    {
                        var offset = basis * new Vector3(member.Position.X, member.Position.Z, -member.Position.Y);
                        (own, x, y) = (basis * CellTscnWriter.PlacementBasis(member.Rotation.X, member.Rotation.Y, member.Rotation.Z, member.Scale), x + offset.X, y - offset.Z);
                    }
                    var box = part.Box;
                    var corners = MapFeatures.Corners(x - bounds.MinX, y + bounds.MinY, (own.X.X, -own.X.Z), (-own.Z.X, own.Z.Z),
                        Math.Min(box.MinX, box.MaxX), Math.Min(box.MinY, box.MaxY), Math.Max(box.MinX, box.MaxX), Math.Max(box.MinY, box.MaxY));
                    var into = part.Kind == MapFeatureKind.Road ? roads : objects;
                    foreach (var corner in new[] { 0, 1, 2, 0, 2, 3 })
                        into.Add(new Vector2((float)corners[corner].X, (float)corners[corner].Y));
                }
            }
        }
        return new MapFeatureShapes(bounds, roads.Concat(objects).ToArray(), Enumerable.Repeat(Vector2.Zero, roads.Count).Concat(Enumerable.Repeat(Vector2.Right, objects.Count)).ToArray());
    }

    private static FeaturePart[] FeatureParts(Radicle.Interop.RadicleEnvironment env, Radicle.Interop.FormKey key)
    {
        if (env.Winner(key) is not { } record)
            return [];
        if (env.Info(record).Signature != "SCOL")
            return PartOf(env, record, null) is { } whole ? [whole] : [];
        var parts = new List<FeaturePart>();
        foreach (var part in env.StaticCollection(record))
            if (part.Static is { } piece && env.Winner(piece) is { } made)
                foreach (var placement in part.Placements)
                    if (PartOf(env, made, placement) is { } member)
                        parts.Add(member);
        return parts.ToArray();
    }

    private static FeaturePart? PartOf(Radicle.Interop.RadicleEnvironment env, Radicle.Interop.Record record, Radicle.Interop.StaticPlacement? placed) =>
        env.Info(record).Bounds is { } box && box != default
            && MapFeatures.Kind(ModelPathResolver.PrimaryModelPath(env, record), DistantCoverageRecords.HasLodPaths(env, record)) is { } kind
            ? new FeaturePart(kind, box, placed)
            : null;

    public static Sprite2D NewSprite(MapTerrainTexture terrain)
    {
        _bare ??= ImageTexture.CreateFromImage(Image.CreateFromData(1, 1, false, Image.Format.Rgb8, [(byte)Bare.R8, (byte)Bare.G8, (byte)Bare.B8]));
        var sprite = Tile("Terrain", _bare, terrain, terrain.Rect);
        if (terrain.Ground is { } ground)
        {
            Action? loaded = null;
            loaded = () =>
            {
                if (GodotObject.IsInstanceValid(sprite))
                    Sync(sprite, terrain, ground);
                else
                    ground.Loaded -= loaded;
            };
            ground.Loaded += loaded;
        }
        terrain.Features?.ContinueWith(read => Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(sprite))
                return;
            if (read.IsFaulted || read.Result is not { Points.Length: > 0 } shapes)
            {
                if (read.IsFaulted)
                    GD.PushWarning($"[UI] world map roads and objects are unavailable: {read.Exception?.GetBaseException().Message}");
                return;
            }
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = shapes.Points;
            arrays[(int)Mesh.ArrayType.TexUV] = shapes.Kinds;
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            var material = new ShaderMaterial { Shader = _featureShader ??= new Shader { Code = FeatureCode } };
            material.SetShaderParameter("road", RoadColour);
            material.SetShaderParameter("thing", ObjectColour);
            var features = new MeshInstance2D
            {
                Name = FeaturesName,
                Mesh = mesh,
                Material = material,
                Position = new Vector2((float)((shapes.Rect.MinX - terrain.Rect.MinX) / terrain.Rect.Width), (float)((shapes.Rect.MinY - terrain.Rect.MinY) / terrain.Rect.Height)),
                Scale = new Vector2((float)(1 / terrain.Rect.Width), (float)(1 / terrain.Rect.Height)),
            };
            sprite.AddChild(features);
            if ((sprite.GetNodeOrNull(SkyName) ?? sprite.GetNodeOrNull(HazeName)) is { } above)
                sprite.MoveChild(features, above.GetIndex());
        }).CallDeferred());
        return sprite;
    }

    public static void Place(Sprite2D sprite, MapTerrainTexture terrain, MapModel map, Transform2D toParent)
    {
        var origin = map.PlaneToScreen(terrain.Rect.MinX, terrain.Rect.MinY);
        var across = map.PlaneToScreen(terrain.Rect.MaxX, terrain.Rect.MinY);
        var down = map.PlaneToScreen(terrain.Rect.MinX, terrain.Rect.MaxY);
        sprite.Transform = toParent * new Transform2D(
            new Vector2((float)(across.X - origin.X), (float)(across.Y - origin.Y)),
            new Vector2((float)(down.X - origin.X), (float)(down.Y - origin.Y)),
            new Vector2((float)origin.X, (float)origin.Y));
        if (!sprite.IsVisibleInTree())
            return;
        var scale = (sprite.GetViewport().GetFinalTransform() * sprite.GetGlobalTransform() * sprite.Transform.AffineInverse() * toParent).X.Length();
        Sky(sprite, map, toParent, (float)scale);
        Haze(sprite, map, toParent);
        if (terrain.Ground is not { } ground)
            return;
        ground.Want(ground.Layout.Wanted(scale * map.Zoom, terrain.Rect, map.Seen));
        Sync(sprite, terrain, ground);
    }

    private static void Haze(Sprite2D sprite, MapModel map, Transform2D toParent)
    {
        var density = (float)MapHaze.Density(map.ZoomT);
        var haze = sprite.GetNodeOrNull<Sprite2D>(HazeName);
        if (haze is null && density <= 0f)
            return;
        if (haze is null)
            sprite.AddChild(haze = new Sprite2D { Name = HazeName, Centered = false, Texture = _bare, Material = new ShaderMaterial { Shader = _hazeShader ??= new Shader { Code = HazeCode } } });
        haze.Visible = density > 0f;
        sprite.MoveChild(haze, -1);
        haze.Transform = sprite.Transform.AffineInverse() * toParent * Transform2D.Identity.Scaled(new Vector2((float)map.ViewWidth, (float)map.ViewHeight));
        var material = (ShaderMaterial)haze.Material;
        material.SetShaderParameter("density", density);
        material.SetShaderParameter("centre", new Vector2((float)(map.CenterX / HazeCloudUnits), (float)(map.CenterY / HazeCloudUnits)));
        material.SetShaderParameter("span", new Vector2((float)map.ViewWidth, (float)map.ViewHeight));
        material.SetShaderParameter("zoom", (float)(map.Zoom * HazeCloudUnits));
    }

    private static void Sky(Sprite2D sprite, MapModel map, Transform2D toParent, float scale)
    {
        var streamer = WorldspaceStreamer.InTree.FirstOrDefault(found => GodotObject.IsInstanceValid(found) && found.IsInsideTree());
        var fade = streamer is null ? 0f : (float)MapSkyCamera.Fade(map, streamer.FullRadius);
        var sky = sprite.GetNodeOrNull<Sprite2D>(SkyName);
        if (streamer is null || fade <= 0f)
        {
            if (sky is not null)
                sky.Visible = false;
            Lead(null, null);
            return;
        }
        if (sky is null)
        {
            var port = new SubViewport
            {
                Name = "View",
                TransparentBg = true,
                DebugDraw = Viewport.DebugDrawEnum.Unshaded,
                RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible,
                World3D = streamer.GetWorld3D(),
            };
            port.AddChild(new Camera3D { Name = "Camera", Projection = Camera3D.ProjectionType.Orthogonal, Near = 1f, Far = 2f * SkyHeight, Current = true });
            sky = new Sprite2D { Name = SkyName, Centered = false, Texture = port.GetTexture(), Material = new ShaderMaterial { Shader = new Shader { Code = SkyCode } } };
            sky.AddChild(port);
            sky.VisibilityChanged += () =>
            {
                if (!sky.IsVisibleInTree())
                    Lead(null, null);
            };
            sky.TreeExiting += () => Lead(null, null);
            sprite.AddChild(sky);
        }
        var view = sky.GetNode<SubViewport>("View");
        var camera = view.GetNode<Camera3D>("Camera");
        var (x, z) = MapSkyCamera.Centre(map, WorldGrid.Fo4ToGodot);
        var (right, up, back) = map.CameraAxes;
        var axes = new Basis(new Vector3((float)right.X, (float)right.Y, (float)right.Z), new Vector3((float)up.X, (float)up.Y, (float)up.Z), new Vector3((float)back.X, (float)back.Y, (float)back.Z));
        var ground = new Vector3((float)x, (float)(map.CentreHeight * WorldGrid.Fo4ToGodot), (float)z);
        camera.GlobalTransform = streamer.GlobalTransform * new Transform3D(axes, ground + axes.Z * SkyHeight);
        camera.Size = (float)MapSkyCamera.Size(map, WorldGrid.Fo4ToGodot);
        Lead(streamer, streamer.ToGlobal(new Vector3((float)x, 0f, (float)z)));
        view.Size = new Vector2I(Mathf.CeilToInt(map.ViewWidth * scale), Mathf.CeilToInt(map.ViewHeight * scale));
        sky.Visible = true;
        sky.Modulate = new Color(1f, 1f, 1f, fade);
        sky.Transform = sprite.Transform.AffineInverse() * toParent * Transform2D.Identity.Scaled(new Vector2(1f / scale, 1f / scale));
    }

    private static void Lead(WorldspaceStreamer? streamer, Vector3? focus)
    {
        if (_led is not null && (_led != streamer || focus is null))
        {
            ((SceneTree)Engine.GetMainLoop()).ProcessFrame -= Follow;
            _led = null;
        }
        if (streamer is null || focus is null)
            return;
        if (_led is null)
        {
            _led = streamer;
            ((SceneTree)Engine.GetMainLoop()).ProcessFrame += Follow;
        }
        _focus = focus.Value;
    }

    private static void Follow()
    {
        if (GodotObject.IsInstanceValid(_led) && _led.IsInsideTree())
            _led.StreamForMap(_focus);
    }

    private static void Sync(Sprite2D sprite, MapTerrainTexture terrain, MapGroundTiles ground)
    {
        var shown = ground.Shown();
        var names = shown.Select(tile => Name(tile.Block)).ToList();
        foreach (var child in sprite.GetChildren())
        {
            if (child.Name == SkyName || child.Name == HazeName || child.Name == FeaturesName || names.Contains(child.Name.ToString()))
                continue;
            sprite.RemoveChild(child);
            child.QueueFree();
        }
        for (var i = 0; i < shown.Count; i++)
        {
            var tile = sprite.GetNodeOrNull<Sprite2D>(names[i]);
            if (tile is null)
                sprite.AddChild(tile = Tile(names[i], shown[i].Texture, terrain, ground.Layout.Rect(shown[i].Block)));
            sprite.MoveChild(tile, i);
        }
    }

    private static string Name(MapGroundLayout.Block block) => $"{block.Side}_{block.CellX}_{block.CellY}";

    private static Sprite2D Tile(string name, Texture2D texture, MapTerrainTexture terrain, MapBounds rect)
    {
        var world = terrain.Rect;
        var whole = new Rect2((float)((rect.MinX - world.MinX) / world.Width), (float)((rect.MinY - world.MinY) / world.Height),
            (float)(rect.Width / world.Width), (float)(rect.Height / world.Height));
        var seen = whole.Intersection(new Rect2(0f, 0f, 1f, 1f));
        var size = texture.GetSize();
        var material = new ShaderMaterial { Shader = _shader ??= new Shader { Code = Code } };
        material.SetShaderParameter("heights", terrain.Heights);
        material.SetShaderParameter("area", new Vector4(whole.Position.X, whole.Position.Y, whole.Size.X, whole.Size.Y));
        material.SetShaderParameter("levels", terrain.Water);
        material.SetShaderParameter("cells", terrain.WaterArea);
        material.SetShaderParameter("texel_units", (float)(world.Width / terrain.Heights.GetWidth()));
        return new Sprite2D
        {
            Name = name,
            Texture = texture,
            Centered = false,
            RegionEnabled = true,
            RegionRect = new Rect2((seen.Position - whole.Position) / whole.Size * size, seen.Size / whole.Size * size),
            Position = seen.Position,
            Scale = whole.Size / size,
            TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
            Material = material,
        };
    }
}
