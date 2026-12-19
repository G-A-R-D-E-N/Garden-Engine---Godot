namespace OpenCommonwealth;

public static class NpcCombatAidRules
{
    public static bool ShouldHealNow(float healthFraction, float thresholdPercent, float secondsSinceUse, float timerSeconds) =>
        healthFraction * 100f < thresholdPercent && secondsSinceUse >= timerSeconds;
}
