using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Hlod;

public static class HlodClusterBuilder
{
    public const int GpuNodeStrideBytes = 64;

    public static HlodClusterMesh BuildMeshlets(ReadOnlySpan<float> positions, ReadOnlySpan<int> indices,
                                                int maxVerts = HlodClusterDag.MaxClusterVertices,
                                                int maxTris = HlodClusterDag.MaxClusterTriangles)
    {
        if (positions.Length % 3 != 0) throw new ArgumentException("Positions must be XYZ triples.", nameof(positions));
        if (indices.Length % 3 != 0) throw new ArgumentException("Indices must be triangle triples.", nameof(indices));
        if (maxVerts < 3) throw new ArgumentOutOfRangeException(nameof(maxVerts));
        if (maxTris < 1) throw new ArgumentOutOfRangeException(nameof(maxTris));

        int triCount = indices.Length / 3;
        if (triCount == 0) return new HlodClusterMesh(Array.Empty<int>(), Array.Empty<HlodClusterNode>());

        int vertCount = positions.Length / 3;
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        for (int v = 0; v < vertCount; v++)
        {
            float x = positions[v * 3], y = positions[v * 3 + 1], z = positions[v * 3 + 2];
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
        }
        float invX = maxX > minX ? 1023f / (maxX - minX) : 0f;
        float invY = maxY > minY ? 1023f / (maxY - minY) : 0f;
        float invZ = maxZ > minZ ? 1023f / (maxZ - minZ) : 0f;

        var order = new int[triCount];
        var codes = new uint[triCount];
        for (int t = 0; t < triCount; t++)
        {
            order[t] = t;
            int a = indices[t * 3], b = indices[t * 3 + 1], c = indices[t * 3 + 2];
            float cx = (positions[a * 3] + positions[b * 3] + positions[c * 3]) * (1f / 3f);
            float cy = (positions[a * 3 + 1] + positions[b * 3 + 1] + positions[c * 3 + 1]) * (1f / 3f);
            float cz = (positions[a * 3 + 2] + positions[b * 3 + 2] + positions[c * 3 + 2]) * (1f / 3f);
            uint mx = (uint)Math.Clamp((int)((cx - minX) * invX), 0, 1023);
            uint my = (uint)Math.Clamp((int)((cy - minY) * invY), 0, 1023);
            uint mz = (uint)Math.Clamp((int)((cz - minZ) * invZ), 0, 1023);
            codes[t] = Morton3D(mx, my, mz);
        }
        Array.Sort(codes, order);

        var outIndices = new int[indices.Length];
        var nodes = new List<HlodClusterNode>();
        bool limitVerts = maxVerts < int.MaxValue;
        var clusterVerts = limitVerts ? new HashSet<int>(Math.Min(maxVerts, 4096)) : null;
        int outCursor = 0;
        int clusterStart = 0;
        int clusterTris = 0;

        for (int k = 0; k < triCount; k++)
        {
            int t = order[k];
            int a = indices[t * 3], b = indices[t * 3 + 1], c = indices[t * 3 + 2];
            int added = limitVerts
                ? ((clusterVerts!.Contains(a) ? 0 : 1) + (b != a && !clusterVerts.Contains(b) ? 1 : 0) +
                   (c != a && c != b && !clusterVerts.Contains(c) ? 1 : 0))
                : 0;
            if (clusterTris > 0 && (clusterTris >= maxTris || (limitVerts && clusterVerts!.Count + added > maxVerts)))
            {
                nodes.Add(MakeLeafNode(nodes.Count, positions, outIndices, clusterStart, clusterTris));
                clusterVerts?.Clear();
                clusterStart = outCursor;
                clusterTris = 0;
            }
            outIndices[outCursor++] = a;
            outIndices[outCursor++] = b;
            outIndices[outCursor++] = c;
            if (limitVerts)
            {
                clusterVerts!.Add(a);
                clusterVerts.Add(b);
                clusterVerts.Add(c);
            }
            clusterTris++;
        }
        if (clusterTris > 0)
            nodes.Add(MakeLeafNode(nodes.Count, positions, outIndices, clusterStart, clusterTris));

        return new HlodClusterMesh(outIndices, nodes.ToArray());
    }

