namespace OpenCommonwealth.Services.Weapons;

using System.Numerics;
using Radicle.Interop;
using Vector3 = System.Numerics.Vector3;

public readonly record struct WeaponConnectPoint(string Name, Vector3 Position, Quaternion Rotation, float Scale)
{
    public static WeaponConnectPoint From(NifConnectPointInfo info)
    {
        var pos = new Vector3(
            float.IsFinite(info.WorldPosition.X) ? info.WorldPosition.X : 0f,
            float.IsFinite(info.WorldPosition.Y) ? info.WorldPosition.Y : 0f,
            float.IsFinite(info.WorldPosition.Z) ? info.WorldPosition.Z : 0f);
        var rot = Quaternion.Identity;
        if (info.Rotation is { Length: 4 } wxyz)
        {
            var q = new Quaternion(wxyz[1], wxyz[2], wxyz[3], wxyz[0]);
            var lenSq = q.LengthSquared();
            if (float.IsFinite(lenSq) && lenSq > 0f)
                rot = Quaternion.Normalize(q);
        }
        var scale = float.IsFinite(info.Scale) && info.Scale > 0f ? info.Scale : 1f;
        return new(info.Name, pos, rot, scale);
    }

    public Matrix4x4 Local => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Position);
}

public sealed record WeaponPartModel(string Key, IReadOnlyList<WeaponConnectPoint> Parents, IReadOnlyList<string> ChildTargets)
{
    public static WeaponPartModel From(string key, NifConnectPointSet set) =>
        new(key, set.Points.Select(WeaponConnectPoint.From).ToArray(), set.ChildTargets);
}

public readonly record struct WeaponPartPlacement(string Key, int ParentIndex, string? PointName, Matrix4x4 World)
{
    public bool Attached => PointName is not null || ParentIndex < 0;
}

public static class CompositeWeaponAssembler
{
    public static IReadOnlyList<WeaponPartPlacement> Assemble(WeaponPartModel receiver, IReadOnlyList<WeaponPartModel> mods)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(mods);
        var models = new List<WeaponPartModel> { receiver };
        var placed = new List<WeaponPartPlacement> { new(receiver.Key, -1, null, Matrix4x4.Identity) };
        var taken = new HashSet<(int Part, string Point)>();
        var pending = mods.ToList();
        for (var progress = true; progress && pending.Count > 0;)
        {
            progress = false;
            for (var i = 0; i < pending.Count; i++)
            {
                if (Slot(models, taken, pending[i]) is not var (parent, point)) continue;
                taken.Add((parent, point.Name));
                models.Add(pending[i]);
                placed.Add(new WeaponPartPlacement(pending[i].Key, parent, point.Name, point.Local * placed[parent].World));
                pending.RemoveAt(i--);
                progress = true;
            }
        }
        placed.AddRange(pending.Select(m => new WeaponPartPlacement(m.Key, 0, null, Matrix4x4.Identity)));
        return placed;
    }

    public static Matrix4x4 ToGodotMatrix(Matrix4x4 nifWorld, float scale = WorldScale.Fo4ToGodot) =>
        new(
            nifWorld.M11, nifWorld.M13, -nifWorld.M12, 0f,
            nifWorld.M31, nifWorld.M33, -nifWorld.M32, 0f,
            -nifWorld.M21, -nifWorld.M23, nifWorld.M22, 0f,
            nifWorld.M41 * scale, nifWorld.M43 * scale, -nifWorld.M42 * scale, 1f);

    private static (int Parent, WeaponConnectPoint Point)? Slot(List<WeaponPartModel> models, HashSet<(int Part, string Point)> taken, WeaponPartModel mod)
    {
        foreach (var target in mod.ChildTargets)
            for (var parent = 0; parent < models.Count; parent++)
                foreach (var point in models[parent].Parents)
                    if (MatchesConnectPoint(point.Name, target) && !taken.Contains((parent, point.Name)))
                        return (parent, point);
        return null;
    }

    public static bool MatchesConnectPoint(string parentName, string childTarget) =>
        !string.IsNullOrWhiteSpace(parentName)
        && !string.IsNullOrWhiteSpace(childTarget)
        && string.Equals(NormalizeConnectPoint(parentName), NormalizeConnectPoint(childTarget), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeConnectPoint(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 2 && trimmed[1] == '-' && (trimmed[0] is 'P' or 'p' or 'C' or 'c')
            ? trimmed[2..]
            : trimmed;
    }
}
