using Godot;

namespace OpenCommonwealth.Services;

public static class PlacedRefBasis
{
    public static Basis EulerBasis(float rx, float ry, float rz, float scale) => ToBasis(Placement.PlacementTransform.Rows(rx, ry, rz, scale));

    public static Basis ActorBasis(float rx, float ry, float rz, float scale, bool fullRotation) =>
        ToBasis(Placement.PlacementTransform.ActorRows(rx, ry, rz, scale, fullRotation));

    public static Basis ReferenceBasis(PlacedRef r, float? scaleOverride = null)
    {
        var scale = scaleOverride ?? r.Scale;
        bool fullRotation = r.KeepFullActorRotation
            || (r.Flags & 0x200u) != 0
            || string.Equals(r.BaseType, "LeveledNpc", StringComparison.OrdinalIgnoreCase);
        return r.RecordType == "PlacedNpc"
            ? ActorBasis(r.Rotation.X, r.Rotation.Y, r.Rotation.Z, scale, fullRotation)
            : EulerBasis(r.Rotation.X, r.Rotation.Y, r.Rotation.Z, scale);
    }

    private static Basis ToBasis(double[] m) =>
        new(new Vector3(m[0], m[3], m[6]), new Vector3(m[1], m[4], m[7]), new Vector3(m[2], m[5], m[8]));

    public static Vector3 RefOrigin(PlacedRef r, float fo4OriginX, float fo4OriginY) =>
        new Vector3(r.Position.X - fo4OriginX, r.Position.Z, -(r.Position.Y - fo4OriginY)) * WorldScale.Fo4ToGodot;

    public static (Basis Basis, Vector3 Origin) RefTransform(PlacedRef r, float fo4OriginX, float fo4OriginY) =>
        (ReferenceBasis(r), RefOrigin(r, fo4OriginX, fo4OriginY));

    public static (Basis Basis, Vector3 Origin) MemberTransform(ScolPlacement placement)
    {
        var (rows, x, y, z) = PlacedRefTransform.Member(placement.Position, placement.Rotation, placement.Scale);
        return (ToBasis(rows), new Vector3(x, y, z));
    }
}
