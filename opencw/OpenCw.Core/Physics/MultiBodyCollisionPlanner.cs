using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Physics;

public readonly record struct MultiBodyDescriptor(
    uint CollisionIndex,
    int BodyIndex,
    bool Dynamic,
    bool Trigger,
    uint Layer,
    bool HasShapes,
    int NodeIndex = -1);

public readonly record struct MultiBodyConstraintRef(
    uint CollisionIndex,
    int ChildBody,
    int ParentBody);

public readonly record struct MultiBodyEntry(
    int SourceIndex,
    uint CollisionIndex,
    int BodyIndex,
    bool Dynamic,
    bool IsAnchor,
    uint Layer,
    bool ZeroCollision,
    int NodeIndex,
    string NodeName,
    string BodyId);

public sealed record MultiBodyPlan(
    bool ShouldSplit,
    IReadOnlyList<MultiBodyEntry> Entries,
    int CarrierEntryIndex,
    IReadOnlySet<(uint CollisionIndex, int BodyIndex)> ReferencedBodyIds);

// Invariant: original (CollisionIndex, BodyIndex) identities are never renumbered so packed PropConstraintSpec entries match emitted havok_body_ids directly.
public static class MultiBodyCollisionPlanner
{
    public const string AnchorMeta = "havok_anchor";
    public const string InertiaMeta = "havok_inertia";
    public const string OwnerNodeIndexMeta = "havok_owner_node_index";
    public const string BodyNodePrefix = "Collision_Body_";
    public const string AnchorNodePrefix = "Collision_Anchor_";

    public static string FormatBodyId(uint collisionIndex, int bodyIndex) =>
        $"{collisionIndex}:{bodyIndex}";

    public static string FormatNodeName(uint collisionIndex, int bodyIndex, bool isAnchor) =>
        isAnchor
            ? $"{AnchorNodePrefix}{collisionIndex}_{bodyIndex}"
            : $"{BodyNodePrefix}{collisionIndex}_{bodyIndex}";

    public static HashSet<(uint CollisionIndex, int BodyIndex)> CollectReferencedBodyIds(
        IReadOnlyList<MultiBodyConstraintRef>? constraints)
    {
        var referenced = new HashSet<(uint, int)>();
        if (constraints is not { Count: > 0 }) return referenced;
        for (int i = 0; i < constraints.Count; i++)
        {
            var c = constraints[i];
            if (c.ChildBody >= 0) referenced.Add((c.CollisionIndex, c.ChildBody));
            if (c.ParentBody >= 0) referenced.Add((c.CollisionIndex, c.ParentBody));
        }
        return referenced;
    }

    public static bool IsConstrainedAnchorBody(
        uint collisionIndex,
        int bodyIndex,
        uint layer,
        IReadOnlySet<(uint CollisionIndex, int BodyIndex)> referenced,
        Func<uint, bool> collidesWithNothing,
        Func<uint, bool> pickOnly) =>
        bodyIndex >= 0
        && (collidesWithNothing(layer) || pickOnly(layer))
        && referenced.Contains((collisionIndex, bodyIndex));

    public static MultiBodyPlan Plan(
        IReadOnlyList<MultiBodyDescriptor>? bodies,
        IReadOnlyList<MultiBodyConstraintRef>? constraints,
        Func<uint, bool> collidesWithNothing,
        Func<uint, bool> pickOnly)
    {
        ArgumentNullException.ThrowIfNull(collidesWithNothing);
        ArgumentNullException.ThrowIfNull(pickOnly);

        var referenced = CollectReferencedBodyIds(constraints);
        if (bodies is not { Count: > 0 } || constraints is not { Count: > 0 })
            return new MultiBodyPlan(false, Array.Empty<MultiBodyEntry>(), -1, referenced);

        var seen = new HashSet<(uint, int)>();
        var entries = new List<MultiBodyEntry>(bodies.Count);
        int carrierIdx = -1;

        for (int i = 0; i < bodies.Count; i++)
        {
            var b = bodies[i];
            if (b.Trigger || b.BodyIndex < 0) continue;

            bool nonColliding = collidesWithNothing(b.Layer) || pickOnly(b.Layer);
            bool isAnchor = nonColliding && referenced.Contains((b.CollisionIndex, b.BodyIndex));
            if (nonColliding && !isAnchor) continue;
            if (!b.HasShapes && !isAnchor) continue;

            var key = (b.CollisionIndex, b.BodyIndex);
            if (!seen.Add(key)) continue;

            bool dynamic = !isAnchor && b.Dynamic;
            if (dynamic && carrierIdx < 0) carrierIdx = entries.Count;

            entries.Add(new MultiBodyEntry(
                SourceIndex: i,
                CollisionIndex: b.CollisionIndex,
                BodyIndex: b.BodyIndex,
                Dynamic: dynamic,
                IsAnchor: isAnchor,
                Layer: b.Layer,
                ZeroCollision: isAnchor,
                NodeIndex: b.NodeIndex,
                NodeName: FormatNodeName(b.CollisionIndex, b.BodyIndex, isAnchor),
                BodyId: FormatBodyId(b.CollisionIndex, b.BodyIndex)));
        }

        if (entries.Count < 2)
            return new MultiBodyPlan(false, Array.Empty<MultiBodyEntry>(), -1, referenced);

        bool hasBodyToBody = false;
        for (int i = 0; i < constraints.Count; i++)
        {
            var c = constraints[i];
            if (c.ChildBody >= 0 && c.ParentBody >= 0 && c.ChildBody != c.ParentBody
                && seen.Contains((c.CollisionIndex, c.ChildBody))
                && seen.Contains((c.CollisionIndex, c.ParentBody)))
            {
                hasBodyToBody = true;
                break;
            }
        }
        if (!hasBodyToBody)
            return new MultiBodyPlan(false, Array.Empty<MultiBodyEntry>(), -1, referenced);

        if (carrierIdx < 0) carrierIdx = 0;
        return new MultiBodyPlan(true, entries, carrierIdx, referenced);
    }

