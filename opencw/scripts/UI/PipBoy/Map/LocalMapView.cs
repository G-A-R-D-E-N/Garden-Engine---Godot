using Godot;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Visibility;
using OpenCommonwealth.Services.Worldspace;
using OpenCommonwealth.Visibility;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

public readonly record struct LocalMapScene(Node3D Frame, bool Interior, double Eye, bool Covered, Node3D? Body = null, LocalMapRooms? Rooms = null);

public sealed class LocalMapRooms
{
    private const float Grow = 0.25f;
    private const float Gap = 2f;

    private static readonly Dictionary<string, LocalMapFog> Session = new();
    private static LocalMapRooms? _held;

    private readonly ulong _frame;

    private LocalMapRooms(Node3D frame, string place)
    {
        _frame = frame.GetInstanceId();
        Boxes = RoomPortalCuller.Markers(frame, false).Select(room => room.Box).ToArray();
        Fog = new LocalMapFog(0, 0, 0, 0);
        if (Boxes.Length == 0)
            return;
        var (min, max) = (new System.Numerics.Vector3(float.MaxValue), new System.Numerics.Vector3(float.MinValue));
        foreach (var box in Boxes)
        {
            var (low, high) = box.WorldBounds();
            (min, max) = (System.Numerics.Vector3.Min(min, low), System.Numerics.Vector3.Max(max, high));
        }
        Fog = new LocalMapFog(min.X, min.Z, max.X, max.Z);
        if (Session.TryGetValue(place, out var kept) && kept.Wide == Fog.Wide && kept.Deep == Fog.Deep)
            Fog = kept;
        else
            Session[place] = Fog;
    }

    public LocalMapFog Fog { get; }

    public Rect2 Area => new((float)Fog.X, (float)Fog.Z, (float)(Fog.Wide * LocalMapFog.Texel), (float)(Fog.Deep * LocalMapFog.Texel));

    public OrientedBox[] Boxes { get; }

    public List<int> Current { get; } = new();

    public static void Forget()
    {
        Session.Clear();
        _held = null;
    }

    public static LocalMapRooms? At(Node3D frame, string place, Vector3 eye, bool idle)
    {
        if (_held?._frame != frame.GetInstanceId())
            _held = new LocalMapRooms(frame, place);
        if (_held.Boxes.Length == 0)
            return null;
        if (_held.Fog.Stamp(eye.X, eye.Z) || !idle)
            _held.Enter(eye);
        return _held;
    }

    public bool Inside(Vector3 point) => Current.Any(room => Boxes[room].Contains(Flat(point), Grow));

    public bool Seen(Vector3 point) => Fog.Seen(point.X, point.Z);

    public Image Explored() => Image.CreateFromData(Fog.Wide, Fog.Deep, false, Image.Format.L8, Fog.Cells);

    private void Enter(Vector3 eye)
    {
        var at = Flat(eye);
        Current.Clear();
        for (var room = 0; room < Boxes.Length; room++)
            if (Boxes[room].Contains(at, Grow))
                Current.Add(room);
        if (Current.Count == 0 && Enumerable.Range(0, Boxes.Length).MinBy(room => Boxes[room].DistanceTo(at)) is var near && Boxes[near].DistanceTo(at) < Gap)
            Current.Add(near);
    }

    private static System.Numerics.Vector3 Flat(Vector3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
}

public partial class LocalMapView : Control
{
    public const string DoorGroup = "doors";

    public bool ArtOwned => true;

    private const string TerrainCollision = "landcol_";
    private const double BoundsMargin = 2;
    private const float FillLight = 64f;

    private const int LitRooms = 8;
    private const float VisitedTone = 0.55f;
    private const float Stood = 1.6f;
    private const uint WorldLayers = 0xFFFFF;
    private const float ShadeMetres = 1.8f;

