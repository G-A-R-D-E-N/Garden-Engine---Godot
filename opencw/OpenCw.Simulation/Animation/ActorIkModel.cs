using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public readonly record struct IkVec3(float X, float Y, float Z)
{
    public static IkVec3 Zero => new(0f, 0f, 0f);
    public static IkVec3 operator +(IkVec3 a, IkVec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static IkVec3 operator -(IkVec3 a, IkVec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static IkVec3 operator *(IkVec3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
    public static IkVec3 operator /(IkVec3 a, float s) => new(a.X / s, a.Y / s, a.Z / s);
    public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);
    public float LengthSquared => X * X + Y * Y + Z * Z;
    public IkVec3 Normalized => Length > 1e-9f ? this / Length : Zero;
    public static IkVec3 Cross(IkVec3 a, IkVec3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static float Dot(IkVec3 a, IkVec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static IkVec3 Lerp(IkVec3 a, IkVec3 b, float t) => a + (b - a) * t;
}

public readonly record struct IkLegChain(int Hip, int Knee, int Foot, IkVec3 HipRest, float ThighLength, float ShinLength);

public readonly record struct IkFootTarget(IkVec3 FootPosition, IkVec3 GroundNormal, float ContactWeight, float PelvisDrop);

public readonly record struct IkLookAngles(float YawRad, float PitchRad, float SpineYawRad, float SpinePitchRad);

public readonly record struct IkHeadTurn(float MinDegreesPerSecond, float MaxDegreesPerSecond, float MinAngleDegrees, float MaxAngleDegrees)
{
    public float DegreesPerSecond(float remainingDegrees)
    {
        float span = MaxAngleDegrees - MinAngleDegrees;
        float t = span > 0f ? Math.Clamp((remainingDegrees - MinAngleDegrees) / span, 0f, 1f) : remainingDegrees >= MaxAngleDegrees ? 1f : 0f;
        return MinDegreesPerSecond + (MaxDegreesPerSecond - MinDegreesPerSecond) * t;
    }

    public (float Yaw, float Pitch) Step(float yaw, float pitch, float goalYaw, float goalPitch, float dt)
    {
        float yawLeft = goalYaw - yaw;
        float pitchLeft = goalPitch - pitch;
        float left = MathF.Sqrt(yawLeft * yawLeft + pitchLeft * pitchLeft);
        float step = float.DegreesToRadians(DegreesPerSecond(float.RadiansToDegrees(left))) * MathF.Max(0f, dt);
        return left > step ? (yaw + yawLeft * step / left, pitch + pitchLeft * step / left) : (goalYaw, goalPitch);
    }
}

public sealed record IkSettings
{
    private float _maxYawRad;
    private float _maxPitchRad;
    private float _minPitchRad;
    private float _spineShare;
    private float _maxFootCorrection;
    private float _maxSlopeRad;
    private float _maxPelvisDrop;
    private float _maxPelvisRise;
    private float _footBlend;

    public float MaxYawRad
    {
        get => _maxYawRad;
        init => _maxYawRad = ClampFinite(value, 0f, 0f, MathF.PI);
    }
    public float MaxPitchRad
    {
        get => _maxPitchRad;
        init => _maxPitchRad = ClampFinite(value, 0f, 0f, MathF.PI);
    }
    public float MinPitchRad
    {
        get => _minPitchRad;
        init => _minPitchRad = -ClampFinite(value, 0f, 0f, MathF.PI);
    }
    public float SpineShare
    {
        get => _spineShare;
        init => _spineShare = ClampFinite(value, 0f, 0f, 0.9f);
    }
    public float MaxFootCorrection
    {
        get => _maxFootCorrection;
        init => _maxFootCorrection = ClampFinite(value, 0f, 0f, 2f);
    }
    public float MaxSlopeRad
    {
        get => _maxSlopeRad;
        init => _maxSlopeRad = ClampFinite(value, 0f, 0f, MathF.PI * 0.5f);
    }
    public float MaxPelvisDrop
    {
        get => _maxPelvisDrop;
        init => _maxPelvisDrop = ClampFinite(value, 0f, 0f, 2f);
    }
    public float MaxPelvisRise
    {
        get => _maxPelvisRise;
        init => _maxPelvisRise = ClampFinite(value, 0f, 0f, 2f);
    }
    public float FootBlend
    {
        get => _footBlend;
        init => _footBlend = ClampFinite(value, 0f, 0f, 1f);
    }
    public IkHeadTurn? HeadTurn { get; init; }
    public bool HeadTrackingDisabled { get; init; }
    public float? FootIkDistanceMeters { get; init; }

    public static IkSettings Default => new()
    {
        MaxYawRad = 60f * MathF.PI / 180f,
        MaxPitchRad = 30f * MathF.PI / 180f,
        MinPitchRad = 30f * MathF.PI / 180f,
        SpineShare = 0.35f,
        MaxFootCorrection = 0.35f,
        MaxSlopeRad = 45f * MathF.PI / 180f,
        MaxPelvisDrop = 0.25f,
        MaxPelvisRise = 0.15f,
        FootBlend = 0.5f,
    };

    private static float ClampFinite(float value, float fallback, float lo, float hi) =>
        float.IsFinite(value) ? Math.Clamp(value, lo, hi) : fallback;

    public IkSettings WithMaxFootCorrection(float value) => Copy() with { MaxFootCorrection = value };
    public IkSettings WithMaxSlopeRad(float value) => Copy() with { MaxSlopeRad = value };
    public IkSettings WithFootBlend(float value) => Copy() with { FootBlend = value };
    public IkSettings WithMaxPelvisDrop(float value) => Copy() with { MaxPelvisDrop = value };
    public IkSettings WithMaxPelvisRise(float value) => Copy() with { MaxPelvisRise = value };

    private IkSettings Copy() => new()
    {
        MaxYawRad = MaxYawRad,
        MaxPitchRad = MaxPitchRad,
        MinPitchRad = -MinPitchRad,
        SpineShare = SpineShare,
        MaxFootCorrection = MaxFootCorrection,
        MaxSlopeRad = MaxSlopeRad,
        MaxPelvisDrop = MaxPelvisDrop,
        MaxPelvisRise = MaxPelvisRise,
        FootBlend = FootBlend,
        HeadTurn = HeadTurn,
        HeadTrackingDisabled = HeadTrackingDisabled,
        FootIkDistanceMeters = FootIkDistanceMeters,
    };
}

public static class IkGmsts
{
    public const string FootCorrectionSetting = "fIkFootMaxCorrection";
    public const string SlopeSetting = "fIkFootMaxSlope";
    public const string PelvisDropSetting = "fIkFootMaxPelvisDrop";
    public const string PelvisRiseSetting = "fIkFootMaxPelvisRise";
    public const string FootBlendSetting = "fIkFootBlend";
    public const string HeadYawSetting = "fIkHeadMaxYaw";
    public const string HeadPitchSetting = "fIkHeadMaxPitch";
    public const string HeadSpineShareSetting = "fIkHeadSpineShare";
    public const string TurnSpeedMinSetting = "fHeadTrackSpeedMin";
    public const string TurnSpeedMaxSetting = "fHeadTrackSpeedMax";
    public const string TurnMinAngleSetting = "fHeadTrackSpeedMinAngle";
    public const string TurnMaxAngleSetting = "fHeadTrackSpeedMaxAngle";
    public const string DisableHeadTrackingSetting = "bDisableHeadTracking:HeadTracking";
    public const string FootIkDistanceSetting = "fFootIKDistance:GamePlay";

    public static IkSettings Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var d = IkSettings.Default;
        return new IkSettings
        {
            MaxYawRad = Float(reader, HeadYawSetting, d.MaxYawRad),
            MaxPitchRad = Float(reader, HeadPitchSetting, d.MaxPitchRad),
            MinPitchRad = Float(reader, HeadPitchSetting, -d.MinPitchRad),
            SpineShare = Float(reader, HeadSpineShareSetting, d.SpineShare),
            MaxFootCorrection = Float(reader, FootCorrectionSetting, d.MaxFootCorrection),
            MaxSlopeRad = Float(reader, SlopeSetting, d.MaxSlopeRad),
            MaxPelvisDrop = Float(reader, PelvisDropSetting, d.MaxPelvisDrop),
            MaxPelvisRise = Float(reader, PelvisRiseSetting, d.MaxPelvisRise),
            FootBlend = Float(reader, FootBlendSetting, d.FootBlend),
            HeadTurn = ReadHeadTurn(reader),
            HeadTrackingDisabled = EngineSettingDefaults.Whole(DisableHeadTrackingSetting) is > 0,
            FootIkDistanceMeters = EngineSettingDefaults.Number(FootIkDistanceSetting) is { } units and > 0 ? (float)units * WorldScale.Fo4ToGodot : null,
        };
    }

    private static IkHeadTurn? ReadHeadTurn(IRecordReader reader)
    {
        if (GmstSettings.FloatOrNull(reader, TurnSpeedMinSetting) is not { } min || min <= 0f
            || GmstSettings.FloatOrNull(reader, TurnSpeedMaxSetting) is not { } max || max <= 0f
            || GmstSettings.FloatOrNull(reader, TurnMinAngleSetting) is not { } minAngle
            || GmstSettings.FloatOrNull(reader, TurnMaxAngleSetting) is not { } maxAngle)
            return null;
        return new IkHeadTurn(min, max, minAngle, maxAngle);
    }

    private static float Float(IRecordReader reader, string editorId, float fallback) =>
        GmstSettings.Float(reader, editorId, fallback);
}

public static class IkBoneResolver
{
    public static bool TryLegs(IReadOnlyList<string> names, IReadOnlyList<int> parents, IReadOnlyList<IkVec3> rest, out IkLegChain left, out IkLegChain right)
    {
        left = default;
        right = default;
        if (TryLeg(names, parents, rest, true, out var l)) left = l; else return false;
        if (TryLeg(names, parents, rest, false, out var r)) { right = r; return true; }
        return false;
    }

    public static int[] SpineChain(IReadOnlyList<string> names, IReadOnlyList<int> parents, int head)
    {
        var chain = new List<int>();
        if (head < 0 || head >= names.Count) return chain.ToArray();
        int cur = head;
        var guard = new HashSet<int>();
        while (cur >= 0 && cur < names.Count && guard.Add(cur) && IsSpineBone(names[cur]))
        {
            chain.Add(cur);
            cur = cur < parents.Count ? parents[cur] : -1;
        }
        chain.Reverse();
        return chain.Count == 0 || chain[^1] == head ? chain.ToArray() : Array.Empty<int>();
    }

    private static bool TryLeg(IReadOnlyList<string> names, IReadOnlyList<int> parents, IReadOnlyList<IkVec3> rest, bool leftSide, out IkLegChain chain)
    {
        chain = default;
        string footToken = leftSide ? "llegfoot" : "rlegfoot";
        string calfToken = leftSide ? "llegcalf" : "rlegcalf";
        string thighToken = leftSide ? "llegthigh" : "rlegthigh";
        int foot = Find(names, footToken);
        if (foot < 0) return false;
        int knee = AncestorMatch(names, parents, foot, calfToken);
        if (knee < 0) return false;
        int hip = AncestorMatch(names, parents, knee, thighToken);
        if (hip < 0) return false;
        if (hip >= rest.Count) return false;
        chain = new IkLegChain(hip, knee, foot, rest[hip], Dist(rest, hip, knee), Dist(rest, knee, foot));
        return chain.ThighLength > 1e-6f && chain.ShinLength > 1e-6f;
    }

    private static float Dist(IReadOnlyList<IkVec3> rest, int a, int b) =>
        a >= 0 && b >= 0 && a < rest.Count && b < rest.Count ? (rest[b] - rest[a]).Length : 0f;

    private static int Find(IReadOnlyList<string> names, string token)
    {
        for (int i = 0; i < names.Count; i++)
            if (Normalized(names[i]).Contains(token, StringComparison.Ordinal)) return i;
        return -1;
    }

    private static int AncestorMatch(IReadOnlyList<string> names, IReadOnlyList<int> parents, int from, string token)
    {
        int cur = from;
        var guard = new HashSet<int>();
        while (cur >= 0 && cur < names.Count && guard.Add(cur))
        {
            if (Normalized(names[cur]).Contains(token, StringComparison.Ordinal)) return cur;
            cur = cur < parents.Count ? parents[cur] : -1;
        }
        return -1;
    }

    private static bool IsSpineBone(string name)
    {
        string n = Normalized(name);
        return n.Contains("neck", StringComparison.Ordinal)
            || n.Contains("head", StringComparison.Ordinal)
            || n.Contains("spine", StringComparison.Ordinal)
            || n.Contains("chest", StringComparison.Ordinal);
    }

    private static string Normalized(string name) => (name ?? string.Empty).Trim().ToLowerInvariant().Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty);
}

public readonly record struct IkLegPose(IkVec3 Hip, IkVec3 Knee, IkVec3 Foot);

public readonly record struct IkLegDelta(float HipDeltaRad, float KneeDeltaRad, bool Solved);

public static class ActorIkModel
{
    private const float Eps = 1e-6f;

    public static IkLookAngles LookAt(IkVec3 headPos, IkVec3 headFwd, IkVec3 headRight, IkVec3 headUp, IkVec3 targetPos, IkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var to = targetPos - headPos;
        if (to.LengthSquared < Eps) return new IkLookAngles(0f, 0f, 0f, 0f);
        var dir = to.Normalized;
        var fwdN = headFwd.Normalized;
        var rightN = headRight.Normalized;
        var upN = headUp.Normalized;
        float yaw = Math.Clamp(SignedAngle(fwdN, dir, upN), -settings.MaxYawRad, settings.MaxYawRad);
        float localFwd = IkVec3.Dot(dir, fwdN);
        float localRight = IkVec3.Dot(dir, rightN);
        float localUp = IkVec3.Dot(dir, upN);
        float horiz = MathF.Sqrt(localFwd * localFwd + localRight * localRight);
        float pitch = Math.Clamp(MathF.Atan2(localUp, horiz), settings.MinPitchRad, settings.MaxPitchRad);
        float spineYaw = yaw * settings.SpineShare;
        float spinePitch = pitch * settings.SpineShare;
        return new IkLookAngles(yaw - spineYaw, pitch - spinePitch, spineYaw, spinePitch);
    }

    public static float SignedAngle(IkVec3 from, IkVec3 to, IkVec3 axis)
    {
        var axisN = axis.Normalized;
        if (axisN.LengthSquared < Eps) return 0f;
        var a = (from - axisN * IkVec3.Dot(from, axisN)).Normalized;
        var b = (to - axisN * IkVec3.Dot(to, axisN)).Normalized;
        if (a.LengthSquared < Eps || b.LengthSquared < Eps) return 0f;
        float dot = Math.Clamp(IkVec3.Dot(a, b), -1f, 1f);
        float sin = IkVec3.Dot(IkVec3.Cross(a, b), axisN);
        return MathF.Atan2(sin, dot);
    }

    public static IkFootTarget FootTarget(IkVec3 footPos, IkVec3 groundPos, IkVec3 groundNormal, float legReach, IkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!float.IsFinite(legReach) || legReach <= Eps) return new IkFootTarget(footPos, groundNormal, 0f, 0f);
        if (!float.IsFinite(footPos.Y) || !float.IsFinite(groundPos.Y)) return new IkFootTarget(footPos, groundNormal, 0f, 0f);
        var n = groundNormal.LengthSquared > Eps ? groundNormal.Normalized : new IkVec3(0f, 1f, 0f);
        float slope = SlopeAngle(n, settings);
        float weight = SlopeWeight(slope, settings);
        if (weight <= 0f) return new IkFootTarget(footPos, n, 0f, 0f);
        float gap = footPos.Y - groundPos.Y;
        float clamped = Math.Clamp(gap, -settings.MaxPelvisRise, settings.MaxFootCorrection);
        float corrected = clamped * settings.FootBlend * weight;
        var placed = new IkVec3(footPos.X, footPos.Y - corrected, footPos.Z);
        float residual = placed.Y - footPos.Y;
        float drop = Math.Clamp(-residual, -settings.MaxPelvisRise, settings.MaxPelvisDrop);
        return new IkFootTarget(placed, n, weight, drop);
    }

    public static IkFootTarget PelvisCompensation(IReadOnlyList<IkFootTarget> feet, IkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        float net = 0f;
        float weight = 0f;
        foreach (var f in feet)
        {
            if (f.ContactWeight <= 0f || !float.IsFinite(f.PelvisDrop)) continue;
            net += f.PelvisDrop * f.ContactWeight;
            weight += f.ContactWeight;
        }
        float drop = weight > Eps ? net / weight : 0f;
        return new IkFootTarget(IkVec3.Zero, IkVec3.Zero, weight, Math.Clamp(drop, -settings.MaxPelvisRise, settings.MaxPelvisDrop));
    }

    public static int SolveVertical(float hipHeight, float thigh, float shin, float targetY, out float hipAngleRad, out float kneeAngleRad)
    {
        hipAngleRad = 0f;
        kneeAngleRad = 0f;
        if (!float.IsFinite(hipHeight) || !float.IsFinite(targetY) || !float.IsFinite(thigh) || !float.IsFinite(shin)) return 0;
        if (thigh <= Eps || shin <= Eps) return 0;
        return SolveReach(thigh, shin, hipHeight - targetY, out hipAngleRad, out kneeAngleRad);
    }

    public static IkLegDelta SolveLegDelta(IkLegPose pose, float thigh, float shin, float goalY)
    {
        if (!float.IsFinite(goalY) || !float.IsFinite(thigh) || !float.IsFinite(shin) || thigh <= Eps || shin <= Eps)
            return default;
        var thighVec = pose.Knee - pose.Hip;
        var shinVec = pose.Foot - pose.Knee;
        var curSpan = pose.Foot - pose.Hip;
        if (thighVec.LengthSquared < Eps || shinVec.LengthSquared < Eps || curSpan.LengthSquared < Eps)
            return default;
        var goalFoot = new IkVec3(pose.Foot.X, goalY, pose.Foot.Z);
        float goalDist = (goalFoot - pose.Hip).Length;
        if (SolveReach(thigh, shin, goalDist, out float targetHip, out float targetKnee) == 0)
            return default;
        float curKnee = MathF.Acos(Math.Clamp(IkVec3.Dot(thighVec.Normalized, shinVec.Normalized), -1f, 1f));
        float curHip = MathF.Acos(Math.Clamp(IkVec3.Dot(thighVec.Normalized, curSpan.Normalized), -1f, 1f));
        return new IkLegDelta(targetHip - curHip, targetKnee - curKnee, true);
    }

    private static int SolveReach(float thigh, float shin, float dist, out float hipAngleRad, out float kneeAngleRad)
    {
        hipAngleRad = 0f;
        kneeAngleRad = 0f;
        if (!float.IsFinite(dist) || dist <= Eps) return 0;
        float reach = thigh + shin;
        if (dist >= reach - Eps) return 2;
        float cosKnee = Math.Clamp((thigh * thigh + shin * shin - dist * dist) / (2f * thigh * shin), -1f, 1f);
        kneeAngleRad = MathF.PI - MathF.Acos(cosKnee);
        float cosHip = Math.Clamp((thigh * thigh + dist * dist - shin * shin) / (2f * thigh * dist), -1f, 1f);
        hipAngleRad = MathF.Acos(cosHip);
        return 2;
    }

    private static float SlopeAngle(IkVec3 normal, IkSettings settings)
    {
        float cos = Math.Clamp(normal.Y, -1f, 1f);
        return MathF.Acos(cos);
    }

    private static float SlopeWeight(float slopeRad, IkSettings settings)
    {
        if (settings.MaxSlopeRad <= Eps) return slopeRad <= Eps ? 1f : 0f;
        if (slopeRad <= Eps) return 1f;
        if (slopeRad >= settings.MaxSlopeRad) return 0f;
        return 1f - slopeRad / settings.MaxSlopeRad;
    }
}
