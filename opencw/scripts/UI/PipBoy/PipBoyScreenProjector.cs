using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

internal sealed class PipBoyScreenProjector
{
    private const string ScreenShaderCode = """
        shader_type spatial;
        render_mode unshaded, cull_back;
        uniform sampler2D screen_texture : source_color, filter_linear;
        uniform vec3 phosphor_tint = vec3(0.18, 1.0, 0.32);
        uniform float tint_strength = 0.14;
        uniform float scanline_strength = 0.08;
        uniform float scanline_count = 350.0;
        uniform float emissive_gain = 0.85;
        void fragment() {
            vec4 sample = texture(screen_texture, UV);
            float wave = 0.5 + 0.5 * sin(UV.y * scanline_count * 6.2831853);
            float scan = 1.0 - scanline_strength * wave;
            vec3 tinted = mix(sample.rgb, sample.rgb * phosphor_tint, tint_strength);
            ALBEDO = tinted * scan * emissive_gain;
        }
        """;

    private static Shader? _screenShader;
    private static (ulong Mesh, PipBoyScreenInset Inset) _measured;
    private readonly Control _menu;
    private readonly SubViewport _viewport;
    private readonly Control _root;
    private readonly MeshInstance3D _mesh;
    private readonly Material? _previous;
    private readonly ShaderMaterial _material;
    private readonly Camera3D? _camera;
    private readonly bool _firstPerson;
    private readonly double _previousFov;
    private readonly double _pipBoyFov;
    private readonly List<GeometryInstance3D> _hiddenGlow = new();
    private readonly System.Numerics.Vector3[] _positions = [];
    private readonly HashSet<MouseButton> _held = new();
    private bool _inside;
    private bool _examineMode;
    private TextureRect? _examineView;
    private readonly System.Numerics.Vector2[] _uvs = [];
    private readonly int[] _indices = [];

