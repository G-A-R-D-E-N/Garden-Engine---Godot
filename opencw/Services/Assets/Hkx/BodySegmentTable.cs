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

    /* Constraint: on a cut the game shows the cut segment's cap slots 100 then 101 (FUN_140CB71C0, RVA 0xCB71C0); null when nothing would show. */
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
