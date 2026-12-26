using System;
using System.Collections.Generic;
using System.Text.Json;

namespace OpenCommonwealth;

public enum RagdollJointKind
{
    Cone,
    Hinge,
    Pin,
}

public enum HkxRagdollConstraintKind
{
    Unknown,
    Fixed,
    Hinge,
    LimitedHinge,
    BallAndSocket,
    Ragdoll,
}

public sealed record RagdollJointSpec(
    RagdollJointKind Kind,
    float SwingSpanDegrees = HkxRagdollConstraintsParser.DefaultSwingSpanDegrees,
    float TwistSpanDegrees = HkxRagdollConstraintsParser.DefaultTwistSpanDegrees,
    float HingeLowerDegrees = -90f,
    float HingeUpperDegrees = 90f,
    float[]? FrameA = null,
    float[]? FrameB = null,
    float[]? PivotA = null,
    float[]? PivotB = null,
    int? ConeAngleMode = null,
    int? PlaneAngleMode = null);

public sealed record HkxRagdollConstraintInput(
    HkxRagdollConstraintKind Kind,
    int ChildBodyId,
    string? ChildBoneName = null,
    float MinAngleRadians = 0f,
    float MaxAngleRadians = 0f,
    float? ConeMaxAngleRadians = null,
    float? PlaneMinAngleRadians = null,
    float? PlaneMaxAngleRadians = null,
    float? TwistMinAngleRadians = null,
    float? TwistMaxAngleRadians = null,
    int ParentBodyId = -1,
    float? Friction = null,
    float[]? FrameA = null,
    float[]? FrameB = null,
    float[]? PivotA = null,
    float[]? PivotB = null,
    int? ConeAngleMode = null,
    int? PlaneAngleMode = null);

public static class HkxRagdollConstraintsParser
{
    public const float DefaultSwingSpanDegrees = 45f;
    public const float DefaultTwistSpanDegrees = 30f;
    private const float RadToDeg = 180f / MathF.PI;

    public static IReadOnlyList<string> CompanionHkxPaths(string skeletonNifEntry)
    {
        if (string.IsNullOrWhiteSpace(skeletonNifEntry)) return Array.Empty<string>();
        string normalized = skeletonNifEntry.Replace('\\', '/').Trim();
        int slash = normalized.LastIndexOf('/');
        string dir = slash >= 0 ? normalized[..(slash + 1)] : string.Empty;
        string file = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        int dot = file.LastIndexOf('.');
        string stem = dot > 0 ? file[..dot] : file;

        var paths = new List<string>(3)
        {
            $"{dir}ragdoll.hkx",
            $"{dir}skeleton.hkx",
        };
        if (!string.IsNullOrWhiteSpace(stem)
            && !string.Equals(stem, "ragdoll", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(stem, "skeleton", StringComparison.OrdinalIgnoreCase))
        {
            paths.Add($"{dir}{stem}.hkx");
        }
        return paths;
    }

    public static IReadOnlyList<HkxRagdollConstraintInput> ParseJson(
        string json,
        IReadOnlyList<string>? boneNames = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<HkxRagdollConstraintInput>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return Array.Empty<HkxRagdollConstraintInput>();

        var bodyBoneIndex = new Dictionary<int, int>();
        var bodyNames = new Dictionary<int, string>();
        if (root.TryGetProperty("bodies", out var bodiesEl) && bodiesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var bodyEl in bodiesEl.EnumerateArray())
            {
                if (bodyEl.ValueKind != JsonValueKind.Object) continue;
                if (!TryReadInt(bodyEl, "id", out int bodyId)) continue;
                if (TryReadInt(bodyEl, "bone_index", out int boneIndex) && boneIndex >= 0)
                    bodyBoneIndex[bodyId] = boneIndex;
                if (TryReadString(bodyEl, "name", out var name) && !string.IsNullOrWhiteSpace(name))
                    bodyNames[bodyId] = name;
            }
        }

        if (root.TryGetProperty("bone_bindings", out var bindingsEl) && bindingsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var bindingEl in bindingsEl.EnumerateArray())
            {
                if (bindingEl.ValueKind != JsonValueKind.Object) continue;
                if (!TryReadInt(bindingEl, "body_id", out int bodyId)) continue;
                if (TryReadInt(bindingEl, "bone_index", out int boneIndex) && boneIndex >= 0 && !bodyBoneIndex.ContainsKey(bodyId))
                    bodyBoneIndex[bodyId] = boneIndex;
            }
        }

