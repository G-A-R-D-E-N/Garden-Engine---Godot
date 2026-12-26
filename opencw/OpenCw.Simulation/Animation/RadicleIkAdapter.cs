using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth;

/// <summary>
/// Resolved actor IK configuration decoded directly from Radicle's <see cref="HkbIkModel"/>.
/// </summary>
public sealed record RadicleActorIkProfile(
    FootIkGains FootGains,
    FootIkUpMode UpMode,
    bool LockFeetWhenPlanted,
    bool QuadrupedNarrowMode,
    bool KeepFootEndAboveGround,
    FootIkGroundPlaneConfig GroundPlane,
    LookAtBoneConfig? HeadLookAt,
    LookAtBoneConfig? EyeLookAt,
    IReadOnlyList<LookAtBoneConfig> BsLookAtBones,
    IReadOnlyList<HandIkConfig> HandIkConfigs)
{
    public static RadicleActorIkProfile Default { get; } = new(
        FootIkGains.Default,
        FootIkUpMode.WorldUp,
        LockFeetWhenPlanted: true,
        QuadrupedNarrowMode: false,
        KeepFootEndAboveGround: true,
        FootIkGroundPlaneConfig.Default,
        HeadLookAt: null,
        EyeLookAt: null,
        BsLookAtBones: Array.Empty<LookAtBoneConfig>(),
        HandIkConfigs: Array.Empty<HandIkConfig>());
}

/// <summary>
/// Maps Radicle's decoded Havok IK records (<see cref="HkbIkModel"/>) onto
/// <see cref="ActorIkSolvers"/> configurations without duplicating HKX parsing.
/// </summary>
public static class RadicleIkAdapter
{
    private const float DegToRad = MathF.PI / 180f;

    /// <summary>
    /// Decodes an HKX behavior packfile through <see cref="HkbIkModel.FromBytes"/> and builds
    /// a <see cref="RadicleActorIkProfile"/>. Returns false (with <see cref="RadicleActorIkProfile.Default"/>)
    /// when the packfile contains no IK nodes.
    /// </summary>
    public static bool TryLoadFromPackfile(ReadOnlySpan<byte> packfile, out RadicleActorIkProfile profile)
    {
        profile = RadicleActorIkProfile.Default;
        var model = HkbIkModel.FromBytes(packfile);
        if (model is null)
            return false;

        bool hasAny = model.FootIkDrivers.Length > 0
            || model.LookAtModifiers.Length > 0
            || model.BsLookAtModifiers.Length > 0
            || model.HandIkDrivers.Length > 0;
        if (!hasAny)
            return false;

        profile = FromModel(model);
        return true;
    }

    public static RadicleActorIkProfile FromModel(HkbIkModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var footGains = FootIkGains.Default;
        var upMode = FootIkUpMode.WorldUp;
        bool lockFeet = true;
        bool quadNarrow = false;
        bool keepAboveGround = true;
        var groundPlane = FootIkGroundPlaneConfig.Default;

        var footDriver = model.FootIkDrivers.FirstOrDefault(d => d.Enable) ?? model.FootIkDrivers.FirstOrDefault();
        if (footDriver is not null)
        {
            var mapped = FromFootIkDriver(footDriver, model.LegsOf(footDriver));
            footGains = mapped.Gains;
            upMode = mapped.UpMode;
            lockFeet = mapped.LockFeetWhenPlanted;
            quadNarrow = mapped.QuadrupedNarrowMode;
            keepAboveGround = mapped.KeepFootEndAboveGround;
            groundPlane = mapped.GroundPlane;
        }

        LookAtBoneConfig? headLook = null;
        LookAtBoneConfig? eyeLook = null;
        var bsBones = new List<LookAtBoneConfig>();

        var lookMod = model.LookAtModifiers.FirstOrDefault(m => m.Enable) ?? model.LookAtModifiers.FirstOrDefault();
        if (lookMod is not null)
            headLook = FromLookAt(lookMod);

        var bsLookMod = model.BsLookAtModifiers.FirstOrDefault(m => m.Enable) ?? model.BsLookAtModifiers.FirstOrDefault();
        if (bsLookMod is not null)
        {
            foreach (var bone in model.BonesOf(bsLookMod))
            {
                if (!bone.Enabled) continue;
                var cfg = FromBsLookAt(bsLookMod, bone);
                bsBones.Add(cfg);
                if (bone.Role == HkbBsLookAtBoneRole.EyeBone && eyeLook is null)
                    eyeLook = cfg;
                else if (headLook is null)
                    headLook = cfg;
            }
        }

        var handConfigs = new List<HandIkConfig>();
        var handDriver = model.HandIkDrivers.FirstOrDefault(d => d.Enable) ?? model.HandIkDrivers.FirstOrDefault();
        if (handDriver is not null)
        {
            var controlHands = model.HandIkControls.FirstOrDefault(c => c.Enable) is { } ctrl
                ? model.HandsOf(ctrl).ToArray()
                : Array.Empty<HkbHandIkControlHand>();
            foreach (var hand in model.HandsOf(handDriver))
            {
                var matchedCtrl = controlHands.FirstOrDefault(c => c.HandIndex == hand.WristIndex);
                handConfigs.Add(FromHandIk(hand, matchedCtrl));
            }
        }

        return new RadicleActorIkProfile(
            footGains,
            upMode,
            lockFeet,
            quadNarrow,
            keepAboveGround,
            groundPlane,
            headLook,
            eyeLook,
            bsBones,
            handConfigs);
    }

