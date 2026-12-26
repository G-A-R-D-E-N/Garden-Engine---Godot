using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace OpenCommonwealth.Core.Cloth;

public readonly record struct ClothEdgeConstraint(int A, int B, float RestLength, float ComplianceScale);

public readonly record struct ClothBendConstraint(int A, int B, int C, int D, float RestAngle, float ComplianceScale);

public readonly record struct ClothTetherConstraint(int Particle, int Anchor, float MaxDistance);

public sealed class ClothTopology
{
    public ClothVec3[] RestPositions { get; }
    public float[] InverseMasses { get; }
    public float[] PinWeights { get; }
    public int[] RenderToSim { get; }
    public float[] RenderNormalSigns { get; }
    public int[] Triangles { get; }
    public ClothEdgeConstraint[] Edges { get; }
    public int[] EdgeColorOffsets { get; }
    public ClothBendConstraint[] Bends { get; }
    public int[] BendColorOffsets { get; }
    public ClothTetherConstraint[] Tethers { get; }
    public int PinCount { get; }
    public int FreeCount => RestPositions.Length - PinCount;
    public int SimVertexCount => RestPositions.Length;
    public int RenderVertexCount => RenderToSim.Length;
    public ClothVec3 BoundsMin { get; }
    public ClothVec3 BoundsMax { get; }

    public ClothTopology(
        ClothVec3[] restPositions,
        float[] inverseMasses,
        float[] pinWeights,
        int[] renderToSim,
        float[] renderNormalSigns,
        int[] triangles,
        ClothEdgeConstraint[] edges,
        int[] edgeColorOffsets,
        ClothBendConstraint[] bends,
        int[] bendColorOffsets,
        ClothTetherConstraint[] tethers,
        int pinCount,
        ClothVec3 boundsMin,
        ClothVec3 boundsMax)
    {
        RestPositions = restPositions;
        InverseMasses = inverseMasses;
        PinWeights = pinWeights;
        RenderToSim = renderToSim;
        RenderNormalSigns = renderNormalSigns;
        Triangles = triangles;
        Edges = edges;
        EdgeColorOffsets = edgeColorOffsets;
        Bends = bends;
        BendColorOffsets = bendColorOffsets;
        Tethers = tethers;
        PinCount = pinCount;
        BoundsMin = boundsMin;
        BoundsMax = boundsMax;
    }
}

public static class ClothTopologyBuilder
{
    private readonly record struct QuantizedKey(int X, int Y, int Z);

    private readonly record struct TriKey(int A, int B, int C);

    private readonly record struct EdgeKey(int Lo, int Hi);

    private struct EdgeOpposites
    {
        public int First;
        public int Second;
        public int Count;
    }

