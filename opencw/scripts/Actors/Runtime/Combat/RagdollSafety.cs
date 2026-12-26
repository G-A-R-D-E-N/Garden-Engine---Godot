using System;
using Godot;
using OpenCommonwealth.Services.Physics;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public readonly record struct RagdollBoneConfig(
    uint CollisionLayer,
    uint CollisionMask,
    float LinearDamp,
    float AngularDamp,
    float Friction,
    float Bounce);

public static class RagdollSafety
{
    public const float ActiveLinearDamp = 0.8f;
    public const float ActiveAngularDamp = 2.0f;
    public const float StartsDeadLinearDamp = 2.5f;
    public const float StartsDeadAngularDamp = 5.0f;
    public const float MaxLinearSpeedMps = 14.0f;
    public const float StartsDeadMaxLinearSpeedMps = 4.0f;
    public const float MaxAngularSpeedRad = 10.0f;
    public const float StartsDeadMaxAngularSpeedRad = 4.0f;
    public const float MinBoneSeparationMeters = 3.5f;
    public const float BoneSeparationExtentRatio = 2.5f;
    public const float StartsDeadMinCorpseDriftMeters = 6.0f;
    public const float StartsDeadDriftExtentRatio = 3.0f;
    public const float DefaultPenetrationMaxPushMeters = 0.5f;
    public const float DefaultPenetrationSlopMeters = 0.005f;
    public const float DefaultBoneSpeedStiffnessDamp = 6.0f;
    public const float DefaultBoneSpeedSoftThresholdRatio = 0.75f;
    public static readonly uint RagdollCollisionLayer = PhysicsLayers.Bit(PhysicsLayers.CombatActor);
    public static readonly uint RagdollCollisionMask = PhysicsLayers.PlayerMask;

    private static readonly char[] BoneNameDelimiters = ['_', '-', ' ', '[', ']', '.', '/', ':'];

    private static readonly string[] FallbackExcludedExactTokens =
    [
        "ear", "eye", "lip", "jaw", "toe", "com", "root", "npc", "skin",
    ];

    private static readonly string[] FallbackExcludedSubstrings =
    [
        "finger", "thumb", "twist", "brow", "cheek", "tongue", "mouth",
        "nose", "hair", "cloth", "coat", "skirt", "cape", "poncho", "weapon",
        "camera", "pipboy", "holster", "attach", "sheath", "helper", "breast",
        "butt", "nipple", "belly",
    ];

    public static RagdollBoneConfig BuildBoneConfig(bool startsDead) =>
        new(
            RagdollCollisionLayer,
            RagdollCollisionMask,
            startsDead ? StartsDeadLinearDamp : ActiveLinearDamp,
            startsDead ? StartsDeadAngularDamp : ActiveAngularDamp,
            0.85f,
            0f);

    public static void ConfigurePhysicalBone(PhysicalBone3D body, bool startsDead)
    {
        RagdollBoneConfig cfg = BuildBoneConfig(startsDead);
        body.CollisionLayer = cfg.CollisionLayer;
        body.CollisionMask = cfg.CollisionMask;
        ApplyDamping(body, cfg);
        body.Friction = cfg.Friction;
        body.Bounce = cfg.Bounce;
    }

    public static void ApplyDamping(PhysicalBone3D body, bool startsDead) =>
        ApplyDamping(body, BuildBoneConfig(startsDead));

    private static void ApplyDamping(PhysicalBone3D body, RagdollBoneConfig cfg)
    {
        body.LinearDampMode = PhysicalBone3D.DampMode.Replace;
        body.AngularDampMode = PhysicalBone3D.DampMode.Replace;
        body.LinearDamp = cfg.LinearDamp;
        body.AngularDamp = cfg.AngularDamp;
    }

    public static (float MaxWorldSeparation, float MaxSkeletonSeparation, float MaxStartsDeadDrift) ComputeBoundsForSkeleton(Skeleton3D skeleton)
    {
        int count = skeleton.GetBoneCount();
        if (count <= 0)
            return (MinBoneSeparationMeters, MinBoneSeparationMeters, StartsDeadMinCorpseDriftMeters);

        var restPoses = new Transform3D[count];
        for (int i = 0; i < count; i++)
            restPoses[i] = skeleton.GetBoneGlobalRest(i);

        float skeletonExtent = ComputeRestPoseExtent(restPoses);
        float worldExtent = skeletonExtent * MaxAxisScale(skeleton.GlobalTransform.Basis);
        return (
            ComputeMaxBoneSeparationFromExtent(worldExtent),
            ComputeMaxBoneSeparationFromExtent(skeletonExtent),
            ComputeMaxStartsDeadDriftFromExtent(worldExtent));
    }