        var result = new List<HkxRagdollConstraintInput>();
        if (!root.TryGetProperty("constraints", out var constraintsEl) || constraintsEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var el in constraintsEl.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            if (!TryReadInt(el, "body_b", out int childBodyId) || childBodyId < 0) continue;
            int parentBodyId = TryReadInt(el, "body_a", out int bodyA) ? bodyA : -1;
            var created = CreateConstraint(
                kindText: TryReadString(el, "kind", out var kindText) ? kindText : null,
                parentBodyId: parentBodyId,
                childBodyId: childBodyId,
                bodyBoneIndex: bodyBoneIndex,
                bodyNames: bodyNames,
                boneNames: boneNames,
                minAngleRadians: ReadOptionalFloat(el, "min_angle"),
                maxAngleRadians: ReadOptionalFloat(el, "max_angle"),
                coneMaxAngleRadians: ReadOptionalFloat(el, "cone_max_angle"),
                planeMinAngleRadians: ReadOptionalFloat(el, "plane_min_angle"),
                planeMaxAngleRadians: ReadOptionalFloat(el, "plane_max_angle"),
                twistMinAngleRadians: ReadOptionalFloat(el, "twist_min_angle"),
                twistMaxAngleRadians: ReadOptionalFloat(el, "twist_max_angle"),
                friction: ReadOptionalFloat(el, "friction"),
                frameA: ReadOptionalFloatArray(el, "frame_a"),
                frameB: ReadOptionalFloatArray(el, "frame_b"),
                pivotA: ReadOptionalFloatArray(el, "pivot_a"),
                pivotB: ReadOptionalFloatArray(el, "pivot_b"));
            if (created is not null)
                result.Add(created);
        }

