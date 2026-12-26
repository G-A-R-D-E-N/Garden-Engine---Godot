using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Hkx;

public sealed record BodySubSegment(int FirstTriangle, int TriangleCount, uint? Slot);

public sealed record BodySegment(int FirstTriangle, int TriangleCount, IReadOnlyList<BodySubSegment> Subs);

/* Invariant: triangles are numbered as in the NIF shape's triangle list (PlainNifPart.Indices / 3), not as in any Godot surface split from it. */
public sealed class BodySegmentTable
{
    public const string MetaKey = "body_segments";
    public const string SurfaceCountMetaKey = "body_segments_surface_count";

    public static string SurfaceMetaKey(int surfaceIndex) => $"body_segments_s{surfaceIndex}";

    private const int HeaderInts = 2;
    private const int SegmentInts = 3;
    private const int NoSlot = -1;

    private BodySegmentTable(int triangleCount, IReadOnlyList<BodySegment> segments)
    {
        TriangleCount = triangleCount;
        Segments = segments;
    }

    public int TriangleCount { get; }

    public IReadOnlyList<BodySegment> Segments { get; }

    /* Constraint: NifFile.ReadSegments re-parses the NIF per call, so only skinned parts are asked and a failure drops that part's table, never the mesh. */
    public static Dictionary<int, BodySegmentTable> Read(byte[] nifBytes, IEnumerable<PlainNifPart> parts, string label, Action<string> warn)
    {
        var tables = new Dictionary<int, BodySegmentTable>();
        var skinned = parts.Where(part => part.Skin is not null && part.Block >= 0 && part.Indices.Length >= 3).ToArray();
        if (skinned.Length == 0) return tables;
        NifFile file;
        try { file = NifFile.FromBytes(nifBytes); }
        catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException or ArgumentException or OverflowException)
        {
            warn($"Radicle could not read the shapes of {label}: {e.Message}");
            return tables;
        }
        foreach (var part in skinned)
        {
            var shape = file.Shapes.FirstOrDefault(candidate => candidate.Block == part.Block);
            if (shape is null || shape.Triangles.Length != part.Indices.Length)
            {
                warn($"shape '{part.Name}' in {label} does not match Radicle's shape list; segments skipped.");
                continue;
            }
            try
            {
                if (file.ReadSegments(part.Block) is { } set && Build(set, part.Indices.Length / 3) is { } table)
                    tables[part.Block] = table;
            }
            catch (Exception e) when (e is RadicleException or RadicleAbiMismatchException or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or BadImageFormatException or OverflowException)
            {
                warn($"segments of shape '{part.Name}' in {label} unread: {e.Message}");
            }
        }
        return tables;
    }

    /* Requires: triangleCount is the shape's triangle count; returns null for no segments or a span outside the shape. */
    public static BodySegmentTable? Build(NifSegmentSet set, int triangleCount)
    {
        var slots = set.UserData.Length == set.Segments.Length + set.Segments.Sum(segment => segment.SubSegments.Length) ? set.UserData : null;
        var segments = new List<BodySegment>(set.Segments.Length);
        var record = 0;
        foreach (var segment in set.Segments)
        {
            if (!Span(segment.StartIndex, segment.Primitives, triangleCount, out var first)) return null;
            record++;
            var subs = new List<BodySubSegment>(segment.SubSegments.Length);
            foreach (var sub in segment.SubSegments)
            {
                if (!Span(sub.StartIndex, sub.Primitives, triangleCount, out var subFirst)) return null;
                subs.Add(new BodySubSegment(subFirst, (int)sub.Primitives, slots?[record].UserIndex));
                record++;
            }
            segments.Add(new BodySegment(first, (int)segment.Primitives, subs));
        }
        return segments.Count == 0 ? null : new BodySegmentTable(triangleCount, segments);
    }

    /* Constraint: start is an index-buffer offset and primitives counts triangles (Radicle object_tile.hpp), so a start off a multiple of 3 is corrupt. */
    private static bool Span(uint start, uint primitives, int triangleCount, out int firstTriangle)
    {
        firstTriangle = 0;
        if (triangleCount < 0 || start % 3 != 0 || (ulong)(start / 3) + primitives > (ulong)triangleCount) return false;
        firstTriangle = (int)(start / 3);
        return true;
    }

    /* Constraint: flat is the ToFlat layout; false for a missing segment or a malformed array. A segment's span includes its sub-segments. */
    public static bool TrySegmentSpan(int[] flat, int segment, out int firstTriangle, out int triangleCount)
    {
        firstTriangle = triangleCount = 0;
        if (flat.Length < HeaderInts || segment < 0 || segment >= flat[1]) return false;
        var at = HeaderInts;
        for (var i = 0; i < segment && at >= 0 && at + SegmentInts <= flat.Length; i++)
            at += SegmentInts + flat[at + 2] * SegmentInts;
        if (at < 0 || at + SegmentInts > flat.Length) return false;
        firstTriangle = flat[at];
        triangleCount = flat[at + 1];
        return firstTriangle >= 0 && triangleCount >= 0 && (long)firstTriangle + triangleCount <= flat[0];
    }

    /* Constraint: keeps the index count so triangle numbers stay valid for later cuts; a hidden triangle repeats its first index. */
    public static int[] HideTriangles(int[] indices, int firstTriangle, int triangleCount)
    {
        var hidden = (int[])indices.Clone();
        for (var at = firstTriangle * 3; at < (firstTriangle + triangleCount) * 3; at += 3)
            hidden[at + 1] = hidden[at + 2] = hidden[at];
        return hidden;
    }

    /* Constraint: returns only the triangles belonging to the requested segment, or null if missing or empty. */
    public static int[]? ExtractSegmentIndices(int[] flat, int[] indices, int segment)
    {
        if (flat.Length < HeaderInts || indices.Length != flat[0] * 3) return null;
        if (!TrySegmentSpan(flat, segment, out var first, out var count) || count <= 0) return null;
        var extracted = new int[count * 3];
        Array.Copy(indices, first * 3, extracted, 0, count * 3);
        return extracted;
    }

    /* Reorders a split or remapped piece's triangles stably by segment and sub-segment so every segment index stays contiguous and valid. */
    public static (BodySegmentTable Table, int[] OrderedTris, int[]? OrderedRemappedTris)? RemapPiece(
        BodySegmentTable source,
        int[] sourceTris,
        int[] pieceTris,
        int[]? remappedTris = null)
    {
        if (source is null || sourceTris is null || pieceTris is null) return null;
        if (sourceTris.Length % 3 != 0 || pieceTris.Length % 3 != 0) return null;
        int sourceTriCount = sourceTris.Length / 3;
        if (sourceTriCount != source.TriangleCount || pieceTris.Length == 0) return null;
        if (remappedTris is not null && remappedTris.Length != pieceTris.Length) return null;

        var triSeg = new int[sourceTriCount];
        var triSub = new int[sourceTriCount];
        Array.Fill(triSeg, -1);
        Array.Fill(triSub, -1);
        for (int s = 0; s < source.Segments.Count; s++)
        {
            var seg = source.Segments[s];
            int segEnd = Math.Min(sourceTriCount, seg.FirstTriangle + seg.TriangleCount);
            for (int t = Math.Max(0, seg.FirstTriangle); t < segEnd; t++)
                triSeg[t] = s;
            for (int u = 0; u < seg.Subs.Count; u++)
            {
                var sub = seg.Subs[u];
                int subEnd = Math.Min(sourceTriCount, sub.FirstTriangle + sub.TriangleCount);
                for (int t = Math.Max(0, sub.FirstTriangle); t < subEnd; t++)
                {
                    triSeg[t] = s;
                    triSub[t] = u;
                }
            }
        }

        int pieceTriCount = pieceTris.Length / 3;
        var matched = new (int Seg, int Sub, int PieceIndex)[pieceTriCount];
        var cursor = 0;
        Dictionary<(int, int, int), Queue<int>>? lookup = null;
        var used = new bool[sourceTriCount];
        for (int p = 0; p < pieceTriCount; p++)
        {
            int a = pieceTris[p * 3], b = pieceTris[p * 3 + 1], c = pieceTris[p * 3 + 2];
            int found = -1;
            while (cursor < sourceTriCount)
            {
                int o = cursor++;
                if (sourceTris[o * 3] == a && sourceTris[o * 3 + 1] == b && sourceTris[o * 3 + 2] == c)
                {
                    found = o;
                    used[o] = true;
                    break;
                }
            }
            if (found < 0)
            {
                if (lookup is null)
                {
                    lookup = new Dictionary<(int, int, int), Queue<int>>(sourceTriCount);
                    for (int o = 0; o < sourceTriCount; o++)
                    {
                        if (used[o]) continue;
                        var key = (sourceTris[o * 3], sourceTris[o * 3 + 1], sourceTris[o * 3 + 2]);
                        if (!lookup.TryGetValue(key, out var queue))
                            lookup[key] = queue = new Queue<int>();
                        queue.Enqueue(o);
                    }
                }
                if (lookup.TryGetValue((a, b, c), out var q) && q.Count > 0)
                {
                    found = q.Dequeue();
                    used[found] = true;
                }
            }
            if (found < 0) return null;
            matched[p] = (triSeg[found], triSub[found], p);
        }

        Array.Sort(matched, static (x, y) =>
        {
            int sx = x.Seg >= 0 ? x.Seg : int.MaxValue;
            int sy = y.Seg >= 0 ? y.Seg : int.MaxValue;
            int cmp = sx.CompareTo(sy);
            if (cmp != 0) return cmp;
            int ux = x.Sub >= 0 ? x.Sub : int.MaxValue;
            int uy = y.Sub >= 0 ? y.Sub : int.MaxValue;
            cmp = ux.CompareTo(uy);
            return cmp != 0 ? cmp : x.PieceIndex.CompareTo(y.PieceIndex);
        });

        var orderedTris = new int[pieceTris.Length];
        var orderedRemapped = remappedTris is not null ? new int[remappedTris.Length] : null;
        for (int i = 0; i < pieceTriCount; i++)
        {
            int src = matched[i].PieceIndex * 3;
            int dst = i * 3;
            orderedTris[dst] = pieceTris[src];
            orderedTris[dst + 1] = pieceTris[src + 1];
            orderedTris[dst + 2] = pieceTris[src + 2];
            if (orderedRemapped is not null && remappedTris is not null)
            {
                orderedRemapped[dst] = remappedTris[src];
                orderedRemapped[dst + 1] = remappedTris[src + 1];
                orderedRemapped[dst + 2] = remappedTris[src + 2];
            }
        }

        var remappedSegments = new List<BodySegment>(source.Segments.Count);
        int run = 0;
        for (int s = 0; s < source.Segments.Count; s++)
        {
            while (run < pieceTriCount && matched[run].Seg >= 0 && matched[run].Seg < s) run++;
            int segStart = run;
            var subs = new List<BodySubSegment>();
            while (run < pieceTriCount && matched[run].Seg == s)
            {
                int subIdx = matched[run].Sub;
                int subStart = run;
                while (run < pieceTriCount && matched[run].Seg == s && matched[run].Sub == subIdx)
                    run++;
                if (subIdx >= 0 && subIdx < source.Segments[s].Subs.Count)
                    subs.Add(new BodySubSegment(subStart, run - subStart, source.Segments[s].Subs[subIdx].Slot));
            }
            int segCount = run - segStart;
            remappedSegments.Add(new BodySegment(segCount > 0 ? segStart : 0, segCount, subs));
        }

        return (new BodySegmentTable(pieceTriCount, remappedSegments), orderedTris, orderedRemapped);
    }

    /* Constraint: on a cut the game shows the cut segment's cap slots 100 then 101; null when nothing would show. */
    public static int[]? CapIndices(int[] flat, int[] indices, IReadOnlyCollection<int> cutSegments)
    {
        if (flat.Length < HeaderInts || indices.Length != flat[0] * 3) return null;
        var shown = HideTriangles(indices, 0, flat[0]);
        var any = false;
        var at = HeaderInts;
        for (var segment = 0; segment < flat[1] && at + SegmentInts <= flat.Length; segment++)
        {
            var subs = flat[at + 2];
            at += SegmentInts;
            for (var i = 0; i < subs && at + SegmentInts <= flat.Length; i++, at += SegmentInts)
            {
                if (!cutSegments.Contains(segment) || flat[at + 2] - (int)NifDismemberCap.FirstSlot is not (0 or 1)) continue;
                Array.Copy(indices, flat[at] * 3, shown, flat[at] * 3, flat[at + 1] * 3);
                any = true;
            }
        }
        return any ? shown : null;
    }

    public int[] ToFlat()
    {
        var flat = new List<int>(HeaderInts + Segments.Count * SegmentInts) { TriangleCount, Segments.Count };
        foreach (var segment in Segments)
        {
            flat.Add(segment.FirstTriangle);
            flat.Add(segment.TriangleCount);
            flat.Add(segment.Subs.Count);
            foreach (var sub in segment.Subs)
            {
                flat.Add(sub.FirstTriangle);
                flat.Add(sub.TriangleCount);
                flat.Add(sub.Slot is { } slot && slot <= int.MaxValue ? (int)slot : NoSlot);
            }
        }
        return flat.ToArray();
    }
}