    public static bool IsIdentityComposedRotation(
        float[]? nodeRotation,
        float[]? bodyBasis,
        float quatX,
        float quatY,
        float quatZ,
        float quatW,
        float tolerance = 1e-3f)
    {
        float normSq = quatX * quatX + quatY * quatY + quatZ * quatZ + quatW * quatW;
        if (!float.IsFinite(normSq) || normSq < 1e-12f) return false;
        float invNorm = 1f / MathF.Sqrt(normSq);
        float x = quatX * invNorm, y = quatY * invNorm, z = quatZ * invNorm, w = quatW * invNorm;

        float[] rInertia =
        [
            1f - 2f * (y * y + z * z), 2f * (x * y - z * w),       2f * (x * z + y * w),
            2f * (x * y + z * w),      1f - 2f * (x * x + z * z),  2f * (y * z - x * w),
            2f * (x * z - y * w),      2f * (y * z + x * w),       1f - 2f * (x * x + y * y),
        ];
        var rNode = nodeRotation is { Length: 9 } ? nodeRotation : PropConstraintParser.IdentityBasis;
        var rBody = bodyBasis is { Length: 9 } ? bodyBasis : PropConstraintParser.IdentityBasis;
        var rComposed = MulMat3(MulMat3(rNode, rBody), rInertia);

        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 3; col++)
            {
                float val = rComposed[row * 3 + col];
                float expected = row == col ? 1f : 0f;
                if (!float.IsFinite(val) || MathF.Abs(val - expected) > tolerance)
                    return false;
            }
        }
        return true;
    }

    private static float[] MulMat3(float[] a, float[] b)
    {
        var r = new float[9];
        for (int i = 0; i < 3; i++)
        {
            int row = i * 3;
            for (int j = 0; j < 3; j++)
                r[row + j] = a[row] * b[j] + a[row + 1] * b[3 + j] + a[row + 2] * b[6 + j];
        }
        return r;
    }

    public static IReadOnlyList<T> FilterSurviving<T>(
        IReadOnlyList<T>? items,
        Func<T, MultiBodyConstraintRef> selector,
        IReadOnlySet<(uint CollisionIndex, int BodyIndex)> survivingBodyIds)
    {
        ArgumentNullException.ThrowIfNull(selector);
        if (items is not { Count: > 0 } || survivingBodyIds is not { Count: > 0 })
            return Array.Empty<T>();

        var result = new List<T>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var c = selector(item);
            if (c.ChildBody < 0 || !survivingBodyIds.Contains((c.CollisionIndex, c.ChildBody)))
                continue;
            if (c.ParentBody >= 0 && !survivingBodyIds.Contains((c.CollisionIndex, c.ParentBody)))
                continue;
            if (c.ParentBody == c.ChildBody)
                continue;
            result.Add(item);
        }
        return result;
    }

    public static IReadOnlyList<PropConstraintSpec> FilterSurvivingConstraints(
        IReadOnlyList<PropConstraintSpec>? constraints,
        IReadOnlySet<(uint CollisionIndex, int BodyIndex)> survivingBodyIds) =>
        FilterSurviving(constraints, static c => new MultiBodyConstraintRef(c.CollisionIndex, c.ChildBody, c.ParentBody), survivingBodyIds);
}
