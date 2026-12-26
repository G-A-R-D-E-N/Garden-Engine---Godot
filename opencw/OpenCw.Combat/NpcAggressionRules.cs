namespace OpenCommonwealth.Services.Combat;

public static class NpcAggressionRules
{
    public static bool AttacksOnSight(int aggression, bool neutral, long veryAggressive, long frenzied) =>
        aggression >= frenzied || (aggression == veryAggressive && neutral);

    public static bool? Override(int aggression, bool enemy, long frenzied) =>
        aggression >= frenzied ? true
        : enemy && aggression <= NpcCombatProfile.Unaggressive ? false
        : null;
}
