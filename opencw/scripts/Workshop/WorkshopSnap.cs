namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

public readonly record struct SnapPoint(string Name, Vector3 Position, float Yaw);

public sealed record SnapPointSet(IReadOnlyList<SnapPoint> Points, float? GroundHeight)
{
    public static readonly SnapPointSet Empty = new(Array.Empty<SnapPoint>(), null);
}

public readonly record struct SnapMatch(Vector3 Origin, double Yaw, int World);

public static class WorkshopSnap
{
    public const string RadiusSetting = "fWorkshopItemConnectPointQueryRadius:Workshop";
    public const string Parent = "WorkshopConnectPoints";
    public const string GroundPoint = "P-WS-Origin";

    private static readonly HashSet<string> NotTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        GroundPoint, "P-WS-SinkMax", "P-WS-Rotation", "P-WS-AutoPlace", "P-WS-Snap", "p-AttachLight",
    };

    public static SnapPointSet From(IEnumerable<NifConnectPointInfo> points, float scale)
    {
        var targets = new List<SnapPoint>();
        float? ground = null;
        foreach (var point in points)
        {
            if (!string.Equals(point.Parent, Parent, StringComparison.OrdinalIgnoreCase)) continue;
            // NIF is z-up; the converted models are y-up as (x, z, -y).
            var position = new Vector3(point.WorldPosition.X, point.WorldPosition.Z, -point.WorldPosition.Y) * scale;
            if (string.Equals(point.Name, GroundPoint, StringComparison.OrdinalIgnoreCase)) ground = (float)position.Y;
            if (!NotTargets.Contains(point.Name)) targets.Add(new SnapPoint(point.Name, position, Heading(point.Rotation)));
        }
        return new SnapPointSet(targets, ground);
    }

    private static float Heading(float[] wxyz)
    {
        if (wxyz is not { Length: 4 }) return 0f;
        var turn = System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(wxyz[1], wxyz[2], wxyz[3], wxyz[0]));
        var side = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, turn);
        if (side.X * side.X + side.Y * side.Y > 0.25f) return MathF.Atan2(side.Y, side.X);
        var ahead = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, turn);
        return MathF.Atan2(ahead.Y, ahead.X) - MathF.PI / 2f;
    }

    public static SnapMatch? Best(IReadOnlyList<SnapPoint> held, Vector3 origin, double yaw, IReadOnlyList<SnapPoint> world, double radius,
        Func<Vector3, bool>? allowed = null)
    {
        var turned = new Basis(Vector3.Up, yaw);
        var nearest = radius;
        SnapMatch? best = null;
        foreach (var own in held)
        {
            var at = origin + turned * own.Position;
            for (var index = 0; index < world.Count; index++)
            {
                if (!string.Equals(own.Name, world[index].Name, StringComparison.OrdinalIgnoreCase)) continue;
                var distance = at.DistanceTo(world[index].Position);
                if (distance > nearest || (best is not null && distance >= nearest)) continue;
                var target = world[index];
                var aligned = yaw + Math.IEEERemainder(target.Yaw - own.Yaw - yaw, Math.PI);
                var match = new SnapMatch(target.Position - new Basis(Vector3.Up, aligned) * own.Position, aligned, index);
                if (allowed is not null && !allowed(match.Origin)) continue;
                nearest = distance;
                best = match;
            }
        }
        return best;
    }

    public static (Vector3 Size, Vector3 Center)? Grounded((Vector3 Size, Vector3 Center)? probe, float? ground)
    {
        if (probe is not { } box || ground is not { } height) return probe;
        var bottom = height + WorkshopFootprint.Margin;
        var size = Mathf.Max(WorkshopFootprint.MinSize, box.Center.Y + box.Size.Y * 0.5f - bottom);
        return (new Vector3(box.Size.X, size, box.Size.Z), new Vector3(box.Center.X, bottom + size * 0.5f, box.Center.Z));
    }

    public static SnapPointSet Read(string baseKey)
    {
        if (!PlayRecordAccess.TryParseFormKey(baseKey, out var key)) return SnapPointSet.Empty;
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var env = records.Environment;
                return env.Winner(key) is { } record ? ModelPathResolver.PrimaryModelPath(env, record) : null;
            }, out var model, ex => GD.PushWarning($"[Workshop] snap point record read failed: {ex.Message}")) || !ModelPathResolver.IsNif(model))
            return SnapPointSet.Empty;
        try
        {
            var bytes = TextureService.FindNifData(model!)?.Read();
            if (bytes is { Length: > 0 }) return From(NifConnectPoints.Read(bytes).Points, WorldScale.Fo4ToGodot);
            GD.PushWarning($"[Workshop] no mesh data for snap points: {model}");
        }
        catch (Exception ex) when (ex is RadicleException or RadicleAbiMismatchException or DllNotFoundException
            or BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"[Workshop] snap point read failed for {model}: {ex.Message}");
        }
        return SnapPointSet.Empty;
    }
}
}