    public static (
        FootIkGains Gains,
        FootIkUpMode UpMode,
        bool LockFeetWhenPlanted,
        bool QuadrupedNarrowMode,
        bool KeepFootEndAboveGround,
        FootIkGroundPlaneConfig GroundPlane)
        FromFootIkDriver(HkbFootIkDriver driver, IEnumerable<HkbFootIkLeg> legs)
    {
        ArgumentNullException.ThrowIfNull(driver);
        var legList = legs?.ToArray() ?? Array.Empty<HkbFootIkLeg>();

        var d = FootIkGains.Default;
        var g = driver.Gains;
        float minKnee = d.MinKneeAngleRad;
        float maxKnee = d.MaxKneeAngleRad;
        float maxAnkle = d.MaxAnkleAngleRad;

        if (legList.Length > 0)
        {
            minKnee = Math.Clamp(legList.Min(l => l.MinKneeAngleDegrees) * DegToRad, 0f, MathF.PI);
            maxKnee = Math.Clamp(legList.Max(l => l.MaxKneeAngleDegrees) * DegToRad, minKnee, MathF.PI);
            maxAnkle = Math.Clamp(legList.Max(l => l.MaxAnkleAngleDegrees) * DegToRad, 0f, MathF.PI * 0.5f);
        }

        var gains = new FootIkGains
        {
            OnOffGain = SafeGain(g?.OnOffGain, d.OnOffGain),
            GroundAscendingGain = SafeGain(g?.GroundAscendingGain, d.GroundAscendingGain),
            GroundDescendingGain = SafeGain(g?.GroundDescendingGain, d.GroundDescendingGain),
            FootPlantedGain = SafeGain(g?.FootPlantedGain, d.FootPlantedGain),
            FootRaisedGain = SafeGain(g?.FootRaisedGain, d.FootRaisedGain),
            MinKneeAngleRad = minKnee,
            MaxKneeAngleRad = maxKnee,
            MaxAnkleAngleRad = maxAnkle,
        };

        var planeCfg = new FootIkGroundPlaneConfig
        {
            MaxTiltAngleRad = FootIkGroundPlaneConfig.Default.MaxTiltAngleRad,
            AlignmentGain = SafeGain(g?.HipOrientationGain, FootIkGroundPlaneConfig.Default.AlignmentGain),
            QuadrupedNarrowMode = driver.IsQuadrupedNarrow,
            QuadrupedLateralScale = driver.SidewaysAlignFraction > 0f
                ? Math.Clamp(driver.SidewaysAlignFraction, 0f, 1f)
                : FootIkGroundPlaneConfig.Default.QuadrupedLateralScale,
        };

        var upMode = driver.UseCharacterUpVector ? FootIkUpMode.CharacterUp : FootIkUpMode.WorldUp;
        return (gains, upMode, driver.LockFeetWhenPlanted, driver.IsQuadrupedNarrow, driver.KeepSourceFootEndAboveGround, planeCfg);
    }