    private const string FogCode = """
        shader_type canvas_item;
        uniform vec2 room_at[8];
        uniform vec2 room_across[8];
        uniform vec2 room_along[8];
        uniform float room_lift[8];
        uniform int rooms = 0;
        uniform float aspect = 1.0;
        uniform float spread = 0.07;
        uniform float visited = 0.4;
        uniform sampler2D explored : filter_linear, repeat_disable;
        uniform vec2 mask_at;
        uniform vec2 mask_across;
        uniform vec2 mask_along;
        uniform bool masked = false;
        uniform vec3 mist = vec3(0.075, 0.095, 0.1);
        uniform sampler2D figure : filter_linear, repeat_disable;
        uniform vec2 stand;
        uniform float shade = 0.0;
        void fragment() {
            vec4 sharp = texture(TEXTURE, UV);
            vec3 haze = vec3(0.0);
            float cover = 0.0;
            for (int i = 0; i < 32; i++) {
                float turn = float(i) * 2.39996;
                vec4 tap = texture(TEXTURE, UV + vec2(cos(turn) / aspect, sin(turn)) * spread * sqrt((float(i) + 0.5) / 32.0));
                haze += tap.rgb * tap.a;
                cover += tap.a;
            }
            float lit = rooms == 0 ? 1.0 : 0.0;
            for (int r = 0; r < rooms; r++) {
                for (int k = 0; k < 3; k++) {
                    vec2 d = UV + vec2(0.0, room_lift[r] * float(k) * 0.5) - room_at[r];
                    vec2 q = abs(vec2(dot(d, room_across[r]), dot(d, room_along[r])));
                    lit = max(lit, 1.0 - smoothstep(0.97, 1.03, max(q.x, q.y)));
                }
            }
            float seen = 1.0;
            if (masked) {
                vec2 d = UV - mask_at;
                seen = smoothstep(0.15, 0.75, texture(explored, vec2(dot(d, mask_across), dot(d, mask_along))).r);
            }
            vec2 drift = UV * vec2(aspect, 1.0) * 5.0;
            vec3 cloud = mist * (0.8 + 0.2 * sin(drift.x * 1.7 + sin(drift.y * 2.3)) * sin(drift.y * 1.3 + sin(drift.x * 1.9)));
            vec3 shown = mix(cloud + haze * cover / 1024.0 * visited, sharp.rgb * mix(visited, 1.0, lit), sharp.a);
            vec3 page = mix(cloud, shown, seen);
            if (shade > 0.0) {
                page *= 1.0 - 0.5 * (1.0 - smoothstep(0.3, 1.0, length((UV - stand) * vec2(aspect, 1.0)) / shade));
                vec4 who = texture(figure, UV);
                page = mix(page, who.rgb, who.a);
            }
            COLOR = vec4(page, 1.0);
        }
        """;

    private static readonly Color Paper = new(0.02f, 0.05f, 0.04f, 1f);

    private MapModel? _map;
    private LocalMapScene? _scene;
    private SubViewport? _viewport;
    private Camera3D? _camera;
    private SubViewport? _figure;
    private Camera3D? _figureCamera;
    private TextureRect? _picture;
    private Vector2[]? _lines;
    private Color[]? _tones;
    private (Node3D Frame, double Height)? _sliced;

    public LocalMapView()
    {
        Name = "LocalMap";
        MouseFilter = MouseFilterEnum.Ignore;
        ShowBehindParent = true;
    }

    public bool Rendering => _viewport is not null;

    public bool ShowsBody { get; private set; }

    public int LineCount => _lines?.Length / 2 ?? 0;

    public void Sync(MapModel? map, LocalMapScene? scene)
    {
        _map = map;
        _scene = scene is { } known && IsInstanceValid(known.Frame) && known.Frame.IsInsideTree() ? scene : null;
        if (map is not null && _scene is { } live && LocalMap.Style == LocalMapStyle.Isometric && IsVisibleInTree())
            Aim(map, live);
        else
            DropViewport();
        QueueRedraw();
    }

    public override void _ExitTree()
    {
        DropViewport();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged && !IsVisibleInTree())
            DropViewport();
        else if (what == NotificationPredelete)
            DropViewport();
        base._Notification(what);
    }