    private PipBoyScreenProjector(Control menu, MeshInstance3D mesh, Vector2I size, bool firstPerson)
    {
        _menu = menu;
        _mesh = mesh;
        _firstPerson = firstPerson;
        _viewport = new SubViewport
        {
            Name = "PipBoyScreen",
            Size = size,
            Disable3D = true,
            ProcessMode = Node.ProcessModeEnum.Always,
            TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        _root = new Control { Name = "Screen", MouseFilter = Control.MouseFilterEnum.Ignore };
        var fill = new ColorRect { Name = "Glass", Color = PipBoyStyle.ScreenFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        _viewport.AddChild(fill);
        fill.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _viewport.AddChild(_root);
        (var points, _uvs, _indices) = ReadShape(mesh);
        _positions = points.Select(Numeric).ToArray();
        TexelAspect = PipBoyScreen.TexelAspect(_positions, _uvs, _indices);
        var shape = mesh.Mesh?.GetInstanceId() ?? 0;
        if (_measured.Mesh != shape)
            _measured = (shape, PipBoyScreen.VisibleInset(_positions, _uvs, _indices, ReadBezel(mesh)));
        Inset = _measured.Inset;
        var glass = Inset;
        _root.AnchorLeft = (float)glass.Left;
        _root.AnchorTop = (float)glass.Top;
        _root.AnchorRight = (float)(1 - glass.Right);
        _root.AnchorBottom = (float)(1 - glass.Bottom);
        _root.OffsetLeft = _root.OffsetTop = _root.OffsetRight = _root.OffsetBottom = 0;
        var children = menu.GetChildren().ToArray();
        var focus = menu.GetViewport()?.GuiGetFocusOwner();
        menu.AddChild(_viewport);
        Move(children, menu, _root, focus);
        _previous = mesh.MaterialOverride;
        _material = BuildScreenMaterial(_viewport.GetTexture());
        mesh.MaterialOverride = _material;
        HideGlowSiblings(mesh);
        if (firstPerson && mesh.GetViewport()?.GetCamera3D() is { } camera && GodotObject.IsInstanceValid(camera))
        {
            var vpSize = mesh.GetViewport().GetVisibleRect().Size;
            double aspect = vpSize.Y > 0 ? vpSize.X / vpSize.Y : 16.0 / 9.0;
            _camera = camera;
            _previousFov = camera.Fov;
            _pipBoyFov = PipBoyWearableRules.ResolvePipBoyVerticalFov(
                EngineDefaultSettings.Number(PipBoyWearableRules.PipBoyFovSetting),
                aspect);
            if (camera.GetParent() is CameraRig rig)
                rig.SetPipBoyFovOverride((float)_pipBoyFov);
            else
                camera.Fov = _pipBoyFov;
        }
    }

    public double TexelAspect { get; }

    public PipBoyScreenInset Inset { get; }

    public Vector2I ViewportSize => _viewport.Size;

    public bool ExamineMode => _examineMode;

    public bool ToggleExamineMode()
    {
        SetExamineMode(!_examineMode);
        return _examineMode;
    }

    public void SetExamineMode(bool on)
    {
        _examineMode = on;
        if (_camera is not null && GodotObject.IsInstanceValid(_camera))
        {
            if (_examineView is not null && GodotObject.IsInstanceValid(_examineView))
                _examineView.Visible = false;
            var zoomFov = on ? Math.Max(PipBoyWearableRules.MinPipBoyVerticalFov, _pipBoyFov * 0.72) : _pipBoyFov;
            if (_camera.GetParent() is CameraRig rig)
                rig.SetPipBoyFovOverride((float)zoomFov);
            else
                _camera.Fov = zoomFov;
            return;
        }
        if (!on)
        {
            if (_examineView is not null && GodotObject.IsInstanceValid(_examineView))
                _examineView.Visible = false;
            return;
        }
        if (_examineView is null || !GodotObject.IsInstanceValid(_examineView))
        {
            _examineView = new TextureRect
            {
                Name = "PipBoyExamine",
                Texture = _viewport.GetTexture(),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            _menu.AddChild(_examineView);
            _examineView.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        }
        _examineView.Visible = true;
    }

    public static PipBoyScreenProjector Begin(Control menu, MeshInstance3D mesh, Vector2I size, bool firstPerson = false) =>
        new(menu, mesh, size, firstPerson);

    public static MeshInstance3D? FindVisibleScreen(Node? root)
    {
        MeshInstance3D? fallback = null;
        MeshInstance3D? visibleInTree = null;
        FindScreenRecursive(root, ref fallback, ref visibleInTree, out var inFrustum);
        return inFrustum ?? visibleInTree ?? fallback;
    }

    public static bool Visible(MeshInstance3D? mesh) =>
        mesh is not null && GodotObject.IsInstanceValid(mesh) && mesh.IsInsideTree() && mesh.IsVisibleInTree();

    public static string DiagnosticReason(MeshInstance3D? mesh, bool visible, float blend, bool requireRaise, PipBoyProjectionMode mode)
    {
        if (mode == PipBoyProjectionMode.Projected3D)
            return "projected";
        if (mesh is null || !GodotObject.IsInstanceValid(mesh))
            return "no_screen_mesh";
        if (!mesh.IsInsideTree() || !mesh.IsVisibleInTree())
            return "mesh_hidden";
        if (!visible)
            return "outside_frustum";
        if (requireRaise && (!float.IsFinite(blend) || blend < PipBoyWearableRules.DefaultRaiseBlendThreshold))
            return "waiting_for_raise_blend";
        return "closed";
    }

    public bool Shows(MeshInstance3D? mesh, bool firstPerson) => mesh == _mesh && _firstPerson == firstPerson && Visible(_mesh);

    public void Resize(Vector2I size)
    {
        if (_viewport.Size != size)
            _viewport.Size = size;
    }

    public bool Forward(InputEvent input)
    {
        if (input is not InputEventKey || _viewport.GuiGetFocusOwner() is not LineEdit)
            return false;
        _viewport.PushInput(input);
        return _viewport.IsInputHandled();
    }

    public bool ForwardMouse(InputEventMouse input, Func<InputEvent, bool>? pointer)
    {
        var button = input as InputEventMouseButton;
        var uv = UvUnder(input.GlobalPosition);
        var released = button is { Pressed: false } && _held.Remove(button.ButtonIndex);
        if (uv is null && !released)
        {
            if (_held.Count == 0)
                Leave();
            return false;
        }
        if (uv is not null)
            Enter();
        if (button is { Pressed: true })
            _held.Add(button.ButtonIndex);
        var mapped = (InputEventMouse)input.Duplicate();
        mapped.Position = mapped.GlobalPosition = uv is { } at ? InTexture(at) : -Vector2.One;
        if (uv is null && mapped is InputEventMouseButton off)
            off.Canceled = true;
        if (mapped is InputEventMouseMotion motion && UvUnder(input.GlobalPosition - motion.Relative) is { } previous)
            motion.Relative = motion.Position - InTexture(previous);
        _viewport.PushInput(mapped, true);
        var handled = _viewport.IsInputHandled();
        if (!handled)
        {
            mapped.Position -= _root.Position;
            handled = pointer?.Invoke(mapped) == true;
        }
        if (uv is null && _held.Count == 0)
            Leave();
        return handled;
    }

    public void Release()
    {
        _examineMode = false;
        if (_examineView is not null && GodotObject.IsInstanceValid(_examineView))
        {
            _examineView.GetParent()?.RemoveChild(_examineView);
            _examineView.QueueFree();
        }
        _examineView = null;
        if (_camera is not null && GodotObject.IsInstanceValid(_camera))
        {
            if (_camera.GetParent() is CameraRig rig)
                rig.SetPipBoyFovOverride(null);
            else if (Math.Abs(_camera.Fov - _pipBoyFov) <= 0.1)
                _camera.Fov = _previousFov;
        }
        if (GodotObject.IsInstanceValid(_mesh) && _mesh.MaterialOverride == _material)
            _mesh.MaterialOverride = _previous;
        foreach (var glow in _hiddenGlow)
        {
            if (GodotObject.IsInstanceValid(glow))
                glow.Visible = true;
        }
        _hiddenGlow.Clear();
    }

    public void End()
    {
        Leave();
        Release();
        Move(_root.GetChildren().ToArray(), _root, _menu, _viewport.GuiGetFocusOwner());
        _menu.RemoveChild(_viewport);
        _viewport.QueueFree();
    }

    private static ShaderMaterial BuildScreenMaterial(ViewportTexture texture)
    {
        var tint = PipboyPrefs.Load();
        var material = new ShaderMaterial
        {
            Shader = _screenShader ??= new Shader { Code = ScreenShaderCode },
        };
        material.SetShaderParameter("screen_texture", texture);
        material.SetShaderParameter("phosphor_tint", new Vector3((float)tint.R, (float)tint.G, (float)tint.B));
        return material;
    }

    private void HideGlowSiblings(MeshInstance3D mesh)
    {
        foreach (var sibling in mesh.GetParent()?.GetChildren() ?? new Godot.Collections.Array<Node>())
        {
            if (sibling is GeometryInstance3D { Visible: true } glow && PipBoyScreen.IsGlowShape(glow.Name))
            {
                glow.Visible = false;
                _hiddenGlow.Add(glow);
            }
        }
    }

    private static void FindScreenRecursive(Node? root, ref MeshInstance3D? fallback, ref MeshInstance3D? visibleInTree, out MeshInstance3D? inFrustum)
    {
        inFrustum = null;
        if (root is null || !GodotObject.IsInstanceValid(root))
            return;
        if (root is MeshInstance3D mesh && PipBoyWearableRules.IsScreenSurfaceName(mesh.Name))
        {
            if (Visible(mesh))
            {
                inFrustum = mesh;
                return;
            }
            if (mesh.IsInsideTree() && mesh.IsVisibleInTree())
                visibleInTree ??= mesh;
            else
                fallback ??= mesh;
        }
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            FindScreenRecursive(root.GetChild(i), ref fallback, ref visibleInTree, out inFrustum);
            if (inFrustum is not null)
                return;
        }
    }

    private static (Vector3[] Positions, System.Numerics.Vector2[] Uvs, int[] Indices) ReadShape(MeshInstance3D mesh)
    {
        var vertices = new List<Vector3>();
        var uvs = new List<System.Numerics.Vector2>();
        var indices = new List<int>();
        var arrayMesh = mesh.Mesh as ArrayMesh;
        for (var surface = 0; surface < (arrayMesh?.GetSurfaceCount() ?? 0); surface++)
        {
            var arrays = arrayMesh!.SurfaceGetArrays(surface);
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var coords = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            if (coords.Length != points.Length)
                continue;
            var first = vertices.Count;
            var order = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            indices.AddRange(order.Length > 0 ? order.Select(i => i + first) : Enumerable.Range(first, points.Length));
            vertices.AddRange(points);
            uvs.AddRange(coords.Select(uv => new System.Numerics.Vector2((float)uv.X, (float)uv.Y)));
        }
        return ([.. vertices], [.. uvs], [.. indices]);
    }

    private static System.Numerics.Vector3[] ReadBezel(MeshInstance3D screen)
    {
        var corners = new List<System.Numerics.Vector3>();
        var toScreen = screen.GlobalTransform.AffineInverse();
        var root = FindWearableRoot(screen);
        CollectBezelTriangles(root, screen, toScreen, corners, onlyTagged: root is Skeleton3D && HasTaggedWearableChild(root));
        return [.. corners];
    }

    private static Node FindWearableRoot(Node screen)
    {
        var immediate = screen.GetParent();
        if (immediate is null)
            return screen;
        if (immediate is Skeleton3D || immediate is BoneAttachment3D
            || string.Equals(immediate.Name, PipBoyWearable.ModelRootNodeName, StringComparison.Ordinal))
            return immediate;
        var current = immediate;
        while (current.GetParent() is { } parent && parent is not Window && parent is not SubViewport)
        {
            if (parent is Skeleton3D)
                return current;
            current = parent;
            if (current is BoneAttachment3D || string.Equals(current.Name, PipBoyWearable.ModelRootNodeName, StringComparison.Ordinal))
                return current;
        }
        return immediate;
    }

    private static bool HasTaggedWearableChild(Node root)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (PipBoyWearable.IsWearablePart(root.GetChild(i)))
                return true;
        }
        return false;
    }