    public static float ComputeRestPoseExtent(ReadOnlySpan<Transform3D> restGlobalPoses)
    {
        bool hasAny = false;
        Vector3 min = default;
        Vector3 max = default;
        for (int i = 0; i < restGlobalPoses.Length; i++)
        {
            Vector3 o = restGlobalPoses[i].Origin;
            if (!o.IsFinite())
                continue;
            if (!hasAny)
            {
                min = o;
                max = o;
                hasAny = true;
            }
            else
            {
                min = new Vector3(Math.Min(min.X, o.X), Math.Min(min.Y, o.Y), Math.Min(min.Z, o.Z));
                max = new Vector3(Math.Max(max.X, o.X), Math.Max(max.Y, o.Y), Math.Max(max.Z, o.Z));
            }
        }
        return hasAny ? (float)min.DistanceTo(max) : 0f;
    }

    public static float ComputeMaxBoneSeparation(ReadOnlySpan<Transform3D> restGlobalPoses) =>
        ComputeMaxBoneSeparationFromExtent(ComputeRestPoseExtent(restGlobalPoses));

    public static float ComputeMaxStartsDeadDrift(ReadOnlySpan<Transform3D> restGlobalPoses) =>
        ComputeMaxStartsDeadDriftFromExtent(ComputeRestPoseExtent(restGlobalPoses));

    private static float ComputeMaxBoneSeparationFromExtent(float extent) =>
        float.IsFinite(extent) && extent > 0f
            ? MathF.Max(MinBoneSeparationMeters, extent * BoneSeparationExtentRatio)
            : MinBoneSeparationMeters;

    private static float ComputeMaxStartsDeadDriftFromExtent(float extent) =>
        float.IsFinite(extent) && extent > 0f
            ? MathF.Max(StartsDeadMinCorpseDriftMeters, extent * StartsDeadDriftExtentRatio)
            : StartsDeadMinCorpseDriftMeters;

    private static float MaxAxisScale(Basis basis)
    {
        double sx = basis.X.Length();
        double sy = basis.Y.Length();
        double sz = basis.Z.Length();
        double max = Math.Max(sx, Math.Max(sy, sz));
        return double.IsFinite(max) && max > 1e-4 ? (float)max : 1f;
    }