    public override void _Draw()
    {
        if (_map is not { } map || _scene is not { } scene || LocalMap.Style != LocalMapStyle.Blueprint)
            return;
        DrawRect(new Rect2(Vector2.Zero, Size), Paper);
        var height = LocalMap.SliceHeight(scene.Eye);
        if (_lines is null || _sliced != (scene.Frame, height))
        {
            (_lines, _tones) = KnownLines(SliceFrame(scene.Frame, height), scene, height);
            _sliced = (scene.Frame, height);
        }
        if (_lines.Length < 2)
            return;
        var tilt = LocalMap.Tilt;
        var origin = map.WorldToScreen(0, (scene.Eye - height) * tilt.Lean / WorldGrid.Fo4ToGodot);
        var (east, south) = (tilt.Project(map.Zoom, 0, 0), tilt.Project(0, 0, map.Zoom));
        DrawSetTransformMatrix(new Transform2D(new Vector2((float)east.X, (float)east.Y), new Vector2((float)south.X, (float)south.Y), new Vector2((float)origin.X, (float)origin.Y)));
        DrawMultilineColors(_lines, _tones, -1f);
    }

    private static (Vector2[] Lines, Color[] Tones) KnownLines(Vector2[] all, LocalMapScene scene, double height)
    {
        var (bright, dim) = (PipBoyStyle.Accent, PipBoyStyle.Accent.Darkened(1 - VisitedTone));
        var lines = new List<Vector2>(all.Length);
        var tones = new List<Color>(all.Length / 2);
        var place = scene.Frame.GlobalTransform;
        for (var i = 0; i + 1 < all.Length; i += 2)
        {
            var middle = (all[i] + all[i + 1]) / 2 * WorldGrid.Fo4ToGodot;
            var at = place * new Vector3(middle.X, (float)height, middle.Y);
            var current = scene.Rooms is not { } rooms || rooms.Inside(at);
            if (scene.Rooms is { } known && !known.Seen(at))
                continue;
            lines.Add(all[i]);
            lines.Add(all[i + 1]);
            tones.Add(current ? bright : dim);
        }
        return (lines.ToArray(), tones.ToArray());
    }

    public static MapBounds? Bounds(Node3D frame, double eye, LocalMapSlab slab)
    {
        if (!GodotObject.IsInstanceValid(frame))
            return null;
        var scale = 1 / WorldGrid.Fo4ToGodot;
        var acc = new BoundsAccumulator(frame.GlobalTransform.AffineInverse(), eye, slab);
        AccumulateBounds(frame, ref acc);
        if (!(acc.MaxX > acc.MinX) || !(acc.MaxY > acc.MinY))
            return null;
        return new MapBounds((acc.MinX - BoundsMargin) * scale, (acc.MinY - BoundsMargin) * scale, (acc.MaxX + BoundsMargin) * scale, (acc.MaxY + BoundsMargin) * scale);
    }

    private ref struct BoundsAccumulator(Transform3D toFrame, double eye, LocalMapSlab slab)
    {
        public Transform3D ToFrame = toFrame;
        public double Eye = eye;
        public LocalMapSlab Slab = slab;
        public double MinX = double.MaxValue;
        public double MaxX = double.MinValue;
        public double MinY = double.MaxValue;
        public double MaxY = double.MinValue;

        public void Include(double x, double y)
        {
            MinX = Math.Min(MinX, x);
            MaxX = Math.Max(MaxX, x);
            MinY = Math.Min(MinY, y);
            MaxY = Math.Max(MaxY, y);
        }
    }

    private static void AccumulateBounds(Node root, ref BoundsAccumulator acc)
    {
        int count = root.GetChildCount();
        for (int c = 0; c < count; c++)
        {
            var child = root.GetChild(c);
            if (child is VisualInstance3D visual && visual is not Light3D && visual.IsVisibleInTree())
            {
                var part = acc.ToFrame * visual.GlobalTransform * visual.GetAabb();
                for (var i = 0; i < 8; i++)
                {
                    var corner = part.GetEndpoint(i);
                    var (x, y) = LocalMap.Tilt.Project(corner.X, Math.Clamp(corner.Y, acc.Slab.Cut - acc.Slab.Depth, acc.Slab.Cut) - acc.Eye, corner.Z);
                    acc.Include(x, y);
                }
            }
            AccumulateBounds(child, ref acc);
        }
    }

