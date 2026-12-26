using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Services.Physics;

public enum PropJointKind
{
    Pin,
    Hinge,
    Slider,
    Generic6Dof,
}

public readonly record struct PropVec3(float X, float Y, float Z);

public readonly record struct PropLimit(bool Present, float Min, float Max, float Tau);

public readonly record struct PropBodyFrame(bool Present, float OwnerScale, PropVec3 Origin, float[] Basis);

public readonly record struct PropConstraintFrames(PropBodyFrame Child, PropBodyFrame Parent);

public readonly record struct PropJointFrame(PropVec3 Origin, float[] Basis);

public sealed record PropConstraintSpec(
    uint CollisionIndex,
    int ChildBody,
    int ParentBody,
    string Kind,
    bool Breakable,
    float BreakThreshold,
    bool HasFrames,
    PropVec3 PivotA,
    PropVec3 PivotB,
    float[] RotationA,
    float[] RotationB,
    PropLimit Twist,
    PropLimit Cone,
    PropLimit Plane,
    PropLimit Hinge,
    float Friction,
    bool MotorEnabled,
    PropLimit LinearLimit,
    bool LinearMotorEnabled,
    bool SetupStabilization,
    byte BallSocketMethod,
    ushort UnreadAtom);

public sealed record PropJointPlan(
    PropJointKind Kind,
    bool EnableAngularLimit,
    float AngularLower,
    float AngularUpper,
    bool EnableLinearLimit,
    float LinearLower,
    float LinearUpper,
    bool Breakable,
    float BreakThreshold);

public static class PropConstraintParser
{
    public const int ExpectedFieldCount = 22;

    public static readonly float[] IdentityBasis = [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f];

