using System;
using System.Collections.Generic;
using System.Linq;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth.Editor.Worldbuilding;

public sealed record NavVertex(int Id, float X, float Y, float Z);

public sealed record NavTriangle(
    int Id,
    int V0,
    int V1,
    int V2,
    uint Flags,
    bool PreferredPath,
    bool Water,
    bool Door);

public sealed record NavPortalLink(
    int TriangleId,
    int EdgeIndex,
    FormKey TargetNavmesh,
    int TargetTriangleId);

public sealed record NavmeshValidationReport(
    bool IsValid,
    IReadOnlyList<int> DegenerateTriangleIds,
    IReadOnlyList<int> OrphanedVertexIds,
    IReadOnlyList<int> InvalidIndexTriangleIds,
    IReadOnlyList<string> Messages);

/// <summary>
/// Pure C# NAVM authoring model supporting vertices, triangles, edge flips,
/// preferred path flags, portal links, and structural validation.
/// </summary>
public sealed class NavmeshStudioModel
{
    private readonly List<NavVertex> _vertices = new();
    private readonly List<NavTriangle> _triangles = new();
    private readonly List<NavPortalLink> _portalLinks = new();
    private int _nextVertexId = 1;
    private int _nextTriangleId = 1;

    public IReadOnlyList<NavVertex> Vertices => _vertices;
    public IReadOnlyList<NavTriangle> Triangles => _triangles;
    public IReadOnlyList<NavPortalLink> PortalLinks => _portalLinks;

    public event Action? Changed;

    public NavVertex AddVertex(float x, float y, float z)
    {
        var vertex = new NavVertex(_nextVertexId++, x, y, z);
        _vertices.Add(vertex);
        Changed?.Invoke();
        return vertex;
    }

    public NavTriangle AddTriangle(
        int v0,
        int v1,
        int v2,
        uint flags = 0,
        bool preferredPath = false,
        bool water = false,
        bool door = false)
    {
        var triangle = new NavTriangle(_nextTriangleId++, v0, v1, v2, flags, preferredPath, water, door);
        _triangles.Add(triangle);
        Changed?.Invoke();
        return triangle;
    }

    public bool RemoveTriangle(int triangleId)
    {
        int idx = _triangles.FindIndex(t => t.Id == triangleId);
        if (idx < 0)
            return false;
        _triangles.RemoveAt(idx);
        _portalLinks.RemoveAll(p => p.TriangleId == triangleId);
        Changed?.Invoke();
        return true;
    }

    public bool TogglePreferredPath(int triangleId)
    {
        int idx = _triangles.FindIndex(t => t.Id == triangleId);
        if (idx < 0)
            return false;
        var tri = _triangles[idx];
        _triangles[idx] = tri with { PreferredPath = !tri.PreferredPath };
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Flips the shared edge between two adjacent triangles by replacing it with the opposite diagonal.
    /// </summary>
    public bool FlipEdge(int triangleIdA, int triangleIdB)
    {
        if (triangleIdA == triangleIdB)
            return false;

        int idxA = _triangles.FindIndex(t => t.Id == triangleIdA);
        int idxB = _triangles.FindIndex(t => t.Id == triangleIdB);
        if (idxA < 0 || idxB < 0)
            return false;

        var triA = _triangles[idxA];
        var triB = _triangles[idxB];
        int[] vertsA = [triA.V0, triA.V1, triA.V2];
        int[] vertsB = [triB.V0, triB.V1, triB.V2];

        var shared = vertsA.Intersect(vertsB).ToList();
        if (shared.Count != 2)
            return false;

        int oppA = vertsA.First(v => !shared.Contains(v));
        int oppB = vertsB.First(v => !shared.Contains(v));

        _triangles[idxA] = triA with { V0 = oppA, V1 = oppB, V2 = shared[0] };
        _triangles[idxB] = triB with { V0 = oppB, V1 = oppA, V2 = shared[1] };
        Changed?.Invoke();
        return true;
    }

    public NavPortalLink AddPortalLink(int triangleId, int edgeIndex, FormKey targetNavmesh, int targetTriangleId)
    {
        if (edgeIndex is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(edgeIndex), edgeIndex, "Edge index must be 0, 1, or 2.");
        var link = new NavPortalLink(triangleId, edgeIndex, targetNavmesh, targetTriangleId);
        _portalLinks.Add(link);
        Changed?.Invoke();
        return link;
    }

    public NavmeshValidationReport Validate(float minAreaEpsilon = 1e-4f)
    {
        var vertexMap = _vertices.ToDictionary(v => v.Id);
        var usedVertices = new HashSet<int>();
        var degenerate = new List<int>();
        var invalidIndex = new List<int>();
        var messages = new List<string>();

        foreach (var tri in _triangles)
        {
            bool hasV0 = vertexMap.TryGetValue(tri.V0, out var p0);
            bool hasV1 = vertexMap.TryGetValue(tri.V1, out var p1);
            bool hasV2 = vertexMap.TryGetValue(tri.V2, out var p2);
            if (!hasV0 || !hasV1 || !hasV2)
            {
                invalidIndex.Add(tri.Id);
                messages.Add($"Triangle {tri.Id} references a missing vertex ID ({tri.V0}, {tri.V1}, {tri.V2}).");
                continue;
            }

            usedVertices.Add(tri.V0);
            usedVertices.Add(tri.V1);
            usedVertices.Add(tri.V2);

            if (tri.V0 == tri.V1 || tri.V1 == tri.V2 || tri.V0 == tri.V2)
            {
                degenerate.Add(tri.Id);
                messages.Add($"Triangle {tri.Id} has duplicate vertex indices.");
                continue;
            }

            float area = ComputeTriangleArea(p0!, p1!, p2!);
            if (area <= minAreaEpsilon)
            {
                degenerate.Add(tri.Id);
                messages.Add($"Triangle {tri.Id} is degenerate (area={area:F6}).");
            }
        }

        var orphaned = _vertices
            .Where(v => !usedVertices.Contains(v.Id))
            .Select(v => v.Id)
            .ToList();
        if (orphaned.Count > 0)
            messages.Add($"Found {orphaned.Count} orphaned vertex(es): {string.Join(", ", orphaned)}.");

        var triangleIds = _triangles.Select(t => t.Id).ToHashSet();
        foreach (var link in _portalLinks)
        {
            if (!triangleIds.Contains(link.TriangleId))
                messages.Add($"Portal link references missing source triangle {link.TriangleId}.");
        }

        bool isValid = degenerate.Count == 0 && orphaned.Count == 0 && invalidIndex.Count == 0 &&
                       _portalLinks.All(p => triangleIds.Contains(p.TriangleId));
        return new NavmeshValidationReport(isValid, degenerate, orphaned, invalidIndex, messages);
    }

    public void Clear()
    {
        _vertices.Clear();
        _triangles.Clear();
        _portalLinks.Clear();
        _nextVertexId = 1;
        _nextTriangleId = 1;
        Changed?.Invoke();
    }

    private static float ComputeTriangleArea(NavVertex a, NavVertex b, NavVertex c)
    {
        float abx = b.X - a.X;
        float aby = b.Y - a.Y;
        float abz = b.Z - a.Z;
        float acx = c.X - a.X;
        float acy = c.Y - a.Y;
        float acz = c.Z - a.Z;
        float cx = aby * acz - abz * acy;
        float cy = abz * acx - abx * acz;
        float cz = abx * acy - aby * acx;
        return 0.5f * MathF.Sqrt(cx * cx + cy * cy + cz * cz);
    }
}