        return result;
    }

    public static HkxRagdollConstraintInput? CreateConstraint(
        string? kindText,
        int parentBodyId,
        int childBodyId,
        IReadOnlyDictionary<int, int> bodyBoneIndex,
        IReadOnlyDictionary<int, string> bodyNames,
        IReadOnlyList<string>? boneNames = null,
        float? minAngleRadians = null,
        float? maxAngleRadians = null,
        float? coneMaxAngleRadians = null,
        float? planeMinAngleRadians = null,
        float? planeMaxAngleRadians = null,
        float? twistMinAngleRadians = null,
        float? twistMaxAngleRadians = null,
        float? friction = null,
        float[]? frameA = null,
        float[]? frameB = null,
        float[]? pivotA = null,
        float[]? pivotB = null,
        int? coneAngleMode = null,
        int? planeAngleMode = null)
    {
        var kind = ParseConstraintKind(kindText);
        if (kind == HkxRagdollConstraintKind.Unknown || childBodyId < 0) return null;

        string? childBoneName = null;
        if (bodyBoneIndex.TryGetValue(childBodyId, out int mappedBone) && boneNames is not null && mappedBone >= 0 && mappedBone < boneNames.Count)
            childBoneName = boneNames[mappedBone];
        if (string.IsNullOrWhiteSpace(childBoneName) && bodyNames.TryGetValue(childBodyId, out var fallbackName))
            childBoneName = fallbackName;

        return new HkxRagdollConstraintInput(
            Kind: kind,
            ChildBodyId: childBodyId,
            ChildBoneName: childBoneName,
            MinAngleRadians: FiniteOrDefault(minAngleRadians),
            MaxAngleRadians: FiniteOrDefault(maxAngleRadians),
            ConeMaxAngleRadians: FiniteOrNull(coneMaxAngleRadians),
            PlaneMinAngleRadians: FiniteOrNull(planeMinAngleRadians),
            PlaneMaxAngleRadians: FiniteOrNull(planeMaxAngleRadians),
            TwistMinAngleRadians: FiniteOrNull(twistMinAngleRadians),
            TwistMaxAngleRadians: FiniteOrNull(twistMaxAngleRadians),
            ParentBodyId: parentBodyId,
            Friction: FiniteOrNull(friction),
            FrameA: frameA,
            FrameB: frameB,
            PivotA: pivotA,
            PivotB: pivotB,
            ConeAngleMode: coneAngleMode,
            PlaneAngleMode: planeAngleMode);
    }

    public static float? FiniteOrNull(float? value) =>
        value is { } v && float.IsFinite(v) ? v : null;

    public static float FiniteOrDefault(float? value, float fallback = 0f) =>
        FiniteOrNull(value) ?? fallback;

    public static float[]? ToFiniteVector(IReadOnlyList<float?>? values, int expectedLength)
    {
        if (values is null || values.Count != expectedLength) return null;
        var result = new float[expectedLength];
        for (int i = 0; i < expectedLength; i++)
        {
            if (values[i] is not { } v || !float.IsFinite(v)) return null;
            result[i] = v;
        }
        return result;
    }

    public static float[]? ToFiniteMatrix3x3(IReadOnlyList<IReadOnlyList<float?>?>? rows)
    {
        if (rows is null || rows.Count != 3) return null;
        var result = new float[9];
        int idx = 0;
        for (int r = 0; r < 3; r++)
        {
            var row = rows[r];
            if (row is null || row.Count != 3) return null;
            for (int c = 0; c < 3; c++)
            {
                if (row[c] is not { } v || !float.IsFinite(v)) return null;
                result[idx++] = v;
            }
        }
        return result;
    }

    public static float[]? ValidateVector3(float[]? vector)
    {
        if (vector is null || vector.Length != 3) return null;
        if (!float.IsFinite(vector[0]) || !float.IsFinite(vector[1]) || !float.IsFinite(vector[2]))
            return null;
        return [vector[0], vector[1], vector[2]];
    }

    public static bool ValidateOrthonormalMatrix3x3(float[]? m, float tolerance = 1e-3f)
    {
        if (m is null || m.Length != 9) return false;
        for (int i = 0; i < 9; i++)
        {
            if (!float.IsFinite(m[i])) return false;
        }
        float r0x = m[0], r0y = m[1], r0z = m[2];
        float r1x = m[3], r1y = m[4], r1z = m[5];
        float r2x = m[6], r2y = m[7], r2z = m[8];

        float len0Sq = r0x * r0x + r0y * r0y + r0z * r0z;
        float len1Sq = r1x * r1x + r1y * r1y + r1z * r1z;
        float len2Sq = r2x * r2x + r2y * r2y + r2z * r2z;
        if (MathF.Abs(len0Sq - 1f) > tolerance || MathF.Abs(len1Sq - 1f) > tolerance || MathF.Abs(len2Sq - 1f) > tolerance)
            return false;

        float dot01 = r0x * r1x + r0y * r1y + r0z * r1z;
        float dot02 = r0x * r2x + r0y * r2y + r0z * r2z;
        float dot12 = r1x * r2x + r1y * r2y + r1z * r2z;
        if (MathF.Abs(dot01) > tolerance || MathF.Abs(dot02) > tolerance || MathF.Abs(dot12) > tolerance)
            return false;

        float det =
            r0x * (r1y * r2z - r1z * r2y) -
            r0y * (r1x * r2z - r1z * r2x) +
            r0z * (r1x * r2y - r1y * r2x);
        return float.IsFinite(det) && MathF.Abs(det - 1f) <= tolerance;
    }

    public static float[]? OrthonormalizeMatrix3x3(float[]? m)
    {
        if (m is null || m.Length != 9) return null;
        for (int i = 0; i < 9; i++)
        {
            if (!float.IsFinite(m[i])) return null;
        }
        float r0x = m[0], r0y = m[1], r0z = m[2];
        float r1x = m[3], r1y = m[4], r1z = m[5];
        float r2x = m[6], r2y = m[7], r2z = m[8];

        float det =
            r0x * (r1y * r2z - r1z * r2y) -
            r0y * (r1x * r2z - r1z * r2x) +
            r0z * (r1x * r2y - r1y * r2x);
        if (!float.IsFinite(det) || det <= 1e-4f)
            return null;

        float len0 = MathF.Sqrt(r0x * r0x + r0y * r0y + r0z * r0z);
        if (!float.IsFinite(len0) || len0 <= 1e-5f) return null;
        r0x /= len0; r0y /= len0; r0z /= len0;

        float dot01 = r0x * r1x + r0y * r1y + r0z * r1z;
        r1x -= r0x * dot01; r1y -= r0y * dot01; r1z -= r0z * dot01;
        float len1 = MathF.Sqrt(r1x * r1x + r1y * r1y + r1z * r1z);
        if (!float.IsFinite(len1) || len1 <= 1e-5f) return null;
        r1x /= len1; r1y /= len1; r1z /= len1;

        float o2x = r0y * r1z - r0z * r1y;
        float o2y = r0z * r1x - r0x * r1z;
        float o2z = r0x * r1y - r0y * r1x;
        float len2 = MathF.Sqrt(o2x * o2x + o2y * o2y + o2z * o2z);
        if (!float.IsFinite(len2) || len2 <= 1e-5f) return null;
        o2x /= len2; o2y /= len2; o2z /= len2;

        return [r0x, r0y, r0z, r1x, r1y, r1z, o2x, o2y, o2z];
    }

    public static RagdollJointSpec MapConstraint(HkxRagdollConstraintInput constraint)
    {
        float[]? frameA = OrthonormalizeMatrix3x3(constraint.FrameA);
        float[]? frameB = OrthonormalizeMatrix3x3(constraint.FrameB);
        float[]? pivotA = ValidateVector3(constraint.PivotA);
        float[]? pivotB = ValidateVector3(constraint.PivotB);

        if (constraint.Kind == HkxRagdollConstraintKind.Fixed)
            return new RagdollJointSpec(RagdollJointKind.Cone, 0f, 0f, 0f, 0f, frameA, frameB, pivotA, pivotB,
                constraint.ConeAngleMode, constraint.PlaneAngleMode);
        if (constraint.Kind == HkxRagdollConstraintKind.Hinge || constraint.Kind == HkxRagdollConstraintKind.LimitedHinge)
        {
            float lo = ClampDegrees(constraint.MinAngleRadians * RadToDeg, -179f, 179f);
            float hi = ClampDegrees(constraint.MaxAngleRadians * RadToDeg, -179f, 179f);
            if (lo > hi) (lo, hi) = (hi, lo);
            if (MathF.Abs(hi - lo) < 0.5f && constraint.Kind == HkxRagdollConstraintKind.Hinge)
            {
                lo = -120f;
                hi = 120f;
            }
            return new RagdollJointSpec(RagdollJointKind.Hinge, 0f, 0f, lo, hi, frameA, frameB, pivotA, pivotB,
                constraint.ConeAngleMode, constraint.PlaneAngleMode);
        }
        float coneRad = constraint.ConeMaxAngleRadians ?? 0f;
        float planeRad = MathF.Max(MathF.Abs(constraint.PlaneMinAngleRadians ?? 0f), MathF.Abs(constraint.PlaneMaxAngleRadians ?? 0f));
        float swingRad = MathF.Max(coneRad, planeRad);
        float swingDeg = swingRad > 0f
            ? ClampDegrees(swingRad * RadToDeg, 1f, 179f)
            : DefaultSwingSpanDegrees;

        float twistDeg;
        if (constraint.TwistMinAngleRadians.HasValue || constraint.TwistMaxAngleRadians.HasValue)
        {
            float tMin = constraint.TwistMinAngleRadians ?? 0f;
            float tMax = constraint.TwistMaxAngleRadians ?? 0f;
            float span = MathF.Max(MathF.Abs(tMax - tMin) * 0.5f, MathF.Max(MathF.Abs(tMin), MathF.Abs(tMax)));
            twistDeg = ClampDegrees(span * RadToDeg, 0f, 179f);
        }
        else
        {
            twistDeg = DefaultTwistSpanDegrees;
        }

        return new RagdollJointSpec(RagdollJointKind.Cone, swingDeg, twistDeg, -90f, 90f, frameA, frameB, pivotA, pivotB,
            constraint.ConeAngleMode, constraint.PlaneAngleMode);
    }

    private static HkxRagdollConstraintKind ParseConstraintKind(string? kind) => kind?.Trim().ToLowerInvariant() switch
    {
        "fixed" => HkxRagdollConstraintKind.Fixed,
        "hinge" => HkxRagdollConstraintKind.Hinge,
        "limited_hinge" or "limitedhinge" => HkxRagdollConstraintKind.LimitedHinge,
        "ball_and_socket" or "ballandsocket" => HkxRagdollConstraintKind.BallAndSocket,
        "ragdoll" => HkxRagdollConstraintKind.Ragdoll,
        _ => HkxRagdollConstraintKind.Unknown,
    };

    private static bool TryReadInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value);
    }

    private static bool TryReadString(JsonElement obj, string name, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return false;
        value = el.GetString();
        return true;
    }

    private static float? ReadOptionalFloat(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return null;
        return FiniteOrNull(el.GetSingle());
    }

    private static float[]? ReadOptionalFloatArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array) return null;
        int len = el.GetArrayLength();
        if (len == 0) return null;
        var arr = new float[len];
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number) return null;
            float val = item.GetSingle();
            if (!float.IsFinite(val)) return null;
            arr[idx++] = val;
        }
        return arr;
    }

    private static float ClampDegrees(float deg, float min, float max) =>
        float.IsFinite(deg) ? Math.Clamp(deg, min, max) : Math.Clamp(0f, min, max);
}
