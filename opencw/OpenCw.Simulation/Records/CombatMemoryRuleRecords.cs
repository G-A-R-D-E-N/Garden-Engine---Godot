using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;

namespace OpenCommonwealth.Services.Ui.Records;

public static class CombatMemoryRuleRecords
{
    public static CombatMemoryRules? Read(IRecordReader reader, out IReadOnlyList<string> missing)
    {
        var gaps = new List<string>();
        float Value(string name)
        {
            if (GmstSettings.FloatOrNull(reader, name) is { } value) return value;
            gaps.Add(name);
            return 0f;
        }
        float Meters(string name) => Value(name) / WorldScale.Fo4UnitsPerMeter;
        var rules = new CombatMemoryRules
        {
            KnownSeconds = Value("fCombatDetectionKnownTimeLimit"),
            KnownDistance = Meters("fCombatDetectionKnownDistanceLimit"),
            LostSeconds = Value("fCombatDetectionLostTimeLimit"),
            RemoveSeconds = Value("fCombatDetectionLostRemoveTime"),
            FleeingRemoveSeconds = Value("fCombatDetectionFleeingLostRemoveTime"),
            CheckDistance = Meters("fCombatDetectionLostCheckKnownDistance"),
            StateExpireSeconds = Value("fDetectionStateExpireTime"),
        };
        missing = gaps;
        return gaps.Count == 0 ? rules : null;
    }
}