    public static HlodClusterNode[] BuildHierarchy(IReadOnlyList<HlodClusterNode> leaves, int groupSize = 4, double baseError = 0.05)
    {
        if (groupSize < 2) throw new ArgumentOutOfRangeException(nameof(groupSize));
        if (baseError <= 0.0 || !double.IsFinite(baseError)) throw new ArgumentOutOfRangeException(nameof(baseError));
        if (leaves.Count == 0) return Array.Empty<HlodClusterNode>();
        if (leaves.Count == 1)
            return new[] { leaves[0] with { Id = 0, GroupId = 0, ParentGroupId = -1, ParentError = double.PositiveInfinity } };

        var all = new List<HlodClusterNode>(leaves.Count * 2);
        var current = new List<int>(leaves.Count);
        for (int i = 0; i < leaves.Count; i++)
        {
            all.Add(leaves[i] with { Id = i, GroupId = i, ParentGroupId = -1, SelfError = 0.0, ParentError = double.PositiveInfinity });
            current.Add(i);
        }

        int nextGroupId = leaves.Count;
        int level = 0;
        while (current.Count > 1)
        {
            double levelError = baseError * Math.Pow(2.0, level);
            var next = new List<int>((current.Count + groupSize - 1) / groupSize);
            for (int i = 0; i < current.Count; i += groupSize)
            {
                int count = Math.Min(groupSize, current.Count - i);
                if (count == 1)
                {
                    next.Add(current[i]);
                    continue;
                }
                int groupId = nextGroupId++;
                var (px, py, pz, pr) = UnionSphere(all, current, i, count);
                double maxChildError = 0.0;
                int firstIndex = all[current[i]].FirstIndex;
                int totalTris = 0;
                for (int j = 0; j < count; j++)
                {
                    var child = all[current[i + j]];
                    if (child.SelfError > maxChildError) maxChildError = child.SelfError;
                    totalTris += child.TriangleCount;
                }
                double parentError = maxChildError + levelError;
                for (int j = 0; j < count; j++)
                {
                    int idx = current[i + j];
                    all[idx] = all[idx] with
                    {
                        ParentGroupId = groupId,
                        ParentCenterX = px,
                        ParentCenterY = py,
                        ParentCenterZ = pz,
                        ParentRadius = pr,
                        ParentError = parentError,
                    };
                }
                int parentId = all.Count;
                var (cax, cay, caz, ccut) = MergeCones(all, current, i, count);
                all.Add(new HlodClusterNode(
                    parentId, groupId, -1,
                    px, py, pz, pr,
                    px, py, pz, pr,
                    parentError, double.PositiveInfinity,
                    cax, cay, caz, ccut,
                    firstIndex, totalTris));
                next.Add(parentId);
            }
            current = next;
            level++;
        }

        return all.ToArray();
    }

