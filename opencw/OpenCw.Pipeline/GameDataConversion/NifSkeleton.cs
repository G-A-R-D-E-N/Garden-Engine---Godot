using System.Numerics;
using Radicle.Interop;
using Vector3 = System.Numerics.Vector3;

namespace OpenCommonwealth.Services.GameDataConversion;

public sealed record NifSkeletonBones(string[] Names, int[] Parents, HkxPlainPose[] Rest);

public static class NifSkeleton
{
    public static bool IsNif(ReadOnlySpan<byte> bytes) => NifHeader.Read(bytes).Readable;

    public static NifSkeletonBones Read(ReadOnlySpan<byte> bytes) => FromNodes(NifFile.FromBytes(bytes).Nodes);

    public static NifSkeletonBones FromNodes(IReadOnlyList<NifNode> nodes)
    {
        int Depth(int node)
        {
            int depth = 0;
            for (int parent = nodes[node].ParentIndex; parent >= 0; parent = nodes[parent].ParentIndex)
                if (++depth > nodes.Count) throw new InvalidDataException("NIF skeleton has a parent cycle.");
            return depth;
        }

        // Constraint: bone consumers require every parent before its children and unique, non-empty names.
        int[] order = [.. Enumerable.Range(0, nodes.Count).OrderBy(Depth)];
        var boneOf = new int[nodes.Count];
        for (int i = 0; i < order.Length; i++) boneOf[order[i]] = i;
        var names = new string[order.Length];
        var parents = new int[order.Length];
        var rest = new HkxPlainPose[order.Length];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < order.Length; i++)
        {
            var node = nodes[order[i]];
            names[i] = node.Name.Length > 0 && seen.Add(node.Name) ? node.Name : $"{node.Name}#{order[i]}";
            parents[i] = node.ParentIndex < 0 ? -1 : boneOf[node.ParentIndex];
            var r = node.Rotation;
            var q = Quaternion.CreateFromRotationMatrix(new Matrix4x4(r[0], r[3], r[6], 0, r[1], r[4], r[7], 0, r[2], r[5], r[8], 0, 0, 0, 0, 1));
            var t = node.Translation * WorldScale.Fo4ToGodot;
            rest[i] = new HkxPlainPose(new Vector3(t.X, t.Z, -t.Y), new Quaternion(q.X, q.Z, -q.Y, q.W), new Vector3(node.Scale));
        }
        return new NifSkeletonBones(names, parents, rest);
    }
}
