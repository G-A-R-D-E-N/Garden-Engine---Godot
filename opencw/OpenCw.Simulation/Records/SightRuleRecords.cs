using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Ui.Records;

public static class SightRuleRecords
{
    public const string LightLevelMaxSetting = "iLightLevelMax";

    public static SightRules? Read(IRecordReader reader, out IReadOnlyList<string> missing)
    {
        var gaps = new List<string>();
        float Value(string name)
        {
            if (GmstSettings.FloatOrNull(reader, name) is { } value) return value;
            gaps.Add(name);
            return 0f;
        }
        float Whole(string name)
        {
            if (GmstSettings.Int(reader, name) is { } value) return value;
            gaps.Add(name);
            return 0f;
        }
        var rules = new SightRules
        {
            MaxDistance = Value("fSneakMaxDistance"),
            ExteriorDistanceMult = Value("fSneakExteriorDistanceMult"),
            TargetObservedDistanceMult = Value("fSneakTargetObservedDistanceMult"),
            FlyingDistanceMult = Value("fSneakFlyingDistanceMult"),
            LargeActorDistanceMult = Value("fSneakLargeActorDistanceMult"),
            CombatNonTargetDistanceMult = Value("fDetectionCombatNonTargetDistanceMult"),
            LosDistanceAngle = Value("fDetectionLOSDistanceAngle"),
            LosDistanceMultExterior = Value("fDetectionLOSDistanceMultExterior"),
            LosDistanceMultInterior = Value("fDetectionLOSDistanceMultInterior"),
            ViewCone = Value("fDetectionViewCone"),
            VerticalUpMinAngle = Value("fDetectionVisualDistanceAngleUpMin"),
            VerticalUpMaxAngle = Value("fDetectionVisualDistanceAngleUpMax"),
            VerticalUpMult = Value("fDetectionVisualDistanceUpMult"),
            VerticalDownMinAngle = Value("fDetectionVisualDistanceAngleDownMin"),
            VerticalDownMaxAngle = Value("fDetectionVisualDistanceAngleDownMax"),
            VerticalDownMult = Value("fDetectionVisualDistanceDownMult"),
            LightLevelMax = Whole(LightLevelMaxSetting),
            NightEyeMult = Value("fDetectionNightEyeBonus"),
            DistanceExponent = Value("fSneakDistanceAttenuationExponent"),
            VisualBaseValue = Value("fSneakVisualBaseValue"),
            PerceptionSkillMin = Value("fSneakPerceptionSkillMin"),
            PerceptionSkillMax = Value("fSneakPerceptionSkillMax"),
            AlertMod = Value("fSneakAlertMod"),
            CombatMod = Value("fSneakCombatMod"),
            AmbushTargetMod = Value("fSneakAmbushTargetMod"),
            AgilitySkillMin = Value("fSneakAgilitySkillMin"),
            AgilitySkillMax = Value("fSneakAgilitySkillMax"),
            SkillMult = Value("fSneakSkillMult"),
            LightExteriorMult = Value("fSneakLightExteriorMult"),
            LightInteriorMult = Value("fSneakLightMult"),
            SneakLightMod = Value("fDetectionSneakLightMod"),
            LightMoveMult = Value("fSneakLightMoveMult"),
            LightRunMult = Value("fSneakLightRunMult"),
            StealthBoyMult = Value("fSneakStealthBoyMult"),
            VisualMinValue = Value("fSneakVisualMinValue"),
            VisualMinAngle = Value("fSneakVisualMinAngle"),
            VisualMinDistanceMin = Value("fSneakVisualMinDistanceMin"),
            VisualMinDistanceMax = Value("fSneakVisualMinDistanceMax"),
        };
        missing = gaps;
        return gaps.Count == 0 ? rules : null;
    }
}