    public static byte[] PackGpuNodes(IReadOnlyList<HlodClusterNode> nodes)
    {
        var bytes = new byte[nodes.Count * GpuNodeStrideBytes];
        var span = bytes.AsSpan();
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            int o = i * GpuNodeStrideBytes;
            WriteFloat(span, o + 0, (float)n.CenterX);
            WriteFloat(span, o + 4, (float)n.CenterY);
            WriteFloat(span, o + 8, (float)n.CenterZ);
            WriteFloat(span, o + 12, (float)n.Radius);
            WriteFloat(span, o + 16, (float)n.ParentCenterX);
            WriteFloat(span, o + 20, (float)n.ParentCenterY);
            WriteFloat(span, o + 24, (float)n.ParentCenterZ);
            WriteFloat(span, o + 28, (float)n.ParentRadius);
            WriteFloat(span, o + 32, (float)n.ConeAxisX);
            WriteFloat(span, o + 36, (float)n.ConeAxisY);
            WriteFloat(span, o + 40, (float)n.ConeAxisZ);
            WriteFloat(span, o + 44, (float)n.ConeCutoff);
            WriteFloat(span, o + 48, (float)n.SelfError);
            WriteFloat(span, o + 52, double.IsPositiveInfinity(n.ParentError) ? float.MaxValue : (float)n.ParentError);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(o + 56, 4), (uint)Math.Max(0, n.FirstIndex));
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(o + 60, 4), (uint)Math.Max(0, n.TriangleCount * 3));
        }
        return bytes;
    }

    private static void WriteFloat(Span<byte> span, int offset, float value) =>
        BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset, 4), value);

    private static HlodClusterNode MakeLeafNode(int id, ReadOnlySpan<float> positions, int[] outIndices, int firstIndex, int triCount)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        int indexEnd = firstIndex + triCount * 3;
        for (int i = firstIndex; i < indexEnd; i++)
        {
            int v = outIndices[i];
            double x = positions[v * 3], y = positions[v * 3 + 1], z = positions[v * 3 + 2];
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
        }
        double cx = 0.5 * (minX + maxX), cy = 0.5 * (minY + maxY), cz = 0.5 * (minZ + maxZ);
        double maxR2 = 0.0;
        for (int i = firstIndex; i < indexEnd; i++)
        {
            int v = outIndices[i];
            double dx = positions[v * 3] - cx, dy = positions[v * 3 + 1] - cy, dz = positions[v * 3 + 2] - cz;
            double r2 = dx * dx + dy * dy + dz * dz;
            if (r2 > maxR2) maxR2 = r2;
        }
        double radius = Math.Sqrt(maxR2);

        double ax = 0.0, ay = 0.0, az = 0.0;
        var triNormals = new double[triCount * 3];
        int validNormals = 0;
        for (int t = 0; t < triCount; t++)
        {
            int a = outIndices[firstIndex + t * 3];
            int b = outIndices[firstIndex + t * 3 + 1];
            int c = outIndices[firstIndex + t * 3 + 2];
            double ux = positions[b * 3] - positions[a * 3];
            double uy = positions[b * 3 + 1] - positions[a * 3 + 1];
            double uz = positions[b * 3 + 2] - positions[a * 3 + 2];
            double vx = positions[c * 3] - positions[a * 3];
            double vy = positions[c * 3 + 1] - positions[a * 3 + 1];
            double vz = positions[c * 3 + 2] - positions[a * 3 + 2];
            double nx = uy * vz - uz * vy;
            double ny = uz * vx - ux * vz;
            double nz = ux * vy - uy * vx;
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len <= 1e-12) continue;
            nx /= len; ny /= len; nz /= len;
            triNormals[validNormals * 3] = nx;
            triNormals[validNormals * 3 + 1] = ny;
            triNormals[validNormals * 3 + 2] = nz;
            validNormals++;
            ax += nx; ay += ny; az += nz;
        }

        double axisLen = Math.Sqrt(ax * ax + ay * ay + az * az);
        double cutoff = 1.0;
        if (validNormals > 0 && axisLen > 1e-12)
        {
            ax /= axisLen; ay /= axisLen; az /= axisLen;
            double minDot = 1.0;
            for (int t = 0; t < validNormals; t++)
            {
                double dot = triNormals[t * 3] * ax + triNormals[t * 3 + 1] * ay + triNormals[t * 3 + 2] * az;
                if (dot < minDot) minDot = dot;
            }
            cutoff = minDot <= 0.0 ? 1.0 : Math.Sqrt(Math.Max(0.0, 1.0 - minDot * minDot));
        }
        else
        {
            ax = 0.0; ay = 0.0; az = 0.0;
        }

        return new HlodClusterNode(
            id, id, -1,
            cx, cy, cz, radius,
            cx, cy, cz, radius,
            0.0, double.PositiveInfinity,
            ax, ay, az, cutoff,
            firstIndex, triCount);
    }

    private static (double X, double Y, double Z, double R) UnionSphere(List<HlodClusterNode> all, List<int> indices, int start, int count)
    {
        double cx = 0.0, cy = 0.0, cz = 0.0;
        for (int j = 0; j < count; j++)
        {
            var n = all[indices[start + j]];
            cx += n.CenterX; cy += n.CenterY; cz += n.CenterZ;
        }
        cx /= count; cy /= count; cz /= count;
        double r = 0.0;
        for (int j = 0; j < count; j++)
        {
            var n = all[indices[start + j]];
            double dx = n.CenterX - cx, dy = n.CenterY - cy, dz = n.CenterZ - cz;
            double reach = Math.Sqrt(dx * dx + dy * dy + dz * dz) + n.Radius;
            if (reach > r) r = reach;
        }
        return (cx, cy, cz, r);
    }

    private static (double X, double Y, double Z, double Cutoff) MergeCones(List<HlodClusterNode> all, List<int> indices, int start, int count)
    {
        double ax = 0.0, ay = 0.0, az = 0.0;
        for (int j = 0; j < count; j++)
        {
            var n = all[indices[start + j]];
            if (!double.IsFinite(n.ConeCutoff) || n.ConeCutoff >= 1.0) return (0.0, 0.0, 0.0, 1.0);
            ax += n.ConeAxisX; ay += n.ConeAxisY; az += n.ConeAxisZ;
        }
        double len = Math.Sqrt(ax * ax + ay * ay + az * az);
        if (len <= 1e-12) return (0.0, 0.0, 0.0, 1.0);
        ax /= len; ay /= len; az /= len;
        double maxHalfAngle = 0.0;
        for (int j = 0; j < count; j++)
        {
            var n = all[indices[start + j]];
            double dot = Math.Clamp(ax * n.ConeAxisX + ay * n.ConeAxisY + az * n.ConeAxisZ, -1.0, 1.0);
            double halfAngle = Math.Acos(dot) + Math.Asin(Math.Clamp(n.ConeCutoff, 0.0, 1.0));
            if (halfAngle > maxHalfAngle) maxHalfAngle = halfAngle;
        }
        if (maxHalfAngle >= 0.5 * Math.PI - 1e-6) return (0.0, 0.0, 0.0, 1.0);
        return (ax, ay, az, Math.Sin(maxHalfAngle));
    }

    private static uint Part1By2(uint n)
    {
        n &= 0x000003ffu;
        n = (n ^ (n << 16)) & 0xff0000ffu;
        n = (n ^ (n << 8)) & 0x0300f00fu;
        n = (n ^ (n << 4)) & 0x030c30c3u;
        n = (n ^ (n << 2)) & 0x09249249u;
        return n;
    }

    private static uint Morton3D(uint x, uint y, uint z) => Part1By2(x) | (Part1By2(y) << 1) | (Part1By2(z) << 2);
}