    public static ClothTopology Build(
        ReadOnlySpan<ClothVec3> renderPositions,
        ReadOnlySpan<int> renderIndices,
        ClothPinMode pinMode,
        float arealDensityKgM2,
        float maxStretchRatio = 1.03f,
        float weldToleranceMeters = 1e-4f,
        ReadOnlySpan<float> customPinWeights = default,
        ClothVec3? upAxis = null,
        ReadOnlySpan<ClothVec3> renderNormals = default)
    {
        if (renderPositions.Length < 3)
            throw new ArgumentException("Cloth mesh requires at least 3 vertices.", nameof(renderPositions));
        if (renderIndices.Length < 3 || (renderIndices.Length % 3) != 0)
            throw new ArgumentException("Cloth mesh triangle index count must be a positive multiple of 3.", nameof(renderIndices));

        var (rest, renderToSim, bMin, bMax) = WeldVertices(renderPositions, weldToleranceMeters);
        int n = rest.Length;
        ClothVec3[] simRestNormals = ArrayPool<ClothVec3>.Shared.Rent(n);
        float[] masses = ArrayPool<float>.Shared.Rent(n);
        Array.Clear(simRestNormals, 0, n);
        Array.Clear(masses, 0, n);
        try
        {
            bool hasNormals = !renderNormals.IsEmpty && renderNormals.Length == renderPositions.Length;
            var triCtx = new TriBuildContext
            {
                RenderToSim = renderToSim, Rest = rest, HasNormals = hasNormals,
                Density = MathF.Max(arealDensityKgM2, 0.01f), SimRestNormals = simRestNormals, Masses = masses,
            };
            var (triList, edgeAdj) = BuildTrianglesAndEdges(renderIndices, renderNormals, in triCtx);

            var renderNormalSigns = ComputeRenderNormalSigns(renderPositions.Length, renderToSim, simRestNormals, renderNormals, hasNormals);
            ClothVec3 up = upAxis is { } axis && axis.LengthSquared > 1e-6f ? axis.Normalized() : ClothVec3.UnitY;
            var pinWeights = ComputePinWeights(rest, triList, pinMode, renderToSim, customPinWeights, up);
            var (invMasses, pinnedIndices) = ComputeInverseMasses(n, pinWeights, masses);
            var (rawEdges, rawBends) = BuildRawConstraints(rest, invMasses, edgeAdj);

            var (coloredEdges, edgeColorOffsets) = ColorEdges(rawEdges, n);
            var (coloredBends, bendColorOffsets) = ColorBends(rawBends, n);
            var tethers = BuildTethers(rest, invMasses, pinnedIndices, maxStretchRatio);

            return new ClothTopology(
                rest, invMasses, pinWeights, renderToSim, renderNormalSigns, triList.ToArray(),
                coloredEdges, edgeColorOffsets, coloredBends, bendColorOffsets, tethers,
                pinnedIndices.Count, bMin, bMax);
        }
        finally
        {
            ArrayPool<ClothVec3>.Shared.Return(simRestNormals);
            ArrayPool<float>.Shared.Return(masses);
        }
    }