    public static IReadOnlyList<PropConstraintSpec> ParsePackedConstraints(IReadOnlyList<string>? lines)
    {
        if (lines is not { Count: > 0 }) return Array.Empty<PropConstraintSpec>();
        var result = new List<PropConstraintSpec>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            if (TryParseLine(lines[i], out var spec))
                result.Add(spec);
        }
        return result;
    }

    public static IReadOnlyList<(PropConstraintSpec Spec, PropConstraintFrames Frames)> ParseConstraintEntries(
        IReadOnlyList<string>? lines,
        IReadOnlyList<string>? frameLines)
    {
        if (lines is not { Count: > 0 }) return Array.Empty<(PropConstraintSpec, PropConstraintFrames)>();
        var frames = ParseConstraintFrames(frameLines);
        var empty = new PropBodyFrame(false, 1f, default, Array.Empty<float>());
        var emptyPair = new PropConstraintFrames(empty, empty);
        var result = new List<(PropConstraintSpec, PropConstraintFrames)>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
        {
            if (!TryParseLine(lines[i], out var spec)) continue;
            result.Add((spec, i < frames.Count ? frames[i] : emptyPair));
        }
        return result;
    }

    public static bool TryParseLine(string? line, out PropConstraintSpec spec)
    {
        spec = null!;
        if (string.IsNullOrWhiteSpace(line)) return false;
        var parts = line.Split('|');
        if (parts.Length != ExpectedFieldCount) return false;

        if (!uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint collisionIndex)) return false;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int childBody)) return false;
        if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parentBody)) return false;
        string kind = parts[3].Trim();
        if (!TryParseBool(parts[4], out bool breakable)) return false;
        if (!TryParseFloat(parts[5], out float breakThreshold) || breakThreshold < 0f) return false;
        if (!TryParseBool(parts[6], out bool hasFrames)) return false;
        if (!TryParseVec3(parts[7], out var pivotA)) return false;
        if (!TryParseVec3(parts[8], out var pivotB)) return false;
        if (!TryParseMatrix(parts[9], out var rotationA)) return false;
        if (!TryParseMatrix(parts[10], out var rotationB)) return false;
        if (!TryParseLimit(parts[11], out var twist)) return false;
        if (!TryParseLimit(parts[12], out var cone)) return false;
        if (!TryParseLimit(parts[13], out var plane)) return false;
        if (!TryParseLimit(parts[14], out var hinge)) return false;
        if (!TryParseFloat(parts[15], out float friction)) return false;
        if (!TryParseBool(parts[16], out bool motorEnabled)) return false;
        if (!TryParseLimit(parts[17], out var linearLimit)) return false;
        if (!TryParseBool(parts[18], out bool linearMotorEnabled)) return false;
        if (!TryParseBool(parts[19], out bool setupStabilization)) return false;
        if (!byte.TryParse(parts[20], NumberStyles.Integer, CultureInfo.InvariantCulture, out byte ballSocketMethod)) return false;
        if (!ushort.TryParse(parts[21], NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort unreadAtom)) return false;

        spec = new PropConstraintSpec(
            collisionIndex, childBody, parentBody, kind, breakable, breakThreshold,
            hasFrames, pivotA, pivotB, rotationA, rotationB,
            twist, cone, plane, hinge, friction, motorEnabled,
            linearLimit, linearMotorEnabled, setupStabilization, ballSocketMethod, unreadAtom);
        return true;
    }

    public static HashSet<(uint CollisionIndex, int BodyIndex)> ParseBodyIds(IReadOnlyList<string>? ids)
    {
        var result = new HashSet<(uint, int)>();
        if (ids is not { Count: > 0 }) return result;
        for (int i = 0; i < ids.Count; i++)
        {
            string? text = ids[i];
            if (string.IsNullOrWhiteSpace(text)) continue;
            int sep = text.IndexOf(':');
            if (sep <= 0 || sep >= text.Length - 1) continue;
            if (uint.TryParse(text.AsSpan(0, sep), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint colIdx)
                && int.TryParse(text.AsSpan(sep + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bodyIdx)
                && bodyIdx >= 0)
            {
                result.Add((colIdx, bodyIdx));
            }
        }
        return result;
    }

    public static IReadOnlyList<PropConstraintFrames> ParseConstraintFrames(IReadOnlyList<string>? lines)
    {
        if (lines is not { Count: > 0 }) return Array.Empty<PropConstraintFrames>();
        var result = new PropConstraintFrames[lines.Count];
        var empty = new PropBodyFrame(false, 1f, default, Array.Empty<float>());
        for (int i = 0; i < lines.Count; i++)
        {
            string? line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                result[i] = new PropConstraintFrames(empty, empty);
                continue;
            }
            var parts = line.Split('|');
            if (parts.Length != 8)
            {
                result[i] = new PropConstraintFrames(empty, empty);
                continue;
            }
            bool okChild = TryParseBodyFrame(parts[0], parts[1], parts[2], parts[3], out var child);
            bool okParent = TryParseBodyFrame(parts[4], parts[5], parts[6], parts[7], out var parent);
            result[i] = new PropConstraintFrames(okChild ? child : empty, okParent ? parent : empty);
        }
        return result;
    }

    public static bool TryResolveEndpointPair<TBody>(
        IReadOnlyDictionary<(uint CollisionIndex, int BodyIndex), TBody> bodyMap,
        uint collisionIndex,
        int childBodyIndex,
        int parentBodyIndex,
        TBody? legacySourceBody,
        Func<TBody, bool> isRigid,
        out TBody? bodyA,
        out TBody? bodyB,
        out bool useWorldAnchor) where TBody : class
    {
        bodyA = null;
        bodyB = null;
        useWorldAnchor = false;

        if (bodyMap.Count > 0)
        {
            if (!bodyMap.TryGetValue((collisionIndex, childBodyIndex), out bodyA))
                return false;
            if (parentBodyIndex >= 0)
            {
                if (!bodyMap.TryGetValue((collisionIndex, parentBodyIndex), out bodyB))
                    return false;
                if (ReferenceEquals(bodyB, bodyA))
                    return false;
                return true;
            }
            if (!isRigid(bodyA)) return false;
            useWorldAnchor = true;
            return true;
        }

        if (legacySourceBody == null || !isRigid(legacySourceBody))
            return false;
        bodyA = legacySourceBody;
        useWorldAnchor = true;
        return true;
    }

    public static PropJointFrame ComposeModelFrame(PropConstraintSpec spec, PropBodyFrame? childFrame)
    {
        var basis = spec.HasFrames && spec.RotationA.Length == 9 ? spec.RotationA : IdentityBasis;
        if (childFrame is not { Present: true } cf)
            return new PropJointFrame(spec.PivotA, basis);

        float scale = float.IsFinite(cf.OwnerScale) && cf.OwnerScale > 0f ? cf.OwnerScale : 1f;
        var scaledPivot = new PropVec3(spec.PivotA.X * scale, spec.PivotA.Y * scale, spec.PivotA.Z * scale);
        var bodyBasis = cf.Basis.Length == 9 ? cf.Basis : IdentityBasis;
        var rotatedPivot = MulVec(bodyBasis, scaledPivot);
        var origin = new PropVec3(cf.Origin.X + rotatedPivot.X, cf.Origin.Y + rotatedPivot.Y, cf.Origin.Z + rotatedPivot.Z);
        return new PropJointFrame(origin, MulMat(bodyBasis, basis));
    }

    public static PropJointFrame ComputeLocalJointFrame(
        PropJointFrame modelFrame,
        PropJointFrame holderFrame,
        PropVec3 holderScale,
        PropJointFrame bodyLocalFrame,
        bool bodyIsRigid)
    {
        var bodyInParentBasis = MulMat(holderFrame.Basis, bodyLocalFrame.Basis);
        var bodyInParentOrigin = AddVec(holderFrame.Origin, MulVec(holderFrame.Basis, bodyLocalFrame.Origin));

        PropVec3 pivotForBody = bodyIsRigid
            ? new PropVec3(
                modelFrame.Origin.X * SafeScaleComponent(holderScale.X),
                modelFrame.Origin.Y * SafeScaleComponent(holderScale.Y),
                modelFrame.Origin.Z * SafeScaleComponent(holderScale.Z))
            : modelFrame.Origin;

        var jointOrigin = AddVec(bodyInParentOrigin, MulVec(bodyInParentBasis, pivotForBody));
        var jointBasis = MulMat(Orthonormalize(bodyInParentBasis), Orthonormalize(modelFrame.Basis));

        var invHolderBasis = InvertBasis(holderFrame.Basis);
        var relOrigin = SubVec(jointOrigin, holderFrame.Origin);
        return new PropJointFrame(MulVec(invHolderBasis, relOrigin), MulMat(invHolderBasis, jointBasis));
    }

    public static PropJointKind ClassifyJoint(PropConstraintSpec c)
    {
        string k = NormalizeKind(c.Kind);
        if (k.Contains("hinge", StringComparison.Ordinal)) return PropJointKind.Hinge;
        if (k.Contains("prismatic", StringComparison.Ordinal) || k.Contains("slider", StringComparison.Ordinal)) return PropJointKind.Slider;
        if (k.Contains("ball", StringComparison.Ordinal) || k.Contains("socket", StringComparison.Ordinal)
            || k.Contains("pin", StringComparison.Ordinal) || k.Contains("point", StringComparison.Ordinal))
            return PropJointKind.Pin;
        if (k.Contains("ragdoll", StringComparison.Ordinal) || k.Contains("limited", StringComparison.Ordinal)
            || k.Contains("malleable", StringComparison.Ordinal) || k.Contains("generic", StringComparison.Ordinal)
            || k.Contains("fixed", StringComparison.Ordinal) || k.Contains("wheel", StringComparison.Ordinal)
            || k.Contains("stiff", StringComparison.Ordinal) || k.Contains("spring", StringComparison.Ordinal)
            || k.Contains("chain", StringComparison.Ordinal))
            return PropJointKind.Generic6Dof;

        if (c.Hinge.Present) return PropJointKind.Hinge;
        if (c.LinearLimit.Present && !c.Twist.Present && !c.Cone.Present && !c.Plane.Present) return PropJointKind.Slider;
        if (c.Twist.Present || c.Cone.Present || c.Plane.Present || c.LinearLimit.Present) return PropJointKind.Generic6Dof;
        return PropJointKind.Pin;
    }

    public static PropJointPlan BuildJointPlan(PropConstraintSpec c)
    {
        var kind = ClassifyJoint(c);
        bool enableAngular = kind == PropJointKind.Hinge && c.Hinge.Present;
        float angLow = enableAngular ? c.Hinge.Min : 0f;
        float angHigh = enableAngular ? c.Hinge.Max : 0f;
        if (kind == PropJointKind.Generic6Dof && c.Twist.Present)
        {
            enableAngular = true;
            angLow = c.Twist.Min;
            angHigh = c.Twist.Max;
        }
        bool enableLinear = c.LinearLimit.Present && kind is PropJointKind.Slider or PropJointKind.Generic6Dof;
        float linLow = enableLinear ? c.LinearLimit.Min : 0f;
        float linHigh = enableLinear ? c.LinearLimit.Max : 0f;
        return new PropJointPlan(kind, enableAngular, angLow, angHigh, enableLinear, linLow, linHigh,
            c.Breakable, c.BreakThreshold);
    }

    public static bool ShouldBreak(PropConstraintSpec c, float impulseOrForce) =>
        c.Breakable && float.IsFinite(c.BreakThreshold) && c.BreakThreshold > 0f
        && float.IsFinite(impulseOrForce) && impulseOrForce >= c.BreakThreshold;

    private static float SafeScaleComponent(float v) => float.IsFinite(v) && v != 0f ? v : 1f;

    private static PropVec3 AddVec(PropVec3 a, PropVec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static PropVec3 SubVec(PropVec3 a, PropVec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static PropVec3 MulVec(float[] m, PropVec3 v) => new(
        m[0] * v.X + m[1] * v.Y + m[2] * v.Z,
        m[3] * v.X + m[4] * v.Y + m[5] * v.Z,
        m[6] * v.X + m[7] * v.Y + m[8] * v.Z);

    private static float[] MulMat(float[] a, float[] b)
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

    private static float[] Orthonormalize(float[] m)
    {
        var c0 = Normalize(new PropVec3(m[0], m[3], m[6]), new PropVec3(1f, 0f, 0f));
        var raw1 = new PropVec3(m[1], m[4], m[7]);
        float d10 = Dot(raw1, c0);
        var c1 = Normalize(new PropVec3(raw1.X - d10 * c0.X, raw1.Y - d10 * c0.Y, raw1.Z - d10 * c0.Z), new PropVec3(0f, 1f, 0f));
        var c2 = Normalize(Cross(c0, c1), new PropVec3(0f, 0f, 1f));
        return [c0.X, c1.X, c2.X, c0.Y, c1.Y, c2.Y, c0.Z, c1.Z, c2.Z];
    }

    private static float[] InvertBasis(float[] m)
    {
        float c00 = m[4] * m[8] - m[5] * m[7];
        float c01 = -(m[3] * m[8] - m[5] * m[6]);
        float c02 = m[3] * m[7] - m[4] * m[6];
        float det = m[0] * c00 + m[1] * c01 + m[2] * c02;
        if (!float.IsFinite(det) || MathF.Abs(det) < 1e-12f)
            return (float[])IdentityBasis.Clone();
        float invDet = 1f / det;
        return
        [
            c00 * invDet,
            -(m[1] * m[8] - m[2] * m[7]) * invDet,
            (m[1] * m[5] - m[2] * m[4]) * invDet,
            c01 * invDet,
            (m[0] * m[8] - m[2] * m[6]) * invDet,
            -(m[0] * m[5] - m[2] * m[3]) * invDet,
            c02 * invDet,
            -(m[0] * m[7] - m[1] * m[6]) * invDet,
            (m[0] * m[4] - m[1] * m[3]) * invDet,
        ];
    }

    private static float Dot(PropVec3 a, PropVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    private static PropVec3 Cross(PropVec3 a, PropVec3 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);

    private static PropVec3 Normalize(PropVec3 v, PropVec3 fallback)
    {
        float lenSq = Dot(v, v);
        if (!float.IsFinite(lenSq) || lenSq < 1e-12f) return fallback;
        float inv = 1f / MathF.Sqrt(lenSq);
        return new PropVec3(v.X * inv, v.Y * inv, v.Z * inv);
    }

    private static bool TryParseBodyFrame(string presentText, string scaleText, string originText, string basisText, out PropBodyFrame frame)
    {
        frame = new PropBodyFrame(false, 1f, default, Array.Empty<float>());
        if (!TryParseBool(presentText, out bool present) || !present) return false;
        if (!TryParseFloat(scaleText, out float scale) || scale <= 0f) return false;
        if (!TryParseVec3(originText, out var origin)) return false;
        if (!TryParseMatrix(basisText, out var basis)) return false;
        frame = new PropBodyFrame(true, scale, origin, basis);
        return true;
    }

    private static string NormalizeKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind)) return string.Empty;
        Span<char> buf = kind.Length <= 64 ? stackalloc char[kind.Length] : new char[kind.Length];
        int len = 0;
        for (int i = 0; i < kind.Length; i++)
        {
            char ch = kind[i];
            if (ch is ' ' or '_' or '-') continue;
            buf[len++] = char.ToLowerInvariant(ch);
        }
        return new string(buf[..len]);
    }

    private static bool TryParseBool(string text, out bool value)
    {
        if (text == "1") { value = true; return true; }
        if (text == "0") { value = false; return true; }
        value = false;
        return false;
    }

    private static bool TryParseFloat(string text, out float value)
    {
        if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value))
            return true;
        value = 0f;
        return false;
    }

    private static bool TryParseVec3(string text, out PropVec3 vec)
    {
        vec = default;
        var parts = text.Split(',');
        if (parts.Length != 3) return false;
        if (!TryParseFloat(parts[0], out float x) || !TryParseFloat(parts[1], out float y) || !TryParseFloat(parts[2], out float z))
            return false;
        vec = new PropVec3(x, y, z);
        return true;
    }

    private static bool TryParseMatrix(string text, out float[] matrix)
    {
        if (text.Length == 0) { matrix = Array.Empty<float>(); return true; }
        var parts = text.Split(',');
        if (parts.Length != 9) { matrix = Array.Empty<float>(); return false; }
        var m = new float[9];
        for (int i = 0; i < 9; i++)
        {
            if (!TryParseFloat(parts[i], out m[i])) { matrix = Array.Empty<float>(); return false; }
        }
        matrix = m;
        return true;
    }

    private static bool TryParseLimit(string text, out PropLimit limit)
    {
        limit = default;
        if (text == "0") return true;
        var parts = text.Split(',');
        if (parts.Length != 4 || parts[0] != "1") return false;
        if (!TryParseFloat(parts[1], out float min) || !TryParseFloat(parts[2], out float max) || !TryParseFloat(parts[3], out float tau))
            return false;
        limit = new PropLimit(true, min, max, tau);
        return true;
    }
}
