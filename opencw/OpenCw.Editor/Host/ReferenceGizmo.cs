using System;
using Godot;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Editor;

public static class ReferenceGizmo
{
    private const double Tolerance = 0.0001;
    private static readonly Basis Fo4Axes = new(new Vector3(1, 0, 0), new Vector3(0, 0, -1), new Vector3(0, 1, 0));

    // Constraint: baseline is the node transform that shows edit.Original; it carries cell origin and decal size.
    public static Transform3D NodeTransform(ReferenceEdit edit, Transform3D baseline)
    {
        var original = edit.Original;
        var position = edit.Position;
        var origin = baseline.Origin + new Vector3(position.X - original.Position.X, position.Z - original.Position.Z,
            original.Position.Y - position.Y) * WorldScale.Fo4ToGodot;
        var turn = Rotation(edit.RotationRadians) * Rotation(original.Rotation).Inverse();
        var factor = Uniform(edit.Scale) / Uniform(original.Scale);
        var basis = turn * baseline.Basis;
        return new Transform3D(new Basis(basis.X * factor, basis.Y * factor, basis.Z * factor), origin);
    }

    public static void Read(ReferenceEdit edit, Transform3D baseline, Transform3D node)
    {
        var original = edit.Original;
        var moved = (node.Origin - baseline.Origin) / WorldScale.Fo4ToGodot;
        edit.Position = new Vec3((float)(original.Position.X + moved.X), (float)(original.Position.Y - moved.Z),
            (float)(original.Position.Z + moved.Y));

        if (node.Basis.Determinant() * baseline.Basis.Determinant() <= 0) return;

        var factor = Furthest(Furthest(node.Basis.X.Length() / baseline.Basis.X.Length(),
            node.Basis.Y.Length() / baseline.Basis.Y.Length()), node.Basis.Z.Length() / baseline.Basis.Z.Length());
        var scale = (float)(Uniform(original.Scale) * factor);
        if (Math.Abs(scale - edit.Scale) >= Tolerance)
            edit.Scale = Math.Abs(factor - 1) < Tolerance ? original.Scale : scale;

        var rotation = node.Basis.Orthonormalized() * baseline.Basis.Orthonormalized().Inverse() * Rotation(original.Rotation);
        if (Same(rotation, Rotation(original.Rotation))) edit.RotationDegrees = Degrees(original.Rotation);
        else if (!Same(rotation, Rotation(edit.RotationRadians))) edit.RotationDegrees = Degrees(Euler(rotation));
    }

    private static float Uniform(float scale) => float.IsFinite(scale) && scale > 0f ? scale : 1f;

    private static double Furthest(double a, double b) => Math.Abs(b - 1) > Math.Abs(a - 1) ? b : a;

    private static Basis Rotation(Vec3 radians) => PlacedRefBasis.EulerBasis(radians.X, radians.Y, radians.Z, 1f);

    private static bool Same(Basis a, Basis b) =>
        a.X.DistanceTo(b.X) < Tolerance && a.Y.DistanceTo(b.Y) < Tolerance && a.Z.DistanceTo(b.Z) < Tolerance;

    // Constraint: inverts Fo4Rotation.GodotMatrix, which is M * Rx(-x) * Ry(-y) * Rz(-z) * transpose(M).
    private static Vec3 Euler(Basis rotation)
    {
        var r = Fo4Axes.Transposed() * rotation * Fo4Axes;
        var cosY = Math.Sqrt(r.X.X * r.X.X + r.Y.X * r.Y.X);
        var y = Math.Atan2(r.Z.X, cosY);
        var locked = cosY < 0.000001;
        var x = locked ? Math.Atan2(r.Y.Z, r.Y.Y) : Math.Atan2(-r.Z.Y, r.Z.Z);
        var z = locked ? 0 : Math.Atan2(-r.Y.X, r.X.X);
        return new Vec3((float)-x, (float)-y, (float)-z);
    }

    private static Vec3 Degrees(Vec3 radians) => new(
        (float)(radians.X * 180.0 / Math.PI), (float)(radians.Y * 180.0 / Math.PI), (float)(radians.Z * 180.0 / Math.PI));
}