    private static (ClothVec3[] Positions, int[] RenderToSim, ClothVec3 BMin, ClothVec3 BMax) WeldVertices(
        ReadOnlySpan<ClothVec3> renderPositions, float weldToleranceMeters)
    {
        float invCell = 1f / MathF.Max(weldToleranceMeters, 1e-6f);
        var weldMap = new Dictionary<QuantizedKey, int>(renderPositions.Length);
        var simPositions = new List<ClothVec3>(renderPositions.Length);
        var renderToSim = new int[renderPositions.Length];
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;

        for (int i = 0; i < renderPositions.Length; i++)
        {
            ClothVec3 p = renderPositions[i];
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Z < minZ) minZ = p.Z;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
            if (p.Z > maxZ) maxZ = p.Z;

            var key = new QuantizedKey(
                (int)MathF.Round(p.X * invCell),
                (int)MathF.Round(p.Y * invCell),
                (int)MathF.Round(p.Z * invCell));

            if (!weldMap.TryGetValue(key, out int simIdx))
            {
                simIdx = simPositions.Count;
                weldMap[key] = simIdx;
                simPositions.Add(p);
            }
            renderToSim[i] = simIdx;
        }
        return (simPositions.ToArray(), renderToSim, new ClothVec3(minX, minY, minZ), new ClothVec3(maxX, maxY, maxZ));
    }

    private readonly struct TriBuildContext
    {
        public int[] RenderToSim { get; init; }
        public ClothVec3[] Rest { get; init; }
        public bool HasNormals { get; init; }
        public float Density { get; init; }
        public ClothVec3[] SimRestNormals { get; init; }
        public float[] Masses { get; init; }
    }

    private static (List<int> TriList, Dictionary<EdgeKey, EdgeOpposites> EdgeAdj) BuildTrianglesAndEdges(
        ReadOnlySpan<int> renderIndices,
        ReadOnlySpan<ClothVec3> renderNormals,
        in TriBuildContext ctx)
    {
        var triList = new List<int>(renderIndices.Length);
        var seenTris = new HashSet<TriKey>(renderIndices.Length / 3);
        var edgeAdj = new Dictionary<EdgeKey, EdgeOpposites>(renderIndices.Length);

        int renderCount = ctx.RenderToSim.Length;
        for (int t = 0; t + 2 < renderIndices.Length; t += 3)
        {
            int ra = renderIndices[t], rb = renderIndices[t + 1], rc = renderIndices[t + 2];
            if ((uint)ra >= (uint)renderCount || (uint)rb >= (uint)renderCount || (uint)rc >= (uint)renderCount)
                continue;
            int ia = ctx.RenderToSim[ra], ib = ctx.RenderToSim[rb], ic = ctx.RenderToSim[rc];
            if (ia == ib || ib == ic || ic == ia)
                continue;

            int s0 = ia, s1 = ib, s2 = ic;
            if (s0 > s1) (s0, s1) = (s1, s0);
            if (s1 > s2) (s1, s2) = (s2, s1);
            if (s0 > s1) (s0, s1) = (s1, s0);
            if (!seenTris.Add(new TriKey(s0, s1, s2)))
                continue;

            ClothVec3 faceCross = ClothVec3.Cross(ctx.Rest[ib] - ctx.Rest[ia], ctx.Rest[ic] - ctx.Rest[ia]);
            float area = 0.5f * faceCross.Length;
            if (area <= 1e-8f)
                continue;

            if (ctx.HasNormals)
            {
                ClothVec3 avgNrm = renderNormals[ra] + renderNormals[rb] + renderNormals[rc];
                if (avgNrm.LengthSquared > 1e-6f && ClothVec3.Dot(faceCross, avgNrm) < 0f)
                {
                    (ib, ic) = (ic, ib);
                    faceCross = -faceCross;
                }
            }

            triList.Add(ia);
            triList.Add(ib);
            triList.Add(ic);
            ctx.SimRestNormals[ia] += faceCross;
            ctx.SimRestNormals[ib] += faceCross;
            ctx.SimRestNormals[ic] += faceCross;

            float vMass = (area * ctx.Density) / 3f;
            ctx.Masses[ia] += vMass;
            ctx.Masses[ib] += vMass;
            ctx.Masses[ic] += vMass;

            AddEdgeOpposite(edgeAdj, ia, ib, ic);
            AddEdgeOpposite(edgeAdj, ib, ic, ia);
            AddEdgeOpposite(edgeAdj, ic, ia, ib);
        }
        return (triList, edgeAdj);
    }

    private static float[] ComputeRenderNormalSigns(
        int count, int[] renderToSim, ClothVec3[] simRestNormals, ReadOnlySpan<ClothVec3> renderNormals, bool hasNormals)
    {
        var signs = new float[count];
        for (int i = 0; i < count; i++)
        {
            float sign = 1f;
            if (hasNormals)
            {
                ClothVec3 simN = simRestNormals[renderToSim[i]];
                if (simN.LengthSquared > 1e-10f && ClothVec3.Dot(renderNormals[i], simN) < 0f)
                    sign = -1f;
            }
            signs[i] = sign;
        }
        return signs;
    }

    private static (float[] InvMasses, List<int> PinnedIndices) ComputeInverseMasses(int n, float[] pinWeights, float[] masses)
    {
        var invMasses = new float[n];
        var pinnedIndices = new List<int>();
        float minFreeMass = ComputeBoundedMinMass(n, pinWeights, masses);
        for (int i = 0; i < n; i++)
        {
            if (pinWeights[i] >= 0.999f || masses[i] <= 1e-8f)
            {
                invMasses[i] = 0f;
                pinnedIndices.Add(i);
            }
            else
            {
                float weightScale = 1f - Math.Clamp(pinWeights[i], 0f, 0.95f);
                invMasses[i] = weightScale / MathF.Max(masses[i], minFreeMass);
            }
        }
        return (invMasses, pinnedIndices);
    }

    private static float ComputeBoundedMinMass(int n, float[] pinWeights, float[] masses)
    {
        var freeMasses = new List<float>(n);
        for (int i = 0; i < n; i++)
        {
            if (pinWeights[i] < 0.999f && masses[i] > 1e-8f && float.IsFinite(masses[i]))
                freeMasses.Add(masses[i]);
        }
        if (freeMasses.Count == 0)
            return 1e-4f;
        freeMasses.Sort();
        float median = freeMasses[freeMasses.Count / 2];
        return MathF.Max(1e-4f, median * 0.1f);
    }

    private static (List<ClothEdgeConstraint> Edges, List<ClothBendConstraint> Bends) BuildRawConstraints(
        ClothVec3[] rest, float[] invMasses, Dictionary<EdgeKey, EdgeOpposites> edgeAdj)
    {
        var rawEdges = new List<ClothEdgeConstraint>(edgeAdj.Count);
        var rawBends = new List<ClothBendConstraint>(edgeAdj.Count);
        foreach (var kv in edgeAdj)
        {
            int a = kv.Key.Lo;
            int b = kv.Key.Hi;
            if (invMasses[a] > 0f || invMasses[b] > 0f)
            {
                float restLen = ClothVec3.Distance(rest[a], rest[b]);
                if (restLen > 1e-5f)
                    rawEdges.Add(new ClothEdgeConstraint(a, b, restLen, 1f));
            }
            EdgeOpposites opps = kv.Value;
            if (opps.Count == 2)
            {
                int c = opps.First;
                int d = opps.Second;
                if (c != d && (invMasses[a] > 0f || invMasses[b] > 0f || invMasses[c] > 0f || invMasses[d] > 0f)
                    && HasStableBendQuads(rest[a], rest[b], rest[c], rest[d]))
                    rawBends.Add(new ClothBendConstraint(a, b, c, d, ComputeDihedralAngle(rest[a], rest[b], rest[c], rest[d]), 1f));
            }
        }
        return (rawEdges, rawBends);
    }

    private static bool HasStableBendQuads(ClothVec3 a, ClothVec3 b, ClothVec3 c, ClothVec3 d)
    {
        ClothVec3 e = b - a;
        if (e.LengthSquared <= 1e-8f)
            return false;
        float l1 = ClothVec3.Cross(e, c - a).Length;
        float l2 = ClothVec3.Cross(d - a, e).Length;
        return l1 > 2e-5f && l2 > 2e-5f;
    }

    public static float ComputeDihedralAngle(ClothVec3 a, ClothVec3 b, ClothVec3 c, ClothVec3 d)
    {
        ClothVec3 e = b - a;
        ClothVec3 n1 = ClothVec3.Cross(e, c - a);
        ClothVec3 n2 = ClothVec3.Cross(d - a, e);
        float l1 = n1.Length;
        float l2 = n2.Length;
        if (l1 <= 1e-7f || l2 <= 1e-7f)
            return 0f;
        float cosVal = Math.Clamp(ClothVec3.Dot(n1 / l1, n2 / l2), -1f, 1f);
        return MathF.Acos(cosVal);
    }

    private static void AddEdgeOpposite(Dictionary<EdgeKey, EdgeOpposites> map, int u, int v, int opp)
    {
        var key = u < v ? new EdgeKey(u, v) : new EdgeKey(v, u);
        ref EdgeOpposites slot = ref CollectionsMarshal.GetValueRefOrAddDefault(map, key, out bool exists);
        if (!exists)
        {
            slot.First = opp;
            slot.Count = 1;
        }
        else if (slot.Count == 1 && slot.First != opp)
        {
            slot.Second = opp;
            slot.Count = 2;
        }
    }

    private static float[] ComputePinWeights(
        ClothVec3[] rest,
        List<int> triList,
        ClothPinMode pinMode,
        int[] renderToSim,
        ReadOnlySpan<float> customPinWeights,
        ClothVec3 up)
    {
        int n = rest.Length;
        var weights = new float[n];

        if (!customPinWeights.IsEmpty && customPinWeights.Length == renderToSim.Length)
        {
            for (int i = 0; i < renderToSim.Length; i++)
            {
                int s = renderToSim[i];
                float w = Math.Clamp(customPinWeights[i], 0f, 1f);
                if (w > weights[s])
                    weights[s] = w;
            }
            return weights;
        }

        if (pinMode == ClothPinMode.None)
            return weights;

        ClothVec3 refAxis = MathF.Abs(up.Z) < 0.9f ? new ClothVec3(0f, 0f, 1f) : new ClothVec3(1f, 0f, 0f);
        ClothVec3 right = ClothVec3.Cross(up, refAxis).Normalized();
        ClothVec3 fwd = ClothVec3.Cross(right, up).Normalized();

        int[] offsets = ArrayPool<int>.Shared.Rent(n + 1);
        int[] neighbors = ArrayPool<int>.Shared.Rent(Math.Max(1, triList.Count * 2));
        bool[] visited = ArrayPool<bool>.Shared.Rent(n);
        Array.Clear(visited, 0, n);
        try
        {
            BuildVertexAdjacencyCsr(n, triList, offsets, neighbors);
            var queue = new Queue<int>();
            var comp = new List<int>(n);
            for (int start = 0; start < n; start++)
            {
                if (visited[start])
                    continue;
                CollectComponentCsr(offsets, neighbors, visited, queue, comp, start);
                PinConnectedComponent(rest, comp, pinMode, right, up, fwd, weights);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(offsets);
            ArrayPool<int>.Shared.Return(neighbors);
            ArrayPool<bool>.Shared.Return(visited);
        }
        return weights;
    }

    private static void BuildVertexAdjacencyCsr(int n, List<int> triList, int[] offsets, int[] neighbors)
    {
        int[] counts = ArrayPool<int>.Shared.Rent(n);
        Array.Clear(counts, 0, n);
        try
        {
            for (int t = 0; t < triList.Count; t += 3)
            {
                counts[triList[t]] += 2;
                counts[triList[t + 1]] += 2;
                counts[triList[t + 2]] += 2;
            }
            int sum = 0;
            for (int i = 0; i < n; i++)
            {
                offsets[i] = sum;
                sum += counts[i];
                counts[i] = offsets[i];
            }
            offsets[n] = sum;
            for (int t = 0; t < triList.Count; t += 3)
            {
                int a = triList[t], b = triList[t + 1], c = triList[t + 2];
                neighbors[counts[a]++] = b;
                neighbors[counts[a]++] = c;
                neighbors[counts[b]++] = a;
                neighbors[counts[b]++] = c;
                neighbors[counts[c]++] = a;
                neighbors[counts[c]++] = b;
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
        }
    }

    private static void CollectComponentCsr(int[] offsets, int[] neighbors, bool[] visited, Queue<int> queue, List<int> comp, int start)
    {
        comp.Clear();
        visited[start] = true;
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            int cur = queue.Dequeue();
            comp.Add(cur);
            int end = offsets[cur + 1];
            for (int k = offsets[cur]; k < end; k++)
            {
                int nxt = neighbors[k];
                if (visited[nxt])
                    continue;
                visited[nxt] = true;
                queue.Enqueue(nxt);
            }
        }
    }

    private static void PinConnectedComponent(
        ClothVec3[] rest,
        List<int> comp,
        ClothPinMode pinMode,
        ClothVec3 right,
        ClothVec3 up,
        ClothVec3 fwd,
        float[] weights)
    {
        if (comp.Count == 0)
            return;

        float minU = float.PositiveInfinity, maxU = float.NegativeInfinity;
        float minV = float.PositiveInfinity, maxV = float.NegativeInfinity;
        float minW = float.PositiveInfinity, maxW = float.NegativeInfinity;
        for (int k = 0; k < comp.Count; k++)
        {
            ClothVec3 p = rest[comp[k]];
            float pu = ClothVec3.Dot(p, right);
            float pv = ClothVec3.Dot(p, up);
            float pw = ClothVec3.Dot(p, fwd);
            if (pu < minU) minU = pu;
            if (pu > maxU) maxU = pu;
            if (pv < minV) minV = pv;
            if (pv > maxV) maxV = pv;
            if (pw < minW) minW = pw;
            if (pw > maxW) maxW = pw;
        }

        float spanU = MathF.Max(maxU - minU, 1e-4f);
        float spanV = MathF.Max(maxV - minV, 1e-4f);
        float spanW = MathF.Max(maxW - minW, 1e-4f);
        bool poleAlongU = spanU >= spanW;
        bool pinMinSide = poleAlongU
            ? MathF.Abs(minU) <= MathF.Abs(maxU)
            : MathF.Abs(minW) <= MathF.Abs(maxW);

        bool anyPin = false;
        for (int k = 0; k < comp.Count; k++)
        {
            int i = comp[k];
            ClothVec3 p = rest[i];
            float u = (ClothVec3.Dot(p, right) - minU) / spanU;
            float v = (ClothVec3.Dot(p, up) - minV) / spanV;
            float w = (ClothVec3.Dot(p, fwd) - minW) / spanW;

            bool pinned = pinMode switch
            {
                ClothPinMode.TopEdge => v >= 0.94f,
                ClothPinMode.PoleEdge => poleAlongU
                    ? (pinMinSide ? u <= 0.06f : u >= 0.94f)
                    : (pinMinSide ? w <= 0.06f : w >= 0.94f),
                ClothPinMode.CornerRidge => v >= 0.92f
                    || ((u <= 0.08f || u >= 0.92f) && (w <= 0.08f || w >= 0.92f)),
                ClothPinMode.TwoCornerHang => v >= 0.92f,
                _ => false,
            };

            if (pinned)
            {
                weights[i] = 1f;
                anyPin = true;
            }
        }

        if (!anyPin)
        {
            int highest = comp[0];
            float bestV = ClothVec3.Dot(rest[highest], up);
            for (int k = 1; k < comp.Count; k++)
            {
                int idx = comp[k];
                float pv = ClothVec3.Dot(rest[idx], up);
                if (pv > bestV)
                {
                    bestV = pv;
                    highest = idx;
                }
            }
            weights[highest] = 1f;
        }
    }

    private static (ClothEdgeConstraint[] Sorted, int[] Offsets) ColorEdges(List<ClothEdgeConstraint> edges, int vertexCount)
    {
        int m = edges.Count;
        if (m == 0)
            return ([], [0]);

        ulong[] usedMask = ArrayPool<ulong>.Shared.Rent(vertexCount);
        int[] assigned = ArrayPool<int>.Shared.Rent(m);
        Array.Clear(usedMask, 0, vertexCount);
        List<HashSet<int>>? overflow = null;
        try
        {
            int colorCount = 0;
            for (int i = 0; i < m; i++)
            {
                ClothEdgeConstraint e = edges[i];
                ulong free = ~(usedMask[e.A] | usedMask[e.B]);
                int color;
                if (free != 0UL)
                {
                    color = BitOperations.TrailingZeroCount(free);
                    ulong bit = 1UL << color;
                    usedMask[e.A] |= bit;
                    usedMask[e.B] |= bit;
                }
                else
                {
                    color = AssignOverflowColor2(ref overflow, vertexCount, e.A, e.B);
                }
                assigned[i] = color;
                if (color + 1 > colorCount)
                    colorCount = color + 1;
            }
            return ScatterByColor(edges, assigned, m, colorCount);
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(usedMask);
            ArrayPool<int>.Shared.Return(assigned);
        }
    }

    private static (ClothBendConstraint[] Sorted, int[] Offsets) ColorBends(List<ClothBendConstraint> bends, int vertexCount)
    {
        int m = bends.Count;
        if (m == 0)
            return ([], [0]);

        ulong[] usedMask = ArrayPool<ulong>.Shared.Rent(vertexCount);
        int[] assigned = ArrayPool<int>.Shared.Rent(m);
        Array.Clear(usedMask, 0, vertexCount);
        List<HashSet<int>>? overflow = null;
        try
        {
            int colorCount = 0;
            for (int i = 0; i < m; i++)
            {
                ClothBendConstraint b = bends[i];
                ulong free = ~(usedMask[b.A] | usedMask[b.B] | usedMask[b.C] | usedMask[b.D]);
                int color;
                if (free != 0UL)
                {
                    color = BitOperations.TrailingZeroCount(free);
                    ulong bit = 1UL << color;
                    usedMask[b.A] |= bit;
                    usedMask[b.B] |= bit;
                    usedMask[b.C] |= bit;
                    usedMask[b.D] |= bit;
                }
                else
                {
                    color = AssignOverflowColor4(ref overflow, vertexCount, b.A, b.B, b.C, b.D);
                }
                assigned[i] = color;
                if (color + 1 > colorCount)
                    colorCount = color + 1;
            }
            return ScatterByColor(bends, assigned, m, colorCount);
        }
        finally
        {
            ArrayPool<ulong>.Shared.Return(usedMask);
            ArrayPool<int>.Shared.Return(assigned);
        }
    }

    private static int AssignOverflowColor2(ref List<HashSet<int>>? overflow, int vertexCount, int a, int b)
    {
        overflow ??= new List<HashSet<int>>();
        for (int c = 0; c < overflow.Count; c++)
        {
            HashSet<int> used = overflow[c];
            if (!used.Contains(a) && !used.Contains(b))
            {
                used.Add(a);
                used.Add(b);
                return 64 + c;
            }
        }
        var next = new HashSet<int>(Math.Min(vertexCount, 64)) { a, b };
        overflow.Add(next);
        return 64 + overflow.Count - 1;
    }

    private static int AssignOverflowColor4(ref List<HashSet<int>>? overflow, int vertexCount, int a, int b, int c, int d)
    {
        overflow ??= new List<HashSet<int>>();
        for (int idx = 0; idx < overflow.Count; idx++)
        {
            HashSet<int> used = overflow[idx];
            if (!used.Contains(a) && !used.Contains(b) && !used.Contains(c) && !used.Contains(d))
            {
                used.Add(a);
                used.Add(b);
                used.Add(c);
                used.Add(d);
                return 64 + idx;
            }
        }
        var next = new HashSet<int>(Math.Min(vertexCount, 64)) { a, b, c, d };
        overflow.Add(next);
        return 64 + overflow.Count - 1;
    }

    private static (T[] Sorted, int[] Offsets) ScatterByColor<T>(List<T> items, int[] assigned, int count, int colorCount)
    {
        var offsets = new int[colorCount + 1];
        for (int i = 0; i < count; i++)
            offsets[assigned[i] + 1]++;
        for (int c = 0; c < colorCount; c++)
            offsets[c + 1] += offsets[c];

        int[] cursor = ArrayPool<int>.Shared.Rent(colorCount);
        try
        {
            Array.Copy(offsets, cursor, colorCount);
            var sorted = new T[count];
            for (int i = 0; i < count; i++)
                sorted[cursor[assigned[i]]++] = items[i];
            return (sorted, offsets);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(cursor);
        }
    }

    private static ClothTetherConstraint[] BuildTethers(
        ClothVec3[] rest,
        float[] invMasses,
        List<int> pinnedIndices,
        float maxStretchRatio)
    {
        if (pinnedIndices.Count == 0)
            return [];

        float stretch = Math.Clamp(maxStretchRatio, 1.005f, 1.15f);
        var list = new List<ClothTetherConstraint>(rest.Length);
        for (int i = 0; i < rest.Length; i++)
        {
            if (invMasses[i] <= 0f)
                continue;

            int bestAnchor = pinnedIndices[0];
            float bestD2 = (rest[i] - rest[bestAnchor]).LengthSquared;
            for (int k = 1; k < pinnedIndices.Count; k++)
            {
                int cand = pinnedIndices[k];
                float d2 = (rest[i] - rest[cand]).LengthSquared;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    bestAnchor = cand;
                }
            }
            float dist = MathF.Sqrt(bestD2);
            if (dist > 1e-5f)
                list.Add(new ClothTetherConstraint(i, bestAnchor, dist * stretch));
        }
        return list.ToArray();
    }
}