    private void Aim(MapModel map, LocalMapScene scene)
    {
        if (_viewport is null || _camera is null)
        {
            (_viewport, _camera) = MakeSight("Isometric", scene.Frame.GetWorld3D(), WorldLayers);
            _picture = new TextureRect { Name = "Picture", Texture = _viewport.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore, Material = new ShaderMaterial { Shader = _fogShader ??= new Shader { Code = FogCode } } };
            AddChild(_picture);
            _picture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            if (scene.Rooms is { } rooms)
            {
                using var explored = rooms.Explored();
                ((ShaderMaterial)_picture.Material).SetShaderParameter("explored", ImageTexture.CreateFromImage(explored));
            }
            if (scene.Body is { } body && IsInstanceValid(body))
            {
                (_figure, _figureCamera) = MakeSight("Figure", null, uint.MaxValue);
                Stand(body, _figure);
                ((ShaderMaterial)_picture.Material).SetShaderParameter("figure", _figure.GetTexture());
            }
            ShowsBody = _figure is not null;
        }
        var tilt = LocalMap.Tilt;
        _viewport.Size = new Vector2I(Math.Max(16, (int)Size.X), Math.Max(16, (int)(Size.Y / tilt.Rise)));
        var slab = LocalMap.Slab(scene.Eye, scene.Interior, scene.Covered);
        var (x, y, shown) = LocalMap.Frame(map, WorldGrid.Fo4ToGodot);
        LightFog((ShaderMaterial)_picture!.Material, map, scene, slab);
        var height = LocalMap.SkyHeight + slab.Cut - scene.Eye;
        var (size, offset) = tilt.Lens(shown, LocalMap.SkyHeight, height);
        _camera.SetFrustum((float)size, new Vector2(0, (float)offset), (float)LocalMap.SkyHeight, (float)(LocalMap.SkyHeight + slab.Depth));
        var at = tilt.Hover(x, y, height);
        var basis = new Basis(new Vector3((float)tilt.Right.X, 0, (float)tilt.Right.Z), new Vector3((float)tilt.Ahead.X, 0, (float)tilt.Ahead.Z), Vector3.Up);
        _camera.GlobalTransform = scene.Frame.GlobalTransform * new Transform3D(basis, new Vector3((float)at.X, (float)(scene.Eye + at.Y), (float)at.Z));
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        if (_figure is null || _figureCamera is null)
            return;
        _figure.Size = _viewport.Size;
        _figureCamera.SetFrustum(_camera.Size, _camera.FrustumOffset, _camera.Near, _camera.Far);
        _figureCamera.GlobalTransform = _camera.GlobalTransform;
        _figure.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    private (SubViewport Viewport, Camera3D Camera) MakeSight(string name, World3D? world, uint mask)
    {
        var viewport = new SubViewport { Name = name, OwnWorld3D = world is null, ProcessMode = ProcessModeEnum.Always, MeshLodThreshold = 0, TransparentBg = true };
        if (world is not null)
            viewport.World3D = world;
        var camera = new Camera3D { Environment = Daylight(), Attributes = LightingUnits.StorageAttributes(), Current = true, CullMask = mask };
        viewport.AddChild(camera);
        AddChild(viewport);
        return (viewport, camera);
    }

    private static void Stand(Node3D body, SubViewport viewport)
    {
        var copy = (Node3D)body.Duplicate(0);
        copy.Visible = true;
        DisableProcessRecursive(copy);
        viewport.AddChild(copy);
        copy.GlobalTransform = body.GlobalTransform;
    }

    private static void DisableProcessRecursive(Node node)
    {
        node.ProcessMode = ProcessModeEnum.Disabled;
        int count = node.GetChildCount();
        for (int i = 0; i < count; i++)
            DisableProcessRecursive(node.GetChild(i));
    }

    private static void LightFog(ShaderMaterial fog, MapModel map, LocalMapScene scene, LocalMapSlab slab)
    {
        var (at, across, along, lift) = (new Vector2[LitRooms], new Vector2[LitRooms], new Vector2[LitRooms], new float[LitRooms]);
        var count = 0;
        var toFrame = scene.Frame.GlobalTransform.AffineInverse();
        Vector2 Page(System.Numerics.Vector3 point)
        {
            var local = toFrame * new Vector3(point.X, point.Y, point.Z);
            var (x, y) = LocalMap.Tilt.Project(local.X, local.Y - scene.Eye, local.Z);
            var screen = map.WorldToScreen(x / WorldGrid.Fo4ToGodot, y / WorldGrid.Fo4ToGodot);
            return new Vector2((float)(screen.X / map.ViewWidth), (float)(screen.Y / map.ViewHeight));
        }
        foreach (var room in scene.Rooms?.Current ?? [])
        {
            if (count == LitRooms)
                break;
            var box = scene.Rooms!.Boxes[room];
            var floor = box.Centre - System.Numerics.Vector3.UnitY * box.Half.Y;
            var origin = Page(floor);
            var u = Page(floor + System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX * box.Half.X, box.Rotation)) - origin;
            var v = Page(floor + System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ * box.Half.Z, box.Rotation)) - origin;
            var det = u.X * v.Y - u.Y * v.X;
            if (Math.Abs(det) < 1e-9)
                continue;
            at[count] = origin;
            across[count] = new Vector2(v.Y, -v.X) / det;
            along[count] = new Vector2(-u.Y, u.X) / det;
            lift[count++] = (float)(origin.Y - Page(floor + System.Numerics.Vector3.UnitY * (float)Math.Max(0, scene.Frame.GlobalPosition.Y + slab.Cut - floor.Y)).Y);
        }
        fog.SetShaderParameter("room_at", at);
        fog.SetShaderParameter("room_across", across);
        fog.SetShaderParameter("room_along", along);
        fog.SetShaderParameter("room_lift", lift);
        fog.SetShaderParameter("rooms", count);
        fog.SetShaderParameter("aspect", (float)(map.ViewWidth / map.ViewHeight));
        fog.SetShaderParameter("visited", VisitedTone);
        fog.SetShaderParameter("masked", scene.Rooms is not null);
        fog.SetShaderParameter("shade", scene.Body is { } body && IsInstanceValid(body) ? (float)(ShadeMetres / WorldGrid.Fo4ToGodot * map.Zoom / map.ViewHeight) : 0f);
        if (scene.Body is { } stood && IsInstanceValid(stood))
            fog.SetShaderParameter("stand", Page(new System.Numerics.Vector3((float)stood.GlobalPosition.X, (float)stood.GlobalPosition.Y + Stood / 2, (float)stood.GlobalPosition.Z)));
        if (scene.Rooms is not { } known)
            return;
        var ground = (float)(scene.Frame.GlobalPosition.Y + scene.Eye - Stood);
        var corner = Page(new System.Numerics.Vector3((float)known.Area.Position.X, ground, (float)known.Area.Position.Y));
        var wide = Page(new System.Numerics.Vector3((float)known.Area.End.X, ground, (float)known.Area.Position.Y)) - corner;
        var deep = Page(new System.Numerics.Vector3((float)known.Area.Position.X, ground, (float)known.Area.End.Y)) - corner;
        var turn = wide.X * deep.Y - wide.Y * deep.X;
        fog.SetShaderParameter("mask_at", corner);
        fog.SetShaderParameter("mask_across", new Vector2(deep.Y, -deep.X) / turn);
        fog.SetShaderParameter("mask_along", new Vector2(-wide.Y, wide.X) / turn);
    }

    private void DropViewport()
    {
        ShowsBody = false;
        if (_picture is not null && IsInstanceValid(_picture))
            _picture.QueueFree();
        if (_viewport is not null && IsInstanceValid(_viewport))
            _viewport.QueueFree();
        if (_figure is not null && IsInstanceValid(_figure))
            _figure.QueueFree();
        _picture = null;
        _viewport = null;
        _camera = null;
        _figure = null;
        _figureCamera = null;
    }

    private static Shader? _fogShader;
    private static Godot.Environment? _daylight;

    private static Godot.Environment Daylight() => _daylight ??= new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color,
        BackgroundColor = Colors.Black,
        BackgroundIntensity = (float)LightingUnits.BackgroundIntensity,
        AmbientLightSource = Godot.Environment.AmbientSource.Color,
        AmbientLightColor = Colors.White,
        AmbientLightEnergy = FillLight,
        TonemapMode = Godot.Environment.ToneMapper.Filmic,
    };

    private static Vector2[] SliceFrame(Node3D frame, double height)
    {
        var lines = new List<float>();
        var known = new Dictionary<Shape3D, (Vector3[] Faces, Aabb Box)>();
        var toFrame = frame.GlobalTransform.AffineInverse();
        var scale = 1 / WorldGrid.Fo4ToGodot;
        var buffer = Array.Empty<double>();
        var pending = new Stack<Node>();
        pending.Push(frame);
        while (pending.TryPop(out var node))
        {
            if (node is Node3D { Visible: false } || node.IsInGroup(DoorGroup))
                continue;
            if (node is CollisionShape3D { Disabled: false, Shape: { } shape } holder && holder.GetParent() is StaticBody3D body && (body.CollisionLayer & PhysicsLayers.PlayerMask) != 0)
            {
                var place = toFrame * holder.GlobalTransform;
                if (shape is ConcavePolygonShape3D concave)
                    CutFaces(concave, place, height, scale, known, ref buffer, lines);
                else
                    CutSolid(shape, place, height, scale, lines);
            }
            int childCount = node.GetChildCount();
            for (int c = 0; c < childCount; c++)
                pending.Push(node.GetChild(c));
        }
        var points = new Vector2[lines.Count / 2];
        for (var i = 0; i < points.Length; i++)
            points[i] = new Vector2(lines[i * 2], lines[i * 2 + 1]);
        return points;
    }

    private static void CutFaces(ConcavePolygonShape3D shape, Transform3D place, double height, double scale,
                                 Dictionary<Shape3D, (Vector3[] Faces, Aabb Box)> known, ref double[] buffer, List<float> lines)
    {
        if (shape.ResourcePath.Contains(TerrainCollision, StringComparison.Ordinal))
            return;
        if (!known.TryGetValue(shape, out var mesh))
        {
            var faces = shape.GetFaces();
            var box = faces.Length > 0 ? new Aabb(faces[0], Vector3.Zero) : default;
            foreach (var point in faces)
                box = box.Expand(point);
            known[shape] = mesh = (faces, box);
        }
        var span = place * mesh.Box;
        if (height < span.Position.Y || height > span.End.Y)
            return;
        if (buffer.Length < mesh.Faces.Length * 3)
            buffer = new double[mesh.Faces.Length * 3];
        for (var i = 0; i < mesh.Faces.Length; i++)
        {
            var point = place * mesh.Faces[i];
            buffer[i * 3] = point.X;
            buffer[i * 3 + 1] = point.Y;
            buffer[i * 3 + 2] = point.Z;
        }
        LocalMap.Slice(buffer.AsSpan(0, mesh.Faces.Length * 3), height, scale, lines);
    }

    private static void CutSolid(Shape3D shape, Transform3D place, double height, double scale, List<float> lines)
    {
        Vector3[]? corners = shape switch
        {
            BoxShape3D box => Corners(box.Size / 2),
            ConvexPolygonShape3D convex => convex.Points,
            _ => null,
        };
        if (corners is null)
            return;
        var placed = new Vector3[corners.Length];
        for (var i = 0; i < corners.Length; i++)
            placed[i] = place * corners[i];
        var cut = new List<Vector2>();
        for (var i = 0; i < placed.Length; i++)
        {
            for (var j = i + 1; j < placed.Length; j++)
            {
                var (p, q) = (placed[i], placed[j]);
                if (p.Y > height == q.Y > height)
                    continue;
                var t = (height - p.Y) / (q.Y - p.Y);
                cut.Add(new Vector2((p.X + (q.X - p.X) * t) * scale, (p.Z + (q.Z - p.Z) * t) * scale));
            }
        }
        if (cut.Count < 3)
            return;
        var hull = Geometry2D.ConvexHull(cut.ToArray());
        for (var i = 0; i < hull.Length; i++)
        {
            var (from, to) = (hull[i], hull[(i + 1) % hull.Length]);
            if (from == to)
                continue;
            lines.Add((float)from.X);
            lines.Add((float)from.Y);
            lines.Add((float)to.X);
            lines.Add((float)to.Y);
        }
    }

    private static Vector3[] Corners(Vector3 half)
    {
        var corners = new Vector3[8];
        for (var i = 0; i < 8; i++)
            corners[i] = new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z);
        return corners;
    }
}