    public static LookAtBoneConfig FromLookAt(HkbLookAt modifier)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        float sym = MathF.Max(0f, modifier.LimitAngleDegrees) * DegToRad;
        var limits = modifier.IndividualLimitsOn
            ? new LookAtBoneLimits(
                MathF.Max(0f, modifier.LimitAngleLeft) * DegToRad,
                MathF.Max(0f, modifier.LimitAngleRight) * DegToRad,
                MathF.Max(0f, modifier.LimitAngleUp) * DegToRad,
                MathF.Max(0f, modifier.LimitAngleDown) * DegToRad)
            : new LookAtBoneLimits(sym, sym, sym, sym);

        return new LookAtBoneConfig
        {
            Limits = limits,
            Gain = SafeGain(modifier.OnGain, 0.25f),
            LeadInSeconds = 0.08f,
            Weight = 1f,
            Mode = LookAtMode.Replace,
        };
    }

    public static LookAtBoneConfig FromBsLookAt(HkbBsLookAt modifier, HkbBsLookAtBone bone)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        ArgumentNullException.ThrowIfNull(bone);

        float sym = MathF.Max(0f, bone.LimitAngleDegrees > 0f ? bone.LimitAngleDegrees : modifier.LimitAngleThresholdDegrees) * DegToRad;
        var limits = modifier.UseIndividualLimitAngles
            ? new LookAtBoneLimits(
                MathF.Max(0f, bone.LimitAngleLeft) * DegToRad,
                MathF.Max(0f, bone.LimitAngleRight) * DegToRad,
                MathF.Max(0f, bone.LimitAngleUp) * DegToRad,
                MathF.Max(0f, bone.LimitAngleDown) * DegToRad)
            : new LookAtBoneLimits(sym, sym, sym, sym);

        float onGain = modifier.UseBoneGains ? bone.OnGain : modifier.OnGain;
        float leadIn = modifier.UseBoneGains ? bone.OnLeadIn : modifier.OnLeadIn;
        var mode = (modifier.Additive && modifier.ClampAdditive) ? LookAtMode.AdditiveClamped : LookAtMode.Replace;

        return new LookAtBoneConfig
        {
            Limits = limits,
            Gain = SafeGain(onGain, 0.25f),
            LeadInSeconds = float.IsFinite(leadIn) && leadIn >= 0f ? leadIn : 0.08f,
            Weight = 1f,
            Mode = mode,
            IsEyeBone = bone.Role == HkbBsLookAtBoneRole.EyeBone,
        };
    }

    public static HandIkConfig FromHandIk(HkbHandIkHand hand, HkbHandIkControlHand? control = null)
    {
        ArgumentNullException.ThrowIfNull(hand);
        var d = HandIkConfig.Default;
        float minElbow = float.IsFinite(hand.MinElbowAngleDegrees)
            ? Math.Clamp(hand.MinElbowAngleDegrees * DegToRad, 0f, MathF.PI)
            : d.MinElbowAngleRad;
        float maxElbow = float.IsFinite(hand.MaxElbowAngleDegrees)
            ? Math.Clamp(hand.MaxElbowAngleDegrees * DegToRad, minElbow, MathF.PI)
            : d.MaxElbowAngleRad;

        float fadeInRate = control is not null && float.IsFinite(control.FadeInDuration) && control.FadeInDuration > 1e-4f
            ? 1f / control.FadeInDuration
            : d.FadeInRate;
        float fadeOutRate = control is not null && float.IsFinite(control.FadeOutDuration) && control.FadeOutDuration > 1e-4f
            ? 1f / control.FadeOutDuration
            : d.FadeOutRate;
        float transDur = control is not null && float.IsFinite(control.HandleChangeSpeed) && control.HandleChangeSpeed > 1e-4f
            ? 1f / control.HandleChangeSpeed
            : d.HandleTransitionDuration;

        return new HandIkConfig
        {
            MinElbowAngleRad = minElbow,
            MaxElbowAngleRad = maxElbow,
            HandleTransitionDuration = Math.Clamp(transDur, 0f, 5f),
            FadeInRate = Math.Clamp(fadeInRate, 0f, 100f),
            FadeOutRate = Math.Clamp(fadeOutRate, 0f, 100f),
            PositionGain = control is not null ? SafeGain(control.TransformOnFraction, d.PositionGain) : d.PositionGain,
        };
    }

    private static float SafeGain(float? value, float fallback) =>
        value is { } v && float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : fallback;
}