    public static bool ClampAndDetectBlowup(
        PhysicalBoneSimulator3D simulator,
        Node3D puppet,
        bool startsDead,
        float maxBoneSeparation,
        float maxStartsDeadDrift,
        out string failureReason)
    {
        failureReason = "";
        if (!GodotObject.IsInstanceValid(simulator) || !GodotObject.IsInstanceValid(puppet))
            return false;

        Vector3 puppetOrigin = puppet.GlobalPosition;
        if (!puppetOrigin.IsFinite())
        {
            failureReason = "non-finite puppet origin";
            return true;
        }

        float maxLin = startsDead ? StartsDeadMaxLinearSpeedMps : MaxLinearSpeedMps;
        float maxAng = startsDead ? StartsDeadMaxAngularSpeedRad : MaxAngularSpeedRad;
        Vector3? anchor = null;
        int count = simulator.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (simulator.GetChild(i) is not PhysicalBone3D bone || !GodotObject.IsInstanceValid(bone))
                continue;
            Vector3 pos = bone.GlobalPosition;
            if (!pos.IsFinite() || !IsBasisFinite(bone.GlobalTransform.Basis))
            {
                failureReason = $"non-finite transform on {bone.Name}";
                return true;
            }
            anchor ??= pos;
            if (!IsBoneWithinBounds(pos, anchor.Value, puppetOrigin, startsDead, maxBoneSeparation, maxStartsDeadDrift, out failureReason))
                return true;
            bone.LinearVelocity = ClampSpeed(bone.LinearVelocity, maxLin);
            bone.AngularVelocity = ClampSpeed(bone.AngularVelocity, maxAng);
        }
        return false;
    }

    public static bool IsBoneWithinBounds(
        Vector3 bonePos,
        Vector3 anchorPos,
        Vector3 puppetOrigin,
        bool startsDead,
        float maxBoneSeparation = MinBoneSeparationMeters,
        float maxStartsDeadDrift = StartsDeadMinCorpseDriftMeters) =>
        IsBoneWithinBounds(bonePos, anchorPos, puppetOrigin, startsDead, maxBoneSeparation, maxStartsDeadDrift, out _);

    public static bool IsBoneWithinBounds(
        Vector3 bonePos,
        Vector3 anchorPos,
        Vector3 puppetOrigin,
        bool startsDead,
        float maxBoneSeparation,
        float maxStartsDeadDrift,
        out string failureReason)
    {
        failureReason = "";
        if (!bonePos.IsFinite() || !anchorPos.IsFinite() || !puppetOrigin.IsFinite())
        {
            failureReason = "non-finite bone or anchor position";
            return false;
        }
        double sep = bonePos.DistanceTo(anchorPos);
        if (sep > maxBoneSeparation)
        {
            failureReason = $"bone separation {sep:F2}m > {maxBoneSeparation:F2}m";
            return false;
        }
        if (startsDead)
        {
            double drift = bonePos.DistanceTo(puppetOrigin);
            if (drift > maxStartsDeadDrift)
            {
                failureReason = $"startsDead corpse drift {drift:F2}m > {maxStartsDeadDrift:F2}m";
                return false;
            }
        }
        return true;
    }

    public static bool AreSkeletonGlobalPosesValid(
        ReadOnlySpan<Transform3D> globalPoses,
        float maxBoneSeparation = MinBoneSeparationMeters) =>
        AreSkeletonGlobalPosesValid(globalPoses, maxBoneSeparation, out _);

    public static bool AreSkeletonGlobalPosesValid(
        ReadOnlySpan<Transform3D> globalPoses,
        float maxBoneSeparation,
        out string failureReason)
    {
        failureReason = "";
        if (globalPoses.IsEmpty)
            return true;
        Vector3 anchor = globalPoses[0].Origin;
        if (!anchor.IsFinite())
        {
            failureReason = "non-finite root bone origin";
            return false;
        }
        for (int i = 0; i < globalPoses.Length; i++)
        {
            Vector3 o = globalPoses[i].Origin;
            if (!o.IsFinite() || !IsBasisFinite(globalPoses[i].Basis))
            {
                failureReason = $"non-finite pose on bone {i}";
                return false;
            }
            double sep = o.DistanceTo(anchor);
            if (sep > maxBoneSeparation)
            {
                failureReason = $"bone {i} separation {sep:F2}m > {maxBoneSeparation:F2}m";
                return false;
            }
        }
        return true;
    }

    public static Vector3 ClampSpeed(Vector3 velocity, float maxSpeed)
    {
        if (!velocity.IsFinite() || !float.IsFinite(maxSpeed) || maxSpeed <= 0f)
            return Vector3.Zero;
        double sq = velocity.LengthSquared();
        double maxSq = (double)maxSpeed * maxSpeed;
        return sq > maxSq ? velocity * (maxSpeed / Math.Sqrt(sq)) : velocity;
    }

    public static (Vector3 Linear, Vector3 Angular) SanitizeInheritedVelocity(
        Vector3 linearVelocity,
        Vector3 angularVelocity,
        bool startsDead)
    {
        float maxLin = startsDead ? StartsDeadMaxLinearSpeedMps : MaxLinearSpeedMps;
        float maxAng = startsDead ? StartsDeadMaxAngularSpeedRad : MaxAngularSpeedRad;
        return (ClampSpeed(linearVelocity, maxLin), ClampSpeed(angularVelocity, maxAng));
    }

    public static Vector3 DampAndClampBoneSpeed(
        Vector3 velocity,
        float maxSpeed,
        float deltaSeconds,
        float stiffnessDamp = DefaultBoneSpeedStiffnessDamp,
        float softThresholdRatio = DefaultBoneSpeedSoftThresholdRatio)
    {
        if (!velocity.IsFinite() || !float.IsFinite(maxSpeed) || maxSpeed <= 0f)
            return Vector3.Zero;
        double speed = velocity.Length();
        if (!double.IsFinite(speed) || speed <= 1e-8)
            return Vector3.Zero;

        double targetSpeed = speed;
        if (float.IsFinite(stiffnessDamp) && stiffnessDamp > 0f && float.IsFinite(deltaSeconds) && deltaSeconds > 0f)
        {
            float clampedRatio = float.IsFinite(softThresholdRatio) ? Math.Clamp(softThresholdRatio, 0f, 1f) : DefaultBoneSpeedSoftThresholdRatio;
            double threshold = maxSpeed * clampedRatio;
            if (targetSpeed > threshold)
                targetSpeed = threshold + (targetSpeed - threshold) * Math.Exp(-(double)stiffnessDamp * deltaSeconds);
        }
        if (targetSpeed > maxSpeed)
            targetSpeed = maxSpeed;

        return targetSpeed < speed ? velocity * (targetSpeed / speed) : velocity;
    }

    public static Vector3 ComputePenetrationRecoveryNudge(
        Vector3 contactNormal,
        float penetrationDepth,
        float maxPushMeters = DefaultPenetrationMaxPushMeters,
        float slopMeters = DefaultPenetrationSlopMeters)
    {
        if (!contactNormal.IsFinite() || !float.IsFinite(penetrationDepth) || !float.IsFinite(maxPushMeters) || maxPushMeters <= 0f)
            return Vector3.Zero;
        float slop = float.IsFinite(slopMeters) && slopMeters >= 0f ? slopMeters : 0f;
        float excess = penetrationDepth - slop;
        if (excess <= 0f)
            return Vector3.Zero;
        double normSq = contactNormal.LengthSquared();
        if (!double.IsFinite(normSq) || normSq <= 1e-8)
            return Vector3.Zero;
        float push = MathF.Min(excess, maxPushMeters);
        return contactNormal * (push / Math.Sqrt(normSq));
    }

    public static bool TryComposeJointFrame(RagdollJointSpec joint, out Transform3D jointOffset)
    {
        jointOffset = Transform3D.Identity;
        if (joint is null)
            return false;

        float[]? frameB = HkxRagdollConstraintsParser.OrthonormalizeMatrix3x3(joint.FrameB);
        float[]? pivotB = HkxRagdollConstraintsParser.ValidateVector3(joint.PivotB);
        float[]? frameA = HkxRagdollConstraintsParser.OrthonormalizeMatrix3x3(joint.FrameA);
        float[]? pivotA = HkxRagdollConstraintsParser.ValidateVector3(joint.PivotA);

        // Use a consistent endpoint pair: never mix child FrameB with parent PivotA (or vice versa).
        float[]? frameBytes;
        float[]? pivotBytes;
        if (frameB is not null || pivotB is not null)
        {
            frameBytes = frameB;
            pivotBytes = pivotB;
        }
        else if (frameA is not null || pivotA is not null)
        {
            frameBytes = frameA;
            pivotBytes = pivotA;
        }
        else
        {
            return false;
        }

        Basis basis = frameBytes is not null ? ToBasisOrIdentity(frameBytes) : Basis.Identity;
        Vector3 origin = pivotBytes is not null ? new Vector3(pivotBytes[0], pivotBytes[1], pivotBytes[2]) : Vector3.Zero;
        if (!origin.IsFinite())
            origin = Vector3.Zero;

        jointOffset = new Transform3D(basis, origin);
        return true;
    }

    public static bool ShouldSkipFallbackBone(string? boneName)
    {
        if (string.IsNullOrWhiteSpace(boneName))
            return true;
        string lower = boneName.Trim().ToLowerInvariant();
        string[] parts = lower.Split(BoneNameDelimiters, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (IsExcludedBonePart(parts[i]))
                return true;
        }
        return false;
    }

    private static bool IsExcludedBonePart(string part)
    {
        string trimmed = part.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        for (int i = 0; i < FallbackExcludedExactTokens.Length; i++)
        {
            if (string.Equals(trimmed, FallbackExcludedExactTokens[i], StringComparison.Ordinal))
                return true;
        }
        for (int i = 0; i < FallbackExcludedSubstrings.Length; i++)
        {
            if (trimmed.Contains(FallbackExcludedSubstrings[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static Basis ToBasisOrIdentity(float[]? m)
    {
        if (m is null || m.Length < 9)
            return Basis.Identity;
        for (int i = 0; i < 9; i++)
        {
            if (!float.IsFinite(m[i]))
                return Basis.Identity;
        }
        var basis = new Basis(
            new Vector3(m[0], m[3], m[6]),
            new Vector3(m[1], m[4], m[7]),
            new Vector3(m[2], m[5], m[8]));
        double det = basis.Determinant();
        if (!double.IsFinite(det) || det <= 1e-4)
            return Basis.Identity;
        return basis.Orthonormalized();
    }

    public static bool IsBasisFinite(Basis basis) =>
        basis.X.IsFinite() && basis.Y.IsFinite() && basis.Z.IsFinite();
}