    private static void CollectBezelTriangles(Node root, MeshInstance3D screen, Transform3D toScreen, List<System.Numerics.Vector3> corners, bool onlyTagged = false)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (!GodotObject.IsInstanceValid(child))
                continue;
            if (onlyTagged && !PipBoyWearable.IsWearablePart(child))
                continue;
            if (child != screen && child is MeshInstance3D { Visible: true } part && !PipBoyScreen.IsGlowShape(part.Name))
            {
                var (points, _, order) = ReadShape(part);
                var local = toScreen * part.GlobalTransform;
                for (int k = 0; k < order.Length; k++)
                    corners.Add(Numeric(local * points[order[k]]));
            }
            CollectBezelTriangles(child, screen, toScreen, corners);
        }
    }

    private static System.Numerics.Vector3 Numeric(Vector3 point) => new((float)point.X, (float)point.Y, (float)point.Z);

    private System.Numerics.Vector2? UvUnder(Vector2 cursor)
    {
        if (_examineMode && _examineView is { Visible: true } && GodotObject.IsInstanceValid(_examineView))
            return ExamineUvUnder(cursor);
        if (_menu.GetViewport()?.GetCamera3D() is not { } camera || !GodotObject.IsInstanceValid(_mesh))
            return null;
        var toMesh = _mesh.GlobalTransform.AffineInverse();
        return PipBoyScreen.UvAlong(Numeric(toMesh * camera.ProjectRayOrigin(cursor)), Numeric(toMesh.Basis * camera.ProjectRayNormal(cursor)),
            _positions, _uvs, _indices);
    }

    private System.Numerics.Vector2? ExamineUvUnder(Vector2 cursor)
    {
        var rect = _examineView!.GetGlobalRect();
        var tex = _viewport.Size;
        if (rect.Size.X <= 0 || rect.Size.Y <= 0 || tex.X <= 0 || tex.Y <= 0)
            return null;
        var scale = Math.Min(rect.Size.X / tex.X, rect.Size.Y / tex.Y);
        var drawnW = tex.X * scale;
        var drawnH = tex.Y * scale;
        var left = rect.Position.X + (rect.Size.X - drawnW) * 0.5f;
        var top = rect.Position.Y + (rect.Size.Y - drawnH) * 0.5f;
        var u = (cursor.X - left) / drawnW;
        var v = (cursor.Y - top) / drawnH;
        return u is >= 0 and <= 1 && v is >= 0 and <= 1 ? new System.Numerics.Vector2((float)u, (float)v) : null;
    }

    private void Enter()
    {
        if (!_inside)
            _viewport.NotifyMouseEntered();
        _inside = true;
    }

    private void Leave()
    {
        if (_inside)
            _viewport.NotifyMouseExited();
        _inside = false;
    }

    private Vector2 InTexture(System.Numerics.Vector2 uv) => new(uv.X * _viewport.Size.X, uv.Y * _viewport.Size.Y);

    private static void Move(Node[] children, Node from, Node to, Control? focus)
    {
        foreach (var child in children)
        {
            from.RemoveChild(child);
            to.AddChild(child);
        }
        if (focus is not null && GodotObject.IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
    }
}
