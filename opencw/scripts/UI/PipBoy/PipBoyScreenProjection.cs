using Godot;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.PipBoy;

internal sealed class PipBoyScreenProjection
{
    private static (ulong Mesh, PipBoyScreenInset Inset) _measured;
    private readonly Control _menu;
    private readonly SubViewport _viewport;
    private readonly Control _root;
    private readonly MeshInstance3D _mesh;
    private readonly Material? _previous;
    private readonly StandardMaterial3D _material;
    private readonly List<GeometryInstance3D> _hiddenGlow = new();
    private readonly System.Numerics.Vector3[] _positions = [];
    private readonly HashSet<MouseButton> _held = new();
    private bool _inside;
    private readonly System.Numerics.Vector2[] _uvs = [];
    private readonly int[] _indices = [];

    private PipBoyScreenProjection(Control menu, MeshInstance3D mesh, Vector2I size)
    {
        _menu = menu;
        _mesh = mesh;
        _viewport = new SubViewport
        {
            Name = "PipBoyScreen",
            Size = size,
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
        _material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoTexture = _viewport.GetTexture(),
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
        };
        mesh.MaterialOverride = _material;
        foreach (var sibling in mesh.GetParent()?.GetChildren() ?? new Godot.Collections.Array<Node>())
        {
            if (sibling is GeometryInstance3D { Visible: true } glow && PipBoyScreen.IsGlowShape(glow.Name))
            {
                glow.Visible = false;
                _hiddenGlow.Add(glow);
            }
        }
    }

    public double TexelAspect { get; }

    public PipBoyScreenInset Inset { get; }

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
        var toScreen = screen.Transform.AffineInverse();
        foreach (var sibling in screen.GetParent()?.GetChildren() ?? new Godot.Collections.Array<Node>())
        {
            if (sibling == screen || sibling is not MeshInstance3D { Visible: true, Skin: null } part || PipBoyScreen.IsGlowShape(part.Name))
                continue;
            var (points, _, order) = ReadShape(part);
            var local = toScreen * part.Transform;
            corners.AddRange(order.Select(i => Numeric(local * points[i])));
        }
        return [.. corners];
    }

    private static System.Numerics.Vector3 Numeric(Vector3 point) => new((float)point.X, (float)point.Y, (float)point.Z);

    public static PipBoyScreenProjection Begin(Control menu, MeshInstance3D mesh, Vector2I size) => new(menu, mesh, size);

    public static MeshInstance3D? FindScreen(Node? root)
    {
        if (root is null || !GodotObject.IsInstanceValid(root))
            return null;
        if (root is MeshInstance3D mesh && PipBoyScreen.IsScreenShape(mesh.Name))
            return mesh;
        foreach (var child in root.GetChildren())
        {
            if (FindScreen(child) is { } found)
                return found;
        }
        return null;
    }

    public bool Shows(MeshInstance3D? mesh) => mesh == _mesh && Visible(_mesh);

    public static bool Visible(MeshInstance3D? mesh) => mesh is not null && GodotObject.IsInstanceValid(mesh) && mesh.IsInsideTree() && mesh.IsVisibleInTree()
        && mesh.GetViewport()?.GetCamera3D() is { } camera && camera.IsPositionInFrustum(mesh.GlobalTransform * mesh.GetAabb().GetCenter());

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

    private System.Numerics.Vector2? UvUnder(Vector2 cursor)
    {
        if (_menu.GetViewport()?.GetCamera3D() is not { } camera || !GodotObject.IsInstanceValid(_mesh))
            return null;
        var toMesh = _mesh.GlobalTransform.AffineInverse();
        return PipBoyScreen.UvAlong(Numeric(toMesh * camera.ProjectRayOrigin(cursor)), Numeric(toMesh.Basis * camera.ProjectRayNormal(cursor)),
            _positions, _uvs, _indices);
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

    public void Release()
    {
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
